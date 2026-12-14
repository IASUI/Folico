using System.Text.Json;
using System.Text.RegularExpressions;

namespace Folico.Engine;

public enum LegacyAction { Copy, KeepDefault, ProtectManual, KeepCurrent, Missing, Unresolved }
public sealed record LegacyRow(string Folder, int Preference, LegacyAction Action, string? Source, string Note);
public sealed record LegacyPlan(string Root, string[] Gallery, LegacyRow[] Rows);
public sealed record MigrationResult(int Imported, int Rules, List<LegacyRow> Completed, List<string> Errors, string Backup);

public static class LegacyMigration
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    public static bool IsLegacyLocal(string? path) => path != null &&
        Regex.IsMatch(Path.GetFileName(path), @"^\.folder-icon-(manager-)?[0-9a-f]{8,64}\.ico$",RegexOptions.IgnoreCase);

    public static LegacyPlan Analyze(string root, IEnumerable<string> parents)
    {
        root = Path.GetFullPath(root);
        var converted = Path.Combine(root,"Icons","Converted");
        var prefs = Path.Combine(root,"Data","folder-preferences.json");
        if (!File.Exists(prefs) && !Directory.Exists(converted))
            throw new DirectoryNotFoundException("未找到旧工具的图库或偏好记录。");
        var old = File.Exists(prefs) ? JsonSerializer.Deserialize<Dictionary<string,int>>(File.ReadAllText(prefs)) : null;
        var origins = new Dictionary<string,int>(old ?? [],Paths);
        var gallery = Directory.Exists(converted) ? Directory.GetFiles(converted,"*.ico") : [];
        var files = gallery.ToDictionary(f => Path.GetFileName(f),Paths);
        var writer = new FolderIconWriter();
        var rows = new List<LegacyRow>();
        var selected = parents.Select(x => Path.TrimEndingDirectorySeparator(Path.GetFullPath(x))).Distinct(Paths).ToArray();
        foreach (var parent in selected)
        {
            if (!Directory.Exists(parent)) continue;
            var paths = new HashSet<string>(Directory.GetDirectories(parent),Paths);
            foreach (var path in origins.Keys.Where(x => Paths.Equals(Path.GetDirectoryName(x),parent))) paths.Add(path);
            foreach (var folder in paths)
            {
                origins.TryGetValue(folder, out var pref);
                void Add(LegacyAction action, string note, string? source = null) =>
                    rows.Add(new(folder,pref,action,source,note));
                try
                {
                    if (!Directory.Exists(folder)) { Add(LegacyAction.Missing,"原路径不存在"); continue; }
                    if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                    var info = writer.Inspect(folder);
                    string? path = info.ResolvedIconPath;
                    bool local = IsLegacyLocal(path) && Paths.Equals(Path.GetDirectoryName(path),folder);
                    bool shared = path != null && (Paths.Equals(Path.GetDirectoryName(path), converted) ||
                        path.Contains(@"\FolderIconManager\Icons\Converted\",StringComparison.OrdinalIgnoreCase));
                    if (!local && !shared && pref == 0) continue;
                    if (info.HasIcon && !(local || shared))
                    { Add(LegacyAction.KeepCurrent,"已有新的图标，保留现状"); continue; }
                    if (pref == 3)
                    {
                        Add(info.HasIcon ? LegacyAction.Unresolved : LegacyAction.KeepDefault,
                            info.HasIcon ? "原默认偏好与现有图标冲突" : "保留 Windows 默认图标");
                        continue;
                    }
                    if (shared && path != null && files.TryGetValue(Path.GetFileName(path), out var corresponding))
                        path = corresponding;
                    if (!info.HasIcon || path == null || !File.Exists(path))
                    {
                        Add(pref == 2 ? LegacyAction.ProtectManual : LegacyAction.Unresolved,
                            "缺少有效引用，不猜测原图");
                        continue;
                    }
                    if (File.Exists(Path.Combine(folder,FolderIconWriter.StableIconFileName)) ||
                        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    { Add(LegacyAction.Unresolved,"存在其他图标文件或链接"); continue; }
                    Add(LegacyAction.Copy,pref == 1 ? "自动设置" : "手动设置",path);
                }
                catch (Exception ex) { Add(LegacyAction.Unresolved,ex.Message); }
            }
        }
        return new(root,gallery,rows.ToArray());
    }

    public static async Task<MigrationResult> ApplyAsync(LegacyPlan plan, string dataDir,
        FolderIconWriter writer, ConvertedIconLibrary library, ExclusionLibrary exclusions)
    {
        string backup = Path.Combine(dataDir,"migration-backups",DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(backup);
        var completed = new List<LegacyRow>();
        var errors = new List<string>();
        int imported = 0, rules = 0;
        foreach (var file in new[]{"folder-origins.json","exclusions.json","icon-exclusions.json"})
        {
            var p = Path.Combine(dataDir,file);
            if (File.Exists(p)) File.Copy(p,Path.Combine(backup,file));
        }
        File.WriteAllText(Path.Combine(backup,"plan.json"),JsonSerializer.Serialize(plan));
        foreach (var path in plan.Gallery)
        {
            try
            {
                var name = Regex.Replace(Path.GetFileNameWithoutExtension(path),@"--[a-f0-9]{16}$","",RegexOptions.IgnoreCase);
                library.ImportIcoBytes(File.ReadAllBytes(path),name);
                imported++;
            }
            catch (Exception ex) { errors.Add(path + " · " + ex.Message); }
        }
        var source = Path.Combine(plan.Root,"Data","icon-exclusions.json");
        if (File.Exists(source))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(source));
            if (json.RootElement.TryGetProperty("CustomEntries",out var entries))
            foreach (var entry in entries.EnumerateArray())
            {
                try
                {
                    byte[] bytes = entry.GetProperty("PreviewPng").GetBytesFromBase64();
                    if (exclusions.GetEntries().Any(x => x.PreviewPng.AsSpan().SequenceEqual(bytes))) continue;
                    var added = exclusions.AddFromPng(entry.GetProperty("Name").GetString(),bytes);
                    if (entry.TryGetProperty("IsEnabled",out var enabled) && !enabled.GetBoolean())
                        exclusions.SetEnabled(added.Id,false);
                    rules++;
                }
                catch (Exception ex) { errors.Add("排除规则 · " + ex.Message); }
            }
            if (json.RootElement.TryGetProperty("DisabledBuiltIns",out var disabled))
                foreach (var id in disabled.EnumerateArray())
                    if (exclusions.GetEntries().Any(x => x.IsBuiltIn && x.Id == id.GetString()))
                        exclusions.SetEnabled(id.GetString()!,false);
        }

        for (int i=0; i<plan.Rows.Length; i++)
        {
            var row = plan.Rows[i];
            if (row.Action is LegacyAction.KeepDefault or LegacyAction.ProtectManual)
            { completed.Add(row); continue; }
            if (row.Action != LegacyAction.Copy || row.Source == null) continue;
            try
            {
                var dir = Path.Combine(backup,i.ToString());
                var current = writer.Inspect(row.Folder);
                if (!Paths.Equals(current.ResolvedIconPath,row.Source) &&
                    !(current.ResolvedIconPath?.Contains(@"\FolderIconManager\Icons\Converted\",StringComparison.OrdinalIgnoreCase) == true &&
                      Paths.Equals(Path.GetFileName(current.ResolvedIconPath),Path.GetFileName(row.Source))))
                    throw new IOException("预览后图标引用发生变化");
                if (File.Exists(Path.Combine(row.Folder,FolderIconWriter.StableIconFileName)))
                    throw new IOException("已有 Folico 图标");
                byte[] bytes = File.ReadAllBytes(row.Source);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir,"attributes.txt"),((int)File.GetAttributes(row.Folder)).ToString());
                File.Copy(Path.Combine(row.Folder,"desktop.ini"),Path.Combine(dir,"desktop.ini"));
                foreach (var path in Directory.EnumerateFiles(row.Folder,"*.ico").Where(IsLegacyLocal))
                    File.Copy(path,Path.Combine(dir,Path.GetFileName(path)));
                var result = await writer.ApplyIconBytesAsync(row.Folder,bytes).ConfigureAwait(false);
                if (!result.Ok || !Paths.Equals(writer.Inspect(row.Folder).ResolvedIconPath,Path.Combine(row.Folder,FolderIconWriter.StableIconFileName)))
                    throw new IOException(result.Message);
                completed.Add(row);
            }
            catch (Exception ex) { errors.Add(row.Folder + " · " + ex.Message); }
        }
        var report = new MigrationResult(imported,rules,completed,errors,backup);
        File.WriteAllText(Path.Combine(backup,"result.json"),JsonSerializer.Serialize(report));
        return report;
    }
}

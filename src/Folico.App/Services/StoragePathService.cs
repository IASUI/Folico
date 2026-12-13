using System.Text.Json;

namespace Folico.App;

/// <summary>
/// 双模式（标准安装版 vs 便携版）与可自定义数据/缓存目录解析及安全迁移服务。
/// </summary>
public sealed class StoragePathService
{
    private sealed record StoragePointer(string? DataRoot);
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public string InstallRoot { get; }
    public bool IsPortableMode { get; }
    public string PointerPath { get; }
    public string? CustomDataRoot { get; private set; }
    public string DataDir { get; private set; } = "";
    public string IconsDir => Path.Combine(DataDir, "icons");
    public string CacheDir { get; private set; } = "";

    public StoragePathService(string installRoot)
    {
        InstallRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installRoot));

        // 只要存在 unins000.exe（Setup 安装版），始终强制保持标准模式并自动清理误带入的 .portable 标记
        var hasUninstaller = File.Exists(Path.Combine(InstallRoot, "unins000.exe"));
        var portableMarker = Path.Combine(InstallRoot, ".portable");
        if (hasUninstaller)
        {
            IsPortableMode = false;
            if (File.Exists(portableMarker))
            {
                try { File.Delete(portableMarker); } catch { }
            }
        }
        else
        {
            // 非 Setup 安装：含 .portable 标记，或已有旧版 .\data 即视为便携模式
            IsPortableMode = File.Exists(portableMarker) || Directory.Exists(Path.Combine(InstallRoot, "data"));
        }

        var roamingRoot = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        PointerPath = IsPortableMode
            ? Path.Combine(InstallRoot, "storage.json")
            : Path.Combine(roamingRoot, "Folico", "storage.json");

        CustomDataRoot = ReadCustomDataRoot(PointerPath);
        (DataDir, CacheDir) = ComputePaths(CustomDataRoot);

        // 标准安装版且未设自定义目录时，自动从旧安装目录 .\data、.\icons、.\cache 迁移缺失文件
        if (!IsPortableMode && string.IsNullOrWhiteSpace(CustomDataRoot))
        {
            MigrateLegacyInstallDataIfNeeded(InstallRoot, DataDir, CacheDir);
        }

        // 便携模式下也自动兼容旧版 .\icons\Converted -> .\data\icons\Converted
        var legacyRootIcons = Path.Combine(InstallRoot, "icons", "Converted");
        var targetIcons = Path.Combine(IconsDir, "Converted");
        if (Directory.Exists(legacyRootIcons) && !Directory.Exists(targetIcons))
        {
            CopyDirectory(legacyRootIcons, targetIcons, preserveExistingTarget: true);
        }

        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(IconsDir);
        Directory.CreateDirectory(CacheDir);
    }

    public (string DataDir, string CacheDir) ComputePaths(string? customRoot)
    {
        if (!string.IsNullOrWhiteSpace(customRoot))
        {
            var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(customRoot.Trim()));
            // 若用户选中的目录本身已叫 data，直接作为 DataDir，避免拼出 data\data 嵌套
            if (Path.GetFileName(r).Equals("data", StringComparison.OrdinalIgnoreCase))
            {
                var parent = Path.GetDirectoryName(r) ?? r;
                return (r, Path.Combine(parent, "cache"));
            }
            return (Path.Combine(r, "data"), Path.Combine(r, "cache"));
        }

        if (IsPortableMode)
        {
            return (Path.Combine(InstallRoot, "data"), Path.Combine(InstallRoot, "cache"));
        }

        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return (Path.Combine(roaming, "Folico"), Path.Combine(local, "Folico", "Cache"));
    }

    public string GetDisplaySummary()
    {
        if (!string.IsNullOrWhiteSpace(CustomDataRoot))
        {
            return $"自定义：{CustomDataRoot}（配置与缓存均在此目录，换目录重装自动延续）";
        }
        return IsPortableMode
            ? $"便携模式：{DataDir}（与程序目录绑定，零系统盘写入）"
            : $"标准模式：配置 {DataDir} · 缓存 {CacheDir}";
    }

    /// <summary>
    /// 切换或恢复存储目录并执行数据/缓存迁移（支持「迁入保留」与「保留原文件」两个选项）。
    /// </summary>
    public int SwitchAndMigrate(string? newCustomRoot, bool preserveExistingTarget, bool keepSourceFiles)
    {
        var normalizedNew = string.IsNullOrWhiteSpace(newCustomRoot)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(newCustomRoot.Trim()));

        var (newDataDir, newCacheDir) = ComputePaths(normalizedNew);
        int copied = 0;

        if (!PathsEqual(DataDir, newDataDir))
        {
            copied += CopyDirectory(DataDir, newDataDir, preserveExistingTarget, skipFileName: "storage.json");
            if (!keepSourceFiles)
            {
                TryDeleteContentsExcept(DataDir, keepFileName: "storage.json");
            }
        }

        if (!PathsEqual(CacheDir, newCacheDir))
        {
            copied += CopyDirectory(CacheDir, newCacheDir, preserveExistingTarget);
            if (!keepSourceFiles)
            {
                TryDeleteContentsExcept(CacheDir, keepFileName: null);
            }
        }

        CustomDataRoot = normalizedNew;
        SaveCustomDataRoot(PointerPath, CustomDataRoot);
        DataDir = newDataDir;
        CacheDir = newCacheDir;
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(IconsDir);
        Directory.CreateDirectory(CacheDir);
        return copied;
    }

    private static string? ReadCustomDataRoot(string pointerPath)
    {
        try
        {
            if (!File.Exists(pointerPath)) return null;
            var obj = JsonSerializer.Deserialize<StoragePointer>(File.ReadAllText(pointerPath), JsonOpts);
            var root = obj?.DataRoot?.Trim();
            return string.IsNullOrWhiteSpace(root) ? null : root;
        }
        catch { return null; }
    }

    private static void SaveCustomDataRoot(string pointerPath, string? customRoot)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(pointerPath)!);
            if (string.IsNullOrWhiteSpace(customRoot))
            {
                if (File.Exists(pointerPath)) File.Delete(pointerPath);
            }
            else
            {
                File.WriteAllText(pointerPath, JsonSerializer.Serialize(new StoragePointer(customRoot), JsonOpts));
            }
        }
        catch { }
    }

    private static void MigrateLegacyInstallDataIfNeeded(string sourceRoot, string targetDataDir, string targetCacheDir)
    {
        var legacyData = Path.Combine(sourceRoot, "data");
        if (Directory.Exists(legacyData) && !PathsEqual(legacyData, targetDataDir))
        {
            CopyDirectory(legacyData, targetDataDir, preserveExistingTarget: true, skipFileName: "storage.json");
        }
        var legacyIcons = Path.Combine(sourceRoot, "icons");
        if (Directory.Exists(legacyIcons))
        {
            CopyDirectory(legacyIcons, Path.Combine(targetDataDir, "icons"), preserveExistingTarget: true);
        }
        var legacyCache = Path.Combine(sourceRoot, "cache");
        if (Directory.Exists(legacyCache) && !PathsEqual(legacyCache, targetCacheDir))
        {
            CopyDirectory(legacyCache, targetCacheDir, preserveExistingTarget: true);
        }
    }

    private static int CopyDirectory(string srcDir, string dstDir, bool preserveExistingTarget, string? skipFileName = null)
    {
        if (!Directory.Exists(srcDir)) return 0;
        Directory.CreateDirectory(dstDir);
        int count = 0;

        foreach (var file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(srcDir, file);
            if (skipFileName is not null && rel.Equals(skipFileName, StringComparison.OrdinalIgnoreCase)) continue;
            var dst = Path.Combine(dstDir, rel);
            if (preserveExistingTarget && File.Exists(dst)) continue;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(file, dst, overwrite: !preserveExistingTarget);
                count++;
            }
            catch { }
        }
        return count;
    }

    private static void TryDeleteContentsExcept(string dir, string? keepFileName)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
        {
            if (keepFileName is not null && Path.GetFileName(file).Equals(keepFileName, StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(file); } catch { }
        }
        foreach (var sub in Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly))
        {
            try { Directory.Delete(sub, true); } catch { }
        }
    }

    private static bool PathsEqual(string a, string b)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);
}

using System.Collections.Concurrent;

namespace Folico.Engine;

public sealed record FolderIconInspection(
    bool HasIcon,
    bool IsManaged,
    string? ResolvedIconPath,
    string? RawReference,
    int IconIndex,
    bool HasEmptyBrokenIni
);

public sealed record FolderUndoSnapshot(
    string FolderPath,
    byte[]? PreviousDesktopIni,
    string? PreviousManagedIconName,
    byte[]? PreviousManagedIconBytes
);

public sealed record FolderOperationResult(
    bool Ok,
    bool Changed,
    string Message,
    int OptimizedBytes = 0,
    FolderUndoSnapshot? UndoSnapshot = null
);

/// <summary>
/// 文件夹图标原子写入器：
/// 1. 写入任何 ICO 前自动无损 PNG 压缩瘦身（550KB BMP -> 40~80KB PNG-ICO）；
/// 2. 采用固定文件名 .folico-icon.ico 原地替换，杜绝反复生成哈希文件名撑爆 iconcache_256.db；
/// 3. 兼容识别并自动清理旧版 .folder-icon-manager-*.ico 与残缺空 desktop.ini。
/// </summary>
public sealed class FolderIconWriter
{
    public const string StableIconFileName = ".folico-icon.ico";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _sharedLibraryDir;

    public FolderIconWriter(string? sharedLibraryDir = null)
    {
        if (!string.IsNullOrWhiteSpace(sharedLibraryDir))
        {
            _sharedLibraryDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sharedLibraryDir));
        }
    }

    public static bool IsManagedIconFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var file = Path.GetFileName(name.Trim());
        return file.Equals(StableIconFileName, StringComparison.OrdinalIgnoreCase)
               || (file.StartsWith(".folder-icon-manager-", StringComparison.OrdinalIgnoreCase)
                   && file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase));
    }

    public FolderIconInspection Inspect(string folderPath)
    {
        var folder = Path.GetFullPath(folderPath);
        var iniPath = Path.Combine(folder, "desktop.ini");
        bool iniExists = File.Exists(iniPath);
        var doc = DesktopIniDocument.Read(iniPath);
        bool emptyBroken = iniExists && !doc.HasIconSettings && doc.IsEffectivelyEmpty;

        string? resolved = ResolveIconPath(folder, doc.IconReference);
        bool isManaged = IsManagedIconFileName(doc.IconReference) || IsInSharedLibrary(resolved);

        return new FolderIconInspection(
            HasIcon: doc.HasIconSettings,
            IsManaged: isManaged,
            ResolvedIconPath: resolved,
            RawReference: doc.IconReference,
            IconIndex: doc.IconIndex,
            HasEmptyBrokenIni: emptyBroken
        );
    }

    /// <summary>
    /// 将 ICO 字节自动无损优化并写入文件夹固定图标文件 .folico-icon.ico。
    /// </summary>
    public async Task<FolderOperationResult> ApplyIconBytesAsync(string folderPath, byte[] icoBytes, CancellationToken ct = default)
    {
        var folder = Path.GetFullPath(folderPath);
        if (!Directory.Exists(folder))
            return new FolderOperationResult(false, false, "目标文件夹不存在。");

        var gate = Gates.GetOrAdd(folder, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ApplyIconBytesInternal(folder, icoBytes), ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// 应用共享收藏库中的 ICO 文件（同盘优先写入相对路径，跨盘写入完整路径）。
    /// </summary>
    public async Task<FolderOperationResult> ApplySharedIconAsync(string folderPath, string sharedIcoPath, CancellationToken ct = default)
    {
        var folder = Path.GetFullPath(folderPath);
        var fullIco = Path.GetFullPath(sharedIcoPath);
        if (!Directory.Exists(folder)) return new FolderOperationResult(false, false, "目标文件夹不存在。");
        if (!File.Exists(fullIco)) return new FolderOperationResult(false, false, "收藏库图标文件不存在。");

        var gate = Gates.GetOrAdd(folder, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                // 确保共享库图标本身也是无损 PNG 压缩格式
                var raw = File.ReadAllBytes(fullIco);
                var opt = IcoCodec.OptimizeToPngIco(raw);
                if (opt.Length < raw.Length)
                {
                    WriteAtomically(fullIco, opt);
                }

                var snap = CaptureUndoSnapshot(folder);
                string reference = ComputeBestReference(folder, fullIco);
                var iniPath = Path.Combine(folder, "desktop.ini");
                var doc = DesktopIniDocument.Read(iniPath);
                var desiredIni = doc.WithIcon(reference, 0);

                WriteHiddenSystemFile(iniPath, desiredIni);
                EnsureFolderSystemReadOnly(folder);
                CleanupOldManagedIcons(folder, keepFileName: null);
                DesktopIniDocument.NotifyShellFolderChanged(folder);

                return new FolderOperationResult(true, true, "已应用收藏库图标。", opt.Length, snap);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// 恢复 Windows 默认文件夹图标，返回撤销快照。
    /// </summary>
    public async Task<FolderOperationResult> RestoreDefaultAsync(string folderPath, CancellationToken ct = default)
    {
        var folder = Path.GetFullPath(folderPath);
        if (!Directory.Exists(folder)) return new FolderOperationResult(false, false, "目标文件夹不存在。");

        var gate = Gates.GetOrAdd(folder, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var snap = CaptureUndoSnapshot(folder);
                var iniPath = Path.Combine(folder, "desktop.ini");
                bool changed = false;

                if (File.Exists(iniPath))
                {
                    var doc = DesktopIniDocument.Read(iniPath);
                    var remaining = doc.WithoutIcon();
                    if (remaining is null)
                    {
                        DeleteHiddenFile(iniPath);
                    }
                    else
                    {
                        WriteHiddenSystemFile(iniPath, remaining);
                    }
                    changed = true;
                }

                if (CleanupOldManagedIcons(folder, keepFileName: null))
                    changed = true;

                try
                {
                    var attrs = File.GetAttributes(folder);
                    var cleaned = attrs & ~(FileAttributes.ReadOnly | FileAttributes.System);
                    if (cleaned != attrs) File.SetAttributes(folder, cleaned);
                }
                catch { }

                if (changed) DesktopIniDocument.NotifyShellFolderChanged(folder);
                return new FolderOperationResult(true, changed, changed ? "已恢复默认文件夹图标。" : "本来就是默认图标。", 0, changed ? snap : null);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// 从内存撤销快照恢复原图标。
    /// </summary>
    public async Task<FolderOperationResult> RestoreFromSnapshotAsync(FolderUndoSnapshot snap, CancellationToken ct = default)
    {
        if (!Directory.Exists(snap.FolderPath))
            return new FolderOperationResult(false, false, "文件夹已不存在。");

        var gate = Gates.GetOrAdd(snap.FolderPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (!string.IsNullOrEmpty(snap.PreviousManagedIconName) && snap.PreviousManagedIconBytes is not null)
                {
                    WriteHiddenSystemFile(Path.Combine(snap.FolderPath, snap.PreviousManagedIconName), snap.PreviousManagedIconBytes);
                }
                if (snap.PreviousDesktopIni is not null)
                {
                    WriteHiddenSystemFile(Path.Combine(snap.FolderPath, "desktop.ini"), snap.PreviousDesktopIni);
                    EnsureFolderSystemReadOnly(snap.FolderPath);
                }
                DesktopIniDocument.NotifyShellFolderChanged(snap.FolderPath);
                return new FolderOperationResult(true, true, "已撤销恢复操作。");
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// 自动静默清理残缺空 desktop.ini（只有 [.ShellClassInfo] 没有 IconResource）。
    /// </summary>
    public static bool TryCleanEmptyBrokenIni(string folderPath)
    {
        try
        {
            var iniPath = Path.Combine(folderPath, "desktop.ini");
            if (!File.Exists(iniPath)) return false;
            var doc = DesktopIniDocument.Read(iniPath);
            if (!doc.HasIconSettings && doc.IsEffectivelyEmpty)
            {
                DeleteHiddenFile(iniPath);
                return true;
            }
        }
        catch { }
        return false;
    }

    private FolderOperationResult ApplyIconBytesInternal(string folder, byte[] rawIcoBytes)
    {
        try
        {
            var optimized = IcoCodec.OptimizeToPngIco(rawIcoBytes);
            var iconPath = Path.Combine(folder, StableIconFileName);
            var iniPath = Path.Combine(folder, "desktop.ini");
            var doc = DesktopIniDocument.Read(iniPath);
            var desiredIni = doc.WithIcon(StableIconFileName, 0);

            bool iconSame = File.Exists(iconPath) && File.ReadAllBytes(iconPath).AsSpan().SequenceEqual(optimized);
            bool iniSame = File.Exists(iniPath) && File.ReadAllBytes(iniPath).AsSpan().SequenceEqual(desiredIni);

            if (iconSame && iniSame)
            {
                EnsureFolderSystemReadOnly(folder);
                CleanupOldManagedIcons(folder, keepFileName: StableIconFileName);
                return new FolderOperationResult(true, false, "图标已是最新状态。", optimized.Length);
            }

            var snap = CaptureUndoSnapshot(folder);
            WriteHiddenSystemFile(iconPath, optimized);
            WriteHiddenSystemFile(iniPath, desiredIni);
            EnsureFolderSystemReadOnly(folder);
            CleanupOldManagedIcons(folder, keepFileName: StableIconFileName);
            DesktopIniDocument.NotifyShellFolderChanged(folder);

            return new FolderOperationResult(true, true, "图标已应用并自动无损优化。", optimized.Length, snap);
        }
        catch (Exception ex)
        {
            return new FolderOperationResult(false, false, $"写入图标失败：{ex.Message}");
        }
    }

    private static FolderUndoSnapshot CaptureUndoSnapshot(string folder)
    {
        var iniPath = Path.Combine(folder, "desktop.ini");
        byte[]? prevIni = File.Exists(iniPath) ? File.ReadAllBytes(iniPath) : null;
        string? prevIconName = null;
        byte[]? prevIconBytes = null;

        if (prevIni is not null)
        {
            var doc = DesktopIniDocument.Read(iniPath);
            if (IsManagedIconFileName(doc.IconReference))
            {
                prevIconName = Path.GetFileName(doc.IconReference);
                var p = Path.Combine(folder, prevIconName!);
                if (File.Exists(p)) prevIconBytes = File.ReadAllBytes(p);
            }
        }
        return new FolderUndoSnapshot(folder, prevIni, prevIconName, prevIconBytes);
    }

    private static bool CleanupOldManagedIcons(string folder, string? keepFileName)
    {
        bool removed = false;
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.ico", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (!IsManagedIconFileName(name)) continue;
                if (keepFileName is not null && name.Equals(keepFileName, StringComparison.OrdinalIgnoreCase)) continue;
                DeleteHiddenFile(file);
                removed = true;
            }
        }
        catch { }
        return removed;
    }

    private static string ComputeBestReference(string folder, string targetIco)
    {
        if (string.Equals(Path.GetPathRoot(folder), Path.GetPathRoot(targetIco), StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetRelativePath(folder, targetIco);
        }
        return targetIco;
    }

    private bool IsInSharedLibrary(string? resolvedPath)
    {
        if (_sharedLibraryDir is null || string.IsNullOrEmpty(resolvedPath)) return false;
        return resolvedPath.StartsWith(_sharedLibraryDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveIconPath(string folder, string? rawRef)
    {
        if (string.IsNullOrWhiteSpace(rawRef)) return null;
        var expanded = Environment.ExpandEnvironmentVariables(rawRef.Trim().Trim('"'));
        try
        {
            return Path.IsPathFullyQualified(expanded)
                ? Path.GetFullPath(expanded)
                : Path.GetFullPath(Path.Combine(folder, expanded));
        }
        catch
        {
            return null;
        }
    }

    private static void WriteHiddenSystemFile(string path, byte[] data)
    {
        if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
        WriteAtomically(path, data);
        File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive);
    }

    private static void WriteAtomically(string path, byte[] data)
    {
        var tmp = path + ".folico.tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }

    private static void DeleteHiddenFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch { }
    }

    private static void EnsureFolderSystemReadOnly(string folder)
    {
        try
        {
            var attrs = File.GetAttributes(folder);
            var desired = attrs | FileAttributes.ReadOnly | FileAttributes.System;
            if (desired != attrs) File.SetAttributes(folder, desired);
        }
        catch { }
    }
}

using System.Text.Json;

namespace Folico.App;

/// <summary>
/// 双模式（标准安装版 vs 便携版）与独立可自定义配置目录（DataDir）/ 缓存目录（CacheDir）解析及安全热迁移服务。
/// 向后兼容旧版 storage.json 中的 DataRoot 字段。
/// </summary>
public sealed class StoragePathService
{
    private sealed record StoragePointer(string? DataDir, string? CacheDir, string? DataRoot = null);
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public string InstallRoot { get; }
    public bool IsPortableMode { get; }
    public string PointerPath { get; }

    public string? CustomDataDir { get; private set; }
    public string? CustomCacheDir { get; private set; }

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
            IsPortableMode = File.Exists(portableMarker) || Directory.Exists(Path.Combine(InstallRoot, "data"));
        }

        var roamingRoot = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        PointerPath = IsPortableMode
            ? Path.Combine(InstallRoot, "storage.json")
            : Path.Combine(roamingRoot, "Folico", "storage.json");

        (CustomDataDir, CustomCacheDir) = ReadPointer(PointerPath);
        DataDir = ResolveDataDir(CustomDataDir);
        CacheDir = ResolveCacheDir(CustomCacheDir);

        // 标准安装版且均未自定义时，自动从旧安装目录 .\data、.\icons、.\cache 迁移缺失文件
        if (!IsPortableMode && string.IsNullOrWhiteSpace(CustomDataDir) && string.IsNullOrWhiteSpace(CustomCacheDir))
        {
            MigrateLegacyInstallDataIfNeeded(InstallRoot, DataDir, CacheDir);
        }

        // 自动兼容旧版 .\icons\Converted -> .\data\icons\Converted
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

    public string GetDefaultDataDir()
    {
        if (IsPortableMode) return Path.Combine(InstallRoot, "data");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Folico");
    }

    public string GetDefaultCacheDir()
    {
        if (IsPortableMode) return Path.Combine(InstallRoot, "cache");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Folico", "Cache");
    }

    public string ResolveDataDir(string? customDataDir)
    {
        if (!string.IsNullOrWhiteSpace(customDataDir))
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(customDataDir.Trim()));
        return GetDefaultDataDir();
    }

    public string ResolveCacheDir(string? customCacheDir)
    {
        if (!string.IsNullOrWhiteSpace(customCacheDir))
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(customCacheDir.Trim()));
        return GetDefaultCacheDir();
    }

    public string GetDataDirSummary()
    {
        if (!string.IsNullOrWhiteSpace(CustomDataDir))
            return $"自定义：{DataDir}";
        return IsPortableMode
            ? $"便携默认：{DataDir}"
            : $"标准默认：{DataDir}";
    }

    public string GetCacheDirSummary()
    {
        if (!string.IsNullOrWhiteSpace(CustomCacheDir))
            return $"自定义：{CacheDir}";
        return IsPortableMode
            ? $"便携默认：{CacheDir}"
            : $"标准默认：{CacheDir}";
    }

    public int SwitchDataDirAndMigrate(string? newCustomDataDir, bool preserveExistingTarget, bool keepSourceFiles)
    {
        var normalized = string.IsNullOrWhiteSpace(newCustomDataDir)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(newCustomDataDir.Trim()));
        var targetData = ResolveDataDir(normalized);
        int copied = 0;

        if (!PathsEqual(DataDir, targetData))
        {
            copied = CopyDirectory(DataDir, targetData, preserveExistingTarget, skipFileName: "storage.json");
            if (!keepSourceFiles)
            {
                TryDeleteContentsExcept(DataDir, keepFileName: "storage.json");
            }
        }

        CustomDataDir = normalized;
        SavePointer(PointerPath, CustomDataDir, CustomCacheDir);
        DataDir = targetData;
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(IconsDir);
        return copied;
    }

    public int SwitchCacheDirAndMigrate(string? newCustomCacheDir, bool preserveExistingTarget, bool keepSourceFiles)
    {
        var normalized = string.IsNullOrWhiteSpace(newCustomCacheDir)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(newCustomCacheDir.Trim()));
        var targetCache = ResolveCacheDir(normalized);
        int copied = 0;

        if (!PathsEqual(CacheDir, targetCache))
        {
            copied = CopyDirectory(CacheDir, targetCache, preserveExistingTarget);
            if (!keepSourceFiles)
            {
                TryDeleteContentsExcept(CacheDir, keepFileName: null);
            }
        }

        CustomCacheDir = normalized;
        SavePointer(PointerPath, CustomDataDir, CustomCacheDir);
        CacheDir = targetCache;
        Directory.CreateDirectory(CacheDir);
        return copied;
    }

    private static (string? DataDir, string? CacheDir) ReadPointer(string pointerPath)
    {
        try
        {
            if (!File.Exists(pointerPath)) return (null, null);
            var obj = JsonSerializer.Deserialize<StoragePointer>(File.ReadAllText(pointerPath), JsonOpts);
            if (obj is null) return (null, null);

            var dataDir = string.IsNullOrWhiteSpace(obj.DataDir) ? null : obj.DataDir.Trim();
            var cacheDir = string.IsNullOrWhiteSpace(obj.CacheDir) ? null : obj.CacheDir.Trim();

            // 向后兼容旧版 DataRoot 字段
            if (dataDir is null && cacheDir is null && !string.IsNullOrWhiteSpace(obj.DataRoot))
            {
                var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(obj.DataRoot.Trim()));
                if (Path.GetFileName(r).Equals("data", StringComparison.OrdinalIgnoreCase))
                {
                    var parent = Path.GetDirectoryName(r) ?? r;
                    return (r, Path.Combine(parent, "cache"));
                }
                return (Path.Combine(r, "data"), Path.Combine(r, "cache"));
            }

            return (dataDir, cacheDir);
        }
        catch { return (null, null); }
    }

    private static void SavePointer(string pointerPath, string? customDataDir, string? customCacheDir)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(pointerPath)!);
            if (string.IsNullOrWhiteSpace(customDataDir) && string.IsNullOrWhiteSpace(customCacheDir))
            {
                if (File.Exists(pointerPath)) File.Delete(pointerPath);
            }
            else
            {
                File.WriteAllText(pointerPath, JsonSerializer.Serialize(new StoragePointer(customDataDir, customCacheDir), JsonOpts));
            }
        }
        catch { }
    }

    private static void MigrateLegacyInstallDataIfNeeded(string sourceRoot, string targetDataDir, string targetCacheDir)
    {
        var legacyData = Path.Combine(sourceRoot, "data");
        if (Directory.Exists(legacyData) && !PathsEqual(legacyData, targetDataDir))
            CopyDirectory(legacyData, targetDataDir, preserveExistingTarget: true, skipFileName: "storage.json");

        var legacyIcons = Path.Combine(sourceRoot, "icons");
        if (Directory.Exists(legacyIcons))
            CopyDirectory(legacyIcons, Path.Combine(targetDataDir, "icons"), preserveExistingTarget: true);

        var legacyCache = Path.Combine(sourceRoot, "cache");
        if (Directory.Exists(legacyCache) && !PathsEqual(legacyCache, targetCacheDir))
            CopyDirectory(legacyCache, targetCacheDir, preserveExistingTarget: true);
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

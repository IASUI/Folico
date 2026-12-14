using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Folico.Engine;

public sealed record LibraryIconItem(
    string FileName,
    string FullPath,
    string DisplayName,
    long SizeBytes,
    int UsageCount
);

/// <summary>
/// 图标收藏库（存放在 .\icons\Converted，100% 兼容旧版 names.json、按内容去重、支持引用计数与安全删除）。
/// </summary>
public sealed class ConvertedIconLibrary
{
    public string LibraryDirectory { get; }
    private readonly string _namesPath;
    private Dictionary<string, string> _displayNames = new(StringComparer.OrdinalIgnoreCase);

    public ConvertedIconLibrary(string iconsRootDir)
    {
        LibraryDirectory = Path.Combine(Path.GetFullPath(iconsRootDir), "Converted");
        _namesPath = Path.Combine(LibraryDirectory, "names.json");
        Directory.CreateDirectory(LibraryDirectory);
        LoadNames();
    }

    public List<LibraryIconItem> ListIcons(IEnumerable<string>? referencedIconPaths = null)
    {
        var refCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (referencedIconPaths is not null)
        {
            foreach (var p in referencedIconPaths)
            {
                if (string.IsNullOrWhiteSpace(p)) continue;
                var norm = Path.GetFullPath(p);
                refCounts[norm] = refCounts.GetValueOrDefault(norm) + 1;
            }
        }

        var items = new List<LibraryIconItem>();
        foreach (var file in Directory.EnumerateFiles(LibraryDirectory, "*.ico", SearchOption.TopDirectoryOnly)
                     .OrderByDescending(File.GetLastWriteTime))
        {
            var fi = new FileInfo(file);
            var name = _displayNames.TryGetValue(fi.Name, out var custom) && !string.IsNullOrWhiteSpace(custom)
                ? custom
                : Path.GetFileNameWithoutExtension(fi.Name);
            items.Add(new LibraryIconItem(fi.Name, fi.FullName, name, fi.Length, refCounts.GetValueOrDefault(fi.FullName)));
        }
        return items;
    }

    public LibraryIconItem ImportIcoBytes(byte[] rawIcoBytes, string? suggestedName = null)
    {
        var opt = IcoCodec.OptimizeToPngIco(rawIcoBytes);
        var hash = Convert.ToHexString(SHA256.HashData(opt))[..16].ToLowerInvariant();
        var fileName = $"icon-{hash}.ico";
        var fullPath = Path.Combine(LibraryDirectory, fileName);

        if (!File.Exists(fullPath))
        {
            File.WriteAllBytes(fullPath, opt);
        }
        if (!string.IsNullOrWhiteSpace(suggestedName) && !_displayNames.ContainsKey(fileName))
        {
            _displayNames[fileName] = suggestedName.Trim();
            SaveNames();
        }

        var fi = new FileInfo(fullPath);
        return new LibraryIconItem(fileName, fullPath, _displayNames.GetValueOrDefault(fileName, suggestedName ?? hash), fi.Length, 0);
    }

    public LibraryIconItem ImportImageFile(string filePath)
    {
        var opt = IcoCodec.ConvertImageFileToPngIco(filePath);
        var displayName = Path.GetFileNameWithoutExtension(filePath);
        return ImportIcoBytes(opt, displayName);
    }

    public void Rename(string fileName, string newDisplayName)
    {
        if (string.IsNullOrWhiteSpace(newDisplayName)) return;
        _displayNames[fileName] = newDisplayName.Trim();
        SaveNames();
    }

    public bool TryDelete(string fileName, int currentUsageCount, out string reason)
    {
        if (currentUsageCount > 0)
        {
            reason = $"该图标正被 {currentUsageCount} 个文件夹引用，已禁止删除以防止图标丢失。";
            return false;
        }
        var full = Path.Combine(LibraryDirectory, fileName);
        if (File.Exists(full)) File.Delete(full);
        _displayNames.Remove(fileName);
        SaveNames();
        reason = "已安全移除未使用的图标。";
        return true;
    }

    private void LoadNames()
    {
        try
        {
            if (File.Exists(_namesPath))
            {
                _displayNames = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_namesPath))
                                ?? new(StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { _displayNames = new(StringComparer.OrdinalIgnoreCase); }
    }

    private void SaveNames()
    {
        try
        {
            Directory.CreateDirectory(LibraryDirectory);
            File.WriteAllText(_namesPath, JsonSerializer.Serialize(_displayNames, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

/// <summary>
/// 应急维护工具：仅在用户于「外观与设置」主动点击时，通过 UAC 提权重建 Windows Explorer 图标缓存。
/// </summary>
public static class SystemIconCacheService
{
    public static Task<(bool Ok, string Message)> RebuildExplorerIconCacheAsync()
    {
        return Task.Run(() =>
        {
            try
            {
                const string cmd =
                    "taskkill /f /im explorer.exe & " +
                    "cd /d \"%localappdata%\\Microsoft\\Windows\\Explorer\" & " +
                    "attrib -h iconcache_*.db & " +
                    "del /f /q iconcache_*.db & " +
                    "del /f /q thumbcache_*.db & " +
                    "del /f /q /a \"%localappdata%\\IconCache.db\" & " +
                    "reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\" /v \"Max Cached Icons\" /t REG_SZ /d \"8192\" /f & " +
                    "start explorer.exe";

                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c {cmd}",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var proc = Process.Start(psi);
                proc?.WaitForExit(15000);
                return (true, "已重建 Windows 图标缓存并将缓存上限提升至 8192。");
            }
            catch (Exception ex)
            {
                return (false, $"重建取消或失败：{ex.Message}");
            }
        });
    }
}

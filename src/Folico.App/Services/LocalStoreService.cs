using System.Text.Json;

namespace Folico.App;

/// <summary>
/// 绿色便携本地存储服务：全部数据保存于程序目录 .\data，绝不污染 C 盘。
/// </summary>
public sealed class LocalStoreService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public string DataDir { get; }
    private readonly string _settingsPath;
    private readonly string _watchesPath;
    private readonly string _presetsPath;
    private readonly string _folderOriginsPath;

    public LocalStoreService(string dataDir)
    {
        DataDir = Path.GetFullPath(dataDir);
        Directory.CreateDirectory(DataDir);
        _settingsPath = Path.Combine(DataDir, "settings.json");
        _watchesPath = Path.Combine(DataDir, "peek-watches.json");
        _presetsPath = Path.Combine(DataDir, "custom-styles.json");
        _folderOriginsPath = Path.Combine(DataDir, "folder-origins.json");
    }

    public Dictionary<string, FolderOriginKind> LoadFolderOrigins()
    {
        try
        {
            if (File.Exists(_folderOriginsPath))
            {
                var values = JsonSerializer.Deserialize<Dictionary<string, FolderOriginKind>>(File.ReadAllText(_folderOriginsPath), JsonOpts);
                return new Dictionary<string, FolderOriginKind>(values ?? [], StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    public void SaveFolderOrigins(Dictionary<string, FolderOriginKind> origins)
    {
        try { File.WriteAllText(_folderOriginsPath, JsonSerializer.Serialize(origins, JsonOpts)); } catch { }
    }

    public static string ResolveInstallRoot()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        var parent = Directory.GetParent(baseDir)?.FullName;
        if (parent is not null && File.Exists(Path.Combine(parent, "Folico.exe")))
        {
            return parent;
        }
        return baseDir;
    }

    public FolicoSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                return JsonSerializer.Deserialize<FolicoSettings>(File.ReadAllText(_settingsPath), JsonOpts) ?? new();
            }
        }
        catch { }
        return new FolicoSettings();
    }

    public void SaveSettings(FolicoSettings settings)
    {
        try { File.WriteAllText(_settingsPath, JsonSerializer.Serialize(settings, JsonOpts)); } catch { }
    }

    public List<PeekWatchRecord> LoadPeekWatches()
    {
        try
        {
            if (File.Exists(_watchesPath))
            {
                return JsonSerializer.Deserialize<List<PeekWatchRecord>>(File.ReadAllText(_watchesPath), JsonOpts) ?? [];
            }
        }
        catch { }
        return [];
    }

    public void SavePeekWatches(List<PeekWatchRecord> list)
    {
        try { File.WriteAllText(_watchesPath, JsonSerializer.Serialize(list, JsonOpts)); } catch { }
    }

    public List<CustomStylePreset> LoadCustomPresets()
    {
        try
        {
            if (File.Exists(_presetsPath))
            {
                return JsonSerializer.Deserialize<List<CustomStylePreset>>(File.ReadAllText(_presetsPath), JsonOpts) ?? [];
            }
        }
        catch { }
        return [];
    }

    public void SaveCustomPresets(List<CustomStylePreset> list)
    {
        try { File.WriteAllText(_presetsPath, JsonSerializer.Serialize(list, JsonOpts)); } catch { }
    }
}

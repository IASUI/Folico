using Folico.Engine;

namespace Folico.App;

public sealed class FolicoSettings
{
    public string Theme { get; set; } = "System";           // System | Light | Dark
    public string Backdrop { get; set; } = "Mica";          // Mica | Acrylic
    public string UpdateChannel { get; set; } = "Stable";   // Stable | Beta
    public int WindowWidth { get; set; } = 1220;
    public int WindowHeight { get; set; } = 780;
    public string LastRootFolder { get; set; } = "";
    public string ViewMode { get; set; } = "Grid";          // Grid | List
    public string SortBy { get; set; } = "CreatedDesc";     // CreatedDesc | ModifiedDesc | NameAsc | Status
    public bool EnableBackgroundWatch { get; set; } = false;
    public bool EnableGlobalSnipHotkey { get; set; } = true; // Ctrl+Shift+Alt+S 游戏内全局截图
    public List<string> RecentRootFolders { get; set; } = [];
}

public enum FolderOriginKind
{
    Unset,
    Auto,
    Manual,
    Style,
    External,
    WindowsDefault
}

public sealed class PeekWatchRecord
{
    public string FolderPath { get; set; } = "";
    public FolderStyleConfig Style { get; set; } = new();
    public bool AutoWatch { get; set; } = true;
}

public sealed class CustomStylePreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public FolderStyleConfig Style { get; set; } = new();
}

public sealed record AppUpdateInfo(
    bool HasUpdate,
    string LatestVersion,
    string ReleaseUrl,
    string DownloadUrl,
    string AssetName,
    bool IsPrerelease,
    string? LatestStableVersion = null,
    string? StatusNote = null
);

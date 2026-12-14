using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Folico.Engine;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace Folico.App;

public sealed partial class MainWindow : Window
{
    private const int MinWindowWidth = 920;
    private const int MinWindowHeight = 640;

    private static string CurrentVersion
    {
        get
        {
            var info = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info)) return info.Split('+')[0].Trim();
            var v = typeof(MainWindow).Assembly.GetName().Version;
            return v is null ? "1.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    private sealed record FolderCardVm(
        string FolderPath,
        string Name,
        DateTime CreatedTime,
        DateTime ModifiedTime,
        FolderIconInspection Inspection
    );

    private sealed class AutoPreFlightItem
    {
        public required FolderCardVm Folder { get; init; }
        public required IconCandidate Candidate { get; set; }
        public required string Reason { get; init; }
        public bool IsChecked { get; set; } = true;
    }

    private readonly string _installRoot;
    private readonly StoragePathService _storage;
    private string _dataDir;
    private string _iconsDir;
    private string _cacheDir;
    private LocalStoreService _store;
    private ExclusionLibrary _exclusions;
    private FolderIconWriter _writer;
    private readonly IconScanner _scanner = new();
    private ConvertedIconLibrary _library;

    private FolicoSettings _settings = new();
    private List<PeekWatchRecord> _peekWatches = [];
    private List<CustomStylePreset> _customPresets = [];
    private Dictionary<string, FolderOriginKind> _folderOrigins = new(StringComparer.OrdinalIgnoreCase);

    private List<FolderCardVm> _allFolders = [];
    private FolderCardVm? _selectedFolder;
    private FolderUndoSnapshot? _lastUndo;
    private AppUpdateInfo? _pendingUpdate;

    private string _filterMode = "all"; // all | unset | set
    private bool _isInitializing = true;
    private bool _snipInProgress;

    // 文件夹样式工坊状态（显式大横幅目标锁定 + 合理焦点同步 + 零闪烁缓存控件）
    private string? _styleTargetFolderPath;
    private bool _styleTargetManualOverride;
    private bool _styleIsCategoryMode;
    private int _styleSubTabIndex; // 0=Shell, 1=Badge, 2=Thumbs
    private FolderPeekLayout _styleLayout = FolderPeekLayout.Grid4;
    private FolderShellStyle _styleShell = FolderShellStyle.FluentGlass;
    private int _styleColorIdx;
    private string _customPrimaryHex = "#38BDF8";
    private string _customSecondaryHex = "#1D4ED8";
    private int _styleBadgeIdx = 1;
    private BadgeBackdropStyle _styleBadgeBackdrop = BadgeBackdropStyle.None;
    private string _styleBadgeBackdropColorHex = "#1E293B";
    private string? _customBadgeBackdropPath;
    private bool _previewLightBg;
    private string? _customFramePath;
    private string? _customBadgePath;
    private List<HarvestedThumb> _candidateThumbs = [];
    private List<int> _selectedThumbIndices = [];
    private bool _isRealCandidates;
    private (HarvestedThumb Thumb, int Index, string? ExclusionId)? _lastExcludedThumb;

    // 复用卡片控件 + 防抖 Token（彻底根治调颜色闪烁！）
    private readonly Border?[] _shellCardBorders = new Border?[8];
    private readonly Image?[] _shellCardImages = new Image?[8];
    private readonly Border?[] _peekCardBorders = new Border?[4];
    private readonly Image?[] _peekCardImages = new Image?[4];
    private CancellationTokenSource? _colorDebounceCts;

    // Win32 Subclass (最小窗口尺寸 + 全局截图快捷键)
    private SubclassProc? _subclassProc;
    private const uint WM_GETMINMAXINFO = 0x0024;
    private const uint WM_HOTKEY = 0x0312;
    private const nuint MinSizeSubclassId = 2001;
    private const int GlobalSnipHotkeyId = 9001;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint VK_S = 0x53;
    private bool _hotkeyRegistered;

    private delegate nint SubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

    [DllImport("comctl32.dll", SetLastError = true)] private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hWnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(nint hWnd, int id);

    private static readonly (string Name, string Primary, string Secondary, Color SwatchA, Color SwatchB)[] ColorPairs =
    [
        ("宝石蓝", "#38BDF8", "#1D4ED8", Color.FromArgb(255, 56, 189, 248),  Color.FromArgb(255, 29, 78, 216)),
        ("幻影紫", "#A78BFA", "#5B21B6", Color.FromArgb(255, 167, 139, 250), Color.FromArgb(255, 91, 33, 182)),
        ("翡翠绿", "#34D399", "#047857", Color.FromArgb(255, 52, 211, 153),  Color.FromArgb(255, 4, 120, 87)),
        ("琥珀金", "#FBBF24", "#C2410C", Color.FromArgb(255, 251, 191, 36),  Color.FromArgb(255, 194, 65, 12)),
        ("绯樱红", "#FB7185", "#BE123C", Color.FromArgb(255, 251, 113, 133), Color.FromArgb(255, 190, 18, 60)),
        ("极光青", "#22D3EE", "#0E7490", Color.FromArgb(255, 34, 211, 238),  Color.FromArgb(255, 14, 116, 144)),
        ("曜石灰", "#94A3B8", "#334155", Color.FromArgb(255, 148, 163, 184), Color.FromArgb(255, 51, 65, 85)),
        ("熔岩橙", "#FB923C", "#9A3412", Color.FromArgb(255, 251, 146, 60),  Color.FromArgb(255, 154, 52, 18)),
        ("电光玫", "#F472B6", "#9D174D", Color.FromArgb(255, 244, 114, 182), Color.FromArgb(255, 157, 23, 77)),
        ("薄荷青", "#2DD4BF", "#115E59", Color.FromArgb(255, 45, 212, 191),  Color.FromArgb(255, 17, 94, 89)),
        ("靛夜蓝", "#818CF8", "#312E81", Color.FromArgb(255, 129, 140, 248), Color.FromArgb(255, 49, 46, 129)),
        ("森野绿", "#4ADE80", "#166534", Color.FromArgb(255, 74, 222, 128),  Color.FromArgb(255, 22, 101, 52)),
    ];

    private static readonly (string Key, string Label, string Glyph)[] BadgeDefs =
    [
        ("none",  "无角标", "\uE711"),
        ("game",  "游戏",   "\uE7FC"),
        ("video", "影视",   "\uE714"),
        ("photo", "相册",   "\uEB9F"),
        ("music", "音乐",   "\uE8D6"),
        ("tools", "工具",   "\uE90F"),
        ("code",  "代码",   "\uE943"),
        ("star",  "收藏",   "\uE734"),
        ("heart", "喜爱",   "\uEB51"),
        ("docs",  "文档",   "\uE8A5"),
        ("box",   "合集",   "\uE7B8"),
    ];

    private static readonly (FolderShellStyle Style, string Title, string Sub)[] ShellStyleDefs =
    [
        (FolderShellStyle.FluentGlass,  "磨砂云母", "Win11 质感"),
        (FolderShellStyle.ClassicSoft,  "经典立体", "柔光阴影"),
        (FolderShellStyle.MacSleek,     "Mac 流线", "高雅圆润"),
        (FolderShellStyle.DarkNeon,     "暗黑霓虹", "赛博光边"),
        (FolderShellStyle.VerticalCase, "立式盒装", "实体封面"),
        (FolderShellStyle.CrystalFrame, "通透画框", "玻璃留白"),
        (FolderShellStyle.DualToneTab,  "撞色标签", "撞色索引"),
        (FolderShellStyle.FlatBorder,   "极简扁平", "细线轻框"),
    ];

    private static readonly (BadgeBackdropStyle Style, string Label)[] BackdropDefs =
    [
        (BadgeBackdropStyle.None,           "无底图（纯悬浮）"),
        (BadgeBackdropStyle.FrostedCircle,  "磨砂圆章"),
        (BadgeBackdropStyle.SolidRounded,   "纯色方章"),
        (BadgeBackdropStyle.GlossMedallion, "渐变高光"),
        (BadgeBackdropStyle.CustomImage,    "自定义底图"),
    ];

    public MainWindow()
    {
        this.InitializeComponent();

        _installRoot = LocalStoreService.ResolveInstallRoot();
        _storage = new StoragePathService(_installRoot);
        _dataDir = _storage.DataDir;
        _iconsDir = _storage.IconsDir;
        _cacheDir = _storage.CacheDir;

        _store = new LocalStoreService(_dataDir);
        _exclusions = new ExclusionLibrary(_dataDir);
        _library = new ConvertedIconLibrary(_iconsDir);
        _writer = new FolderIconWriter(_library.LibraryDirectory);

        VersionBadge.Text = $"v{CurrentVersion}";
        AboutTitleText.Text = $"Folico · 匣徽 v{CurrentVersion}";

        _settings = _store.LoadSettings();
        _peekWatches = _store.LoadPeekWatches();
        _customPresets = _store.LoadCustomPresets();
        _folderOrigins = _store.LoadFolderOrigins();

        SelfUpdateService.CleanupResidualUpdateTemp(_cacheDir);
        SelfUpdateService.SyncUninstallRegistryVersion(CurrentVersion);

        ConfigureWindowChrome();
        ApplyAppearanceFromSettings();
        InitializeControlsFromSettings();
        SyncGlobalHotkeyRegistration();
        InitDemoCandidates();
        BuildStyleStudioVisuals();
        RenderRecentRoots();
        RenderQuickPresetsInInspector();
        _isInitializing = false;

        RootGrid.ActualThemeChanged += (_, _) => SyncTitleBarColors();
        SyncTitleBarColors();

        this.Closed += (_, _) =>
        {
            UnregisterGlobalHotkey();
            SaveWindowSize();
            EnsureBackgroundWatcherIfEnabled();
        };

        UpdateStylePreview();
        RenderExclusionLibrary();
        RenderIconLibrary();

        if (!string.IsNullOrWhiteSpace(_settings.LastRootFolder) && Directory.Exists(_settings.LastRootFolder))
        {
            RootFolderBox.Text = _settings.LastRootFolder;
            _ = LoadRootFolderAsync(_settings.LastRootFolder);
        }

        _ = CheckUpdateAsync(silentIfLatest: true);
    }

    private void ConfigureWindowChrome()
    {
        this.ExtendsContentIntoTitleBar = true;
        this.SetTitleBar(AppTitleBar);

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var tb = this.AppWindow.TitleBar;
            tb.ExtendsContentIntoTitleBar = true;
            tb.PreferredHeightOption = TitleBarHeightOption.Standard;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        }

        int w = Math.Max(MinWindowWidth, _settings.WindowWidth);
        int h = Math.Max(MinWindowHeight, _settings.WindowHeight);
        this.AppWindow.Resize(new SizeInt32(w, h));
        InstallWindowSubclassHook();

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Folico.ico");
        if (File.Exists(icoPath)) this.AppWindow.SetIcon(icoPath);

        var pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Folico.png");
        if (File.Exists(pngPath))
        {
            var bmp = new BitmapImage(new Uri(pngPath));
            TitleBarIcon.Source = bmp;
            AboutIcon.Source = bmp;
            EmptyStateIcon.Source = bmp;
        }
    }

    private void InstallWindowSubclassHook()
    {
        try
        {
            nint hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd == 0) return;
            _subclassProc = (hWnd, uMsg, wParam, lParam, _, _) =>
            {
                if (uMsg == WM_GETMINMAXINFO && lParam != 0)
                {
                    uint dpi = GetDpiForWindow(hWnd);
                    double scale = dpi > 0 ? dpi / 96.0 : 1.0;
                    var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                    mmi.ptMinTrackSize.X = (int)Math.Ceiling(MinWindowWidth * scale);
                    mmi.ptMinTrackSize.Y = (int)Math.Ceiling(MinWindowHeight * scale);
                    Marshal.StructureToPtr(mmi, lParam, true);
                    return 0;
                }
                if (uMsg == WM_HOTKEY && (int)wParam == GlobalSnipHotkeyId)
                {
                    DispatcherQueue.TryEnqueue(() => _ = TriggerGlobalSnipAsync());
                    return 0;
                }
                return DefSubclassProc(hWnd, uMsg, wParam, lParam);
            };
            SetWindowSubclass(hwnd, _subclassProc, MinSizeSubclassId, 0);
        }
        catch { }
    }

    private void SyncGlobalHotkeyRegistration()
    {
        try
        {
            nint hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd == 0) return;
            if (_hotkeyRegistered)
            {
                UnregisterHotKey(hwnd, GlobalSnipHotkeyId);
                _hotkeyRegistered = false;
            }
            if (_settings.EnableGlobalSnipHotkey)
            {
                _hotkeyRegistered = RegisterHotKey(hwnd, GlobalSnipHotkeyId, MOD_CONTROL | MOD_SHIFT | MOD_ALT, VK_S);
            }
        }
        catch { }
    }

    private void UnregisterGlobalHotkey()
    {
        try
        {
            if (!_hotkeyRegistered) return;
            nint hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd != 0) UnregisterHotKey(hwnd, GlobalSnipHotkeyId);
            _hotkeyRegistered = false;
        }
        catch { }
    }

    private async Task TriggerGlobalSnipAsync()
    {
        if (_snipInProgress) return;
        _snipInProgress = true;
        try
        {
            var ico = await SquareSnipService.CaptureSquareIcoAsync();
            if (ico is null) return;

            if (_selectedFolder is not null && Directory.Exists(_selectedFolder.FolderPath))
            {
                var res = await _writer.ApplyIconBytesAsync(_selectedFolder.FolderPath, ico);
                if (res.Ok) RecordFolderOrigin(_selectedFolder.FolderPath, FolderOriginKind.Manual);
                await RefreshSingleFolderAsync(_selectedFolder.FolderPath);
                SetStatus(res.Ok ? "success" : "error", $"全局快捷键截图已应用到「{_selectedFolder.Name}」（{res.OptimizedBytes / 1024} KB）");
            }
            else
            {
                var item = await Task.Run(() => _library.ImportIcoBytes(ico, $"截图_{DateTime.Now:HHmmss}"));
                RenderIconLibrary();
                SetStatus("success", $"全局快捷键截图已入库：{item.DisplayName}（{item.SizeBytes / 1024} KB）");
            }
        }
        catch (Exception ex)
        {
            SetStatus("error", $"全局截图失败：{ex.Message}");
        }
        finally
        {
            _snipInProgress = false;
        }
    }

    private void SaveWindowSize()
    {
        try
        {
            if (this.AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Restored)
            {
                var sz = this.AppWindow.Size;
                if (sz.Width >= MinWindowWidth && sz.Height >= MinWindowHeight)
                {
                    _settings.WindowWidth = sz.Width;
                    _settings.WindowHeight = sz.Height;
                    _store.SaveSettings(_settings);
                }
            }
        }
        catch { }
    }

    private void SyncTitleBarColors()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;
        var tb = this.AppWindow.TitleBar;
        bool isDark = RootGrid.ActualTheme == ElementTheme.Dark;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        var fg = isDark ? Colors.White : Color.FromArgb(255, 26, 26, 26);
        tb.ButtonForegroundColor = fg;
        tb.ButtonHoverForegroundColor = fg;
        tb.ButtonPressedForegroundColor = fg;
        tb.ButtonHoverBackgroundColor = isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0);
        tb.ButtonPressedBackgroundColor = isDark ? Color.FromArgb(42, 255, 255, 255) : Color.FromArgb(32, 0, 0, 0);
        tb.ButtonInactiveForegroundColor = isDark ? Color.FromArgb(140, 255, 255, 255) : Color.FromArgb(140, 26, 26, 26);
    }

    private void InitializeControlsFromSettings()
    {
        ThemeBox.SelectedIndex = _settings.Theme switch { "Light" => 1, "Dark" => 2, _ => 0 };
        BackdropBox.SelectedIndex = string.Equals(_settings.Backdrop, "Acrylic", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        UpdateChannelBox.SelectedIndex = string.Equals(_settings.UpdateChannel, "Beta", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        GlobalHotkeyToggle.IsOn = _settings.EnableGlobalSnipHotkey;
        BackgroundWatchToggle.IsOn = _settings.EnableBackgroundWatch;
        StrictnessSlider.Value = Math.Round(_exclusions.Strictness * 100);
        UpdateStrictnessLabel();
        RefreshStoragePathUi();
    }

    private void RefreshStoragePathUi()
    {
        if (DataDirSummaryText is not null && ResetDataDirBtn is not null)
        {
            DataDirSummaryText.Text = _storage.GetDataDirSummary();
            ResetDataDirBtn.IsEnabled = !string.IsNullOrWhiteSpace(_storage.CustomDataDir);
        }
        if (CacheDirSummaryText is not null && ResetCacheDirBtn is not null)
        {
            CacheDirSummaryText.Text = _storage.GetCacheDirSummary();
            ResetCacheDirBtn.IsEnabled = !string.IsNullOrWhiteSpace(_storage.CustomCacheDir);
        }
    }

    private void ApplyAppearanceFromSettings()
    {
        RootGrid.RequestedTheme = _settings.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        this.SystemBackdrop = string.Equals(_settings.Backdrop, "Acrylic", StringComparison.OrdinalIgnoreCase)
            ? new DesktopAcrylicBackdrop()
            : new MicaBackdrop();
        SyncTitleBarColors();
    }

    private void MainNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is not NavigationViewItem item) return;
        var tag = item.Tag?.ToString() ?? "workbench";
        WorkbenchPage.Visibility = tag == "workbench" ? Visibility.Visible : Visibility.Collapsed;
        StylesPage.Visibility = tag == "styles" ? Visibility.Visible : Visibility.Collapsed;
        LibraryPage.Visibility = tag == "library" ? Visibility.Visible : Visibility.Collapsed;
        ExclusionPage.Visibility = tag == "exclusion" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;

        if (tag == "library") RenderIconLibrary();
        else if (tag == "exclusion") RenderExclusionLibrary();
        else if (tag == "styles")
        {
            // 智能焦点同步：若未在样式页手动绑定外部目录，则自动同步工作台当前选中的目录（若离开/未选中则自动回到仅预览，绝不残留旧目录！）
            if (!_styleTargetManualOverride)
            {
                var desired = _selectedFolder?.FolderPath;
                if (!string.Equals(_styleTargetFolderPath, desired, StringComparison.OrdinalIgnoreCase))
                {
                    _styleTargetFolderPath = desired;
                    if (!string.IsNullOrEmpty(_styleTargetFolderPath) && Directory.Exists(_styleTargetFolderPath))
                    {
                        _ = HarvestThumbsForTargetAsync();
                    }
                    else
                    {
                        InitDemoCandidates();
                        RenderCandidateThumbsGrid();
                    }
                }
            }
            UpdateStyleTargetHeader();
            UpdateStylePreview();
        }
    }

    // ==================== 状态来源追踪 ====================
    private FolderOriginKind GetEffectiveOrigin(FolderCardVm vm)
    {
        if (!vm.Inspection.HasIcon) return FolderOriginKind.Unset;
        if (!vm.Inspection.IsManaged) return FolderOriginKind.External;
        return _folderOrigins.TryGetValue(vm.FolderPath, out var kind) ? kind : FolderOriginKind.Auto;
    }

    private void RecordFolderOrigin(string folderPath, FolderOriginKind kind)
    {
        if (kind == FolderOriginKind.Unset) _folderOrigins.Remove(folderPath);
        else _folderOrigins[folderPath] = kind;
        _store.SaveFolderOrigins(_folderOrigins);
    }

    private static (string Label, Color Bg, Color Fg) GetOriginBadgeVisual(FolderOriginKind kind) => kind switch
    {
        FolderOriginKind.Auto     => ("自动设置",   Color.FromArgb(36, 16, 185, 129),  Color.FromArgb(255, 52, 211, 153)),
        FolderOriginKind.Manual   => ("手动设置",   Color.FromArgb(36, 59, 130, 246),  Color.FromArgb(255, 96, 165, 250)),
        FolderOriginKind.Style    => ("文件夹样式", Color.FromArgb(36, 168, 85, 247),  Color.FromArgb(255, 192, 132, 252)),
        FolderOriginKind.External => ("外部自定义", Color.FromArgb(36, 245, 158, 11),  Color.FromArgb(255, 251, 191, 36)),
        _                         => ("未设图标",   Color.FromArgb(28, 148, 163, 184), Color.FromArgb(255, 148, 163, 184)),
    };

    // ==================== 页面 1：文件夹工作台 ====================
    private void RenderRecentRoots()
    {
        if (RecentRootsPanel is null) return;
        RecentRootsPanel.Children.Clear();
        var valid = (_settings.RecentRootFolders ?? []).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
        if (valid.Count == 0) return;

        RecentRootsPanel.Children.Add(new TextBlock
        {
            Text = "最近打开的目录",
            FontSize = 11,
            Opacity = 0.58,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var path in valid)
        {
            var label = Path.GetFileName(path.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(label)) label = path;
            var btn = new Button { Content = label, Padding = new Thickness(10, 4, 10, 4), FontSize = 11 };
            ToolTipService.SetToolTip(btn, path);
            var cap = path;
            btn.Click += async (_, _) =>
            {
                RootFolderBox.Text = cap;
                await LoadRootFolderAsync(cap);
            };
            row.Children.Add(btn);
        }
        RecentRootsPanel.Children.Add(row);
    }

    private void EmptyState_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
            e.AcceptedOperation = DataPackageOperation.Link;
    }

    private async void EmptyState_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        if (items.FirstOrDefault() is StorageFolder folder)
        {
            RootFolderBox.Text = folder.Path;
            await LoadRootFolderAsync(folder.Path);
        }
    }

    private async void BrowseRootFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        RootFolderBox.Text = folder.Path;
        await LoadRootFolderAsync(folder.Path);
    }

    private async void RootFolderBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) await LoadRootFolderAsync(RootFolderBox.Text.Trim());
    }

    private async void ScanAll_Click(object sender, RoutedEventArgs e) => await LoadRootFolderAsync(RootFolderBox.Text.Trim());

    private async Task LoadRootFolderAsync(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
        {
            SetStatus("warning", "请选择有效的父目录路径。");
            return;
        }

        _settings.LastRootFolder = rootPath;
        _settings.RecentRootFolders ??= [];
        _settings.RecentRootFolders.RemoveAll(p => string.Equals(p, rootPath, StringComparison.OrdinalIgnoreCase));
        _settings.RecentRootFolders.Insert(0, rootPath);
        if (_settings.RecentRootFolders.Count > 5) _settings.RecentRootFolders = _settings.RecentRootFolders.Take(5).ToList();
        _store.SaveSettings(_settings);
        RenderRecentRoots();

        SetBusy(true, $"正在扫描目录：{rootPath} ...");
        try
        {
            var list = await Task.Run(() =>
            {
                var items = new List<FolderCardVm>();
                foreach (var dir in Directory.EnumerateDirectories(rootPath))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith('.')) continue;
                    FolderIconWriter.TryCleanEmptyBrokenIni(dir);
                    var di = new DirectoryInfo(dir);
                    var insp = _writer.Inspect(dir);
                    items.Add(new FolderCardVm(dir, name, di.CreationTime, di.LastWriteTime, insp));
                }
                return items;
            });

            _allFolders = list;
            if (_selectedFolder is not null)
            {
                var still = _allFolders.FirstOrDefault(f => string.Equals(f.FolderPath, _selectedFolder.FolderPath, StringComparison.OrdinalIgnoreCase));
                if (still is not null) _selectedFolder = still;
                else _selectedFolder = null;
            }
            // 切换父目录时，若样式页未手动锁定外部目录，则解除旧绑定避免误操作
            if (!_styleTargetManualOverride && _selectedFolder is null)
            {
                _styleTargetFolderPath = null;
            }
            UpdateInspectorUi();
            RenderFolderGrid();
            int setCount = _allFolders.Count(f => f.Inspection.HasIcon);
            SetStatus("success", $"已加载 {_allFolders.Count} 个文件夹（{setCount} 个已设图标，{_allFolders.Count - setCount} 个未设）。");
        }
        catch (Exception ex)
        {
            SetStatus("error", $"读取目录失败：{ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RenderFolderGrid()
    {
        bool hasFolders = _allFolders.Count > 0;
        WorkbenchEmptyState.Visibility = hasFolders ? Visibility.Collapsed : Visibility.Visible;
        FolderGridScroll.Visibility = hasFolders ? Visibility.Visible : Visibility.Collapsed;
        if (!hasFolders) return;

        var q = (SearchFolderBox.Text ?? "").Trim();
        IEnumerable<FolderCardVm> seq = _allFolders;
        if (!string.IsNullOrEmpty(q))
            seq = seq.Where(f => f.Name.Contains(q, StringComparison.OrdinalIgnoreCase));

        seq = _filterMode switch
        {
            "unset" => seq.Where(f => !f.Inspection.HasIcon),
            "set" => seq.Where(f => f.Inspection.HasIcon),
            _ => seq
        };

        seq = SortBox.SelectedIndex switch
        {
            1 => seq.OrderByDescending(f => f.ModifiedTime),
            2 => seq.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase),
            3 => seq.OrderByDescending(f => f.Inspection.HasIcon).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase),
            _ => seq.OrderByDescending(f => f.CreatedTime)
        };

        var filtered = seq.ToList();
        var cards = new List<Border>(filtered.Count);

        foreach (var vm in filtered)
        {
            bool isSel = _selectedFolder is not null && string.Equals(_selectedFolder.FolderPath, vm.FolderPath, StringComparison.OrdinalIgnoreCase);
            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = isSel
                    ? new SolidColorBrush(Color.FromArgb(255, 56, 189, 248))
                    : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(isSel ? 2 : 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                AllowDrop = true
            };

            var sp = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var img = new Image { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center };
            _ = LoadFolderPreviewIntoAsync(vm, img);

            var title = new TextBlock
            {
                Text = vm.Name,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            };

            var (label, bg, fg) = GetOriginBadgeVisual(GetEffectiveOrigin(vm));
            var statusPill = new Border
            {
                Background = new SolidColorBrush(bg),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 1, 8, 1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = new TextBlock { Text = label, FontSize = 10, Foreground = new SolidColorBrush(fg) }
            };

            sp.Children.Add(img);
            sp.Children.Add(title);
            sp.Children.Add(statusPill);
            card.Child = sp;

            var captured = vm;
            card.PointerPressed += (_, _) => SelectFolder(captured);
            card.DoubleTapped += (_, _) => OpenInExplorer(captured.FolderPath);
            card.DragOver += (_, args) => { args.AcceptedOperation = DataPackageOperation.Copy; };
            card.Drop += async (_, args) => await HandleDropOnFolderAsync(captured.FolderPath, args);

            cards.Add(card);
        }

        FolderGridRepeater.ItemsSource = cards;
    }

    private void SelectFolder(FolderCardVm vm)
    {
        _selectedFolder = vm;
        if (!_styleTargetManualOverride)
        {
            _styleTargetFolderPath = vm.FolderPath;
        }
        UpdateInspectorUi();
        RenderFolderGrid();
    }

    private void UpdateInspectorUi()
    {
        if (_selectedFolder is null)
        {
            InspectorNameText.Text = "未选择文件夹";
            InspectorStatusText.Text = "点击左侧任意文件夹查看详情与快捷操作";
            InspectorOriginText.Text = "未选择";
            InspectorOriginBadge.Background = new SolidColorBrush(Color.FromArgb(36, 148, 163, 184));
            InspectorOriginText.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
            SetInspectorButtonsEnabled(false, false);
            ResetInspectorBottomButtonStates();
            return;
        }

        var vm = _selectedFolder;
        var origin = GetEffectiveOrigin(vm);
        var (label, bg, fg) = GetOriginBadgeVisual(origin);
        InspectorNameText.Text = vm.Name;
        InspectorOriginText.Text = label;
        InspectorOriginBadge.Background = new SolidColorBrush(bg);
        InspectorOriginText.Foreground = new SolidColorBrush(fg);
        InspectorStatusText.Text = vm.Inspection.HasIcon
            ? (vm.Inspection.IsManaged ? "Folico 托管（已无损 PNG-ICO 优化防黑图）" : $"外部图标：{vm.Inspection.RawReference}")
            : "尚未设置自定义图标";

        SetInspectorButtonsEnabled(true, vm.Inspection.HasIcon);
        _ = UpdateInspectorBottomButtonStatesAsync(vm);
        _ = LoadFolderPreviewIntoAsync(vm, InspectorPreviewImg);
    }

    private void SetInspectorButtonsEnabled(bool hasSelection, bool hasIcon)
    {
        InspAutoBtn.IsEnabled = hasSelection;
        InspInFolderBtn.IsEnabled = hasSelection;
        InspSystemIconBtn.IsEnabled = hasSelection;
        InspPickFileBtn.IsEnabled = hasSelection;
        InspSnipBtn.IsEnabled = hasSelection;
        InspStyleBtn.IsEnabled = hasSelection;
        InspOpenDirBtn.IsEnabled = hasSelection;
        InspCollectBtn.IsEnabled = hasSelection && hasIcon;
        InspExcludeBtn.IsEnabled = hasSelection && hasIcon;
        InspRestoreBtn.IsEnabled = hasSelection && hasIcon;

        InspOpenDirBtn.Opacity = hasSelection ? 1.0 : 0.38;
        InspCollectBtn.Opacity = (hasSelection && hasIcon) ? 1.0 : 0.38;
        InspExcludeBtn.Opacity = (hasSelection && hasIcon) ? 1.0 : 0.38;
        InspRestoreBtn.Opacity = (hasSelection && hasIcon) ? 1.0 : 0.38;
    }

    private void ResetInspectorBottomButtonStates()
    {
        InspCollectText.Text = "收藏";
        InspCollectIcon.Glyph = "\uE734";
        InspCollectIcon.Foreground = null;
        InspCollectText.Foreground = null;
        InspExcludeText.Text = "排除";
        InspExcludeIcon.Foreground = null;
        InspExcludeText.Foreground = null;
    }

    private async Task UpdateInspectorBottomButtonStatesAsync(FolderCardVm vm)
    {
        ResetInspectorBottomButtonStates();
        if (!vm.Inspection.HasIcon || string.IsNullOrEmpty(vm.Inspection.ResolvedIconPath) || !File.Exists(vm.Inspection.ResolvedIconPath))
            return;

        var path = vm.Inspection.ResolvedIconPath;
        bool isExcluded = await Task.Run(() =>
        {
            try { return _exclusions.FindBestMatch(File.ReadAllBytes(path)) is not null; }
            catch { return false; }
        });
        bool isCollected = path.StartsWith(_library.LibraryDirectory, StringComparison.OrdinalIgnoreCase);

        if (_selectedFolder is null || !string.Equals(_selectedFolder.FolderPath, vm.FolderPath, StringComparison.OrdinalIgnoreCase))
            return;

        if (isCollected)
        {
            InspCollectText.Text = "已收藏";
            InspCollectIcon.Glyph = "\uE735";
            var blue = new SolidColorBrush(Color.FromArgb(255, 96, 165, 250));
            InspCollectIcon.Foreground = blue;
            InspCollectText.Foreground = blue;
        }
        if (isExcluded)
        {
            InspExcludeText.Text = "已排除";
            var amber = new SolidColorBrush(Color.FromArgb(255, 251, 191, 36));
            InspExcludeIcon.Foreground = amber;
            InspExcludeText.Foreground = amber;
        }
    }

    private void RenderQuickPresetsInInspector()
    {
        if (InspQuickPresetsPanel is null) return;
        InspQuickPresetsPanel.Children.Clear();
        if (_customPresets.Count == 0)
        {
            InspQuickPresetsPanel.Visibility = Visibility.Collapsed;
            return;
        }
        InspQuickPresetsPanel.Visibility = Visibility.Visible;
        foreach (var preset in _customPresets.Take(3))
        {
            var cap = preset;
            var btn = new Button
            {
                Content = $"★ {cap.Name}",
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 11
            };
            ToolTipService.SetToolTip(btn, $"一键套用已保存样式「{cap.Name}」到当前选中文件夹");
            btn.Click += async (_, _) => await ApplyCustomPresetToSelectedAsync(cap);
            InspQuickPresetsPanel.Children.Add(btn);
        }
    }

    private async Task ApplyCustomPresetToSelectedAsync(CustomStylePreset preset)
    {
        if (_selectedFolder is null) return;
        SetBusy(true, $"正在套用预设「{preset.Name}」到「{_selectedFolder.Name}」...");
        try
        {
            var folderPath = _selectedFolder.FolderPath;
            var thumbs = preset.Style.Layout == FolderPeekLayout.CategoryOnly
                ? []
                : await Task.Run(() => _scanner.HarvestInnerThumbnails(folderPath, _exclusions, _writer, 4));
            var ico = await Task.Run(() => FolderStyleComposer.ComposeIco(preset.Style, thumbs));
            var res = await _writer.ApplyIconBytesAsync(folderPath, ico);
            if (res.Ok) RecordFolderOrigin(folderPath, FolderOriginKind.Style);
            await RefreshSingleFolderAsync(folderPath);
            SetStatus(res.Ok ? "success" : "error", $"已套用样式预设「{preset.Name}」（{res.OptimizedBytes / 1024} KB）");
        }
        finally { SetBusy(false); }
    }

    private async Task LoadFolderPreviewIntoAsync(FolderCardVm vm, Image target)
    {
        if (vm.Inspection.HasIcon && !string.IsNullOrEmpty(vm.Inspection.ResolvedIconPath) && File.Exists(vm.Inspection.ResolvedIconPath))
        {
            try
            {
                var png = await Task.Run(() => IcoCodec.ExtractBestPng(File.ReadAllBytes(vm.Inspection.ResolvedIconPath)));
                await SetImageFromPngBytesAsync(target, png);
                return;
            }
            catch { }
        }
        var defaultPng = Path.Combine(AppContext.BaseDirectory, "Assets", "Folico.png");
        if (File.Exists(defaultPng)) target.Source = new BitmapImage(new Uri(defaultPng));
    }

    // ==================== 永远可交互的「智能自动设置 · 策略与预检确认」弹窗 ====================
    private async void AutoApplyAll_Click(object sender, RoutedEventArgs e)
    {
        if (_allFolders.Count == 0)
        {
            SetStatus("warning", "请先选择一个父目录后再使用智能自动设置。");
            return;
        }

        bool includeUnset = true;
        bool includeExcludedAuto = true;
        bool includeValidAuto = false;
        bool includeProtected = false;

        var readyItems = new List<AutoPreFlightItem>();
        var needManual = new List<FolderCardVm>();
        int protectedCount = 0;
        int validAutoCount = 0;

        async Task RunPreFlightScanAsync()
        {
            readyItems.Clear();
            needManual.Clear();
            protectedCount = 0;
            validAutoCount = 0;

            await Task.Run(() =>
            {
                foreach (var vm in _allFolders)
                {
                    var origin = GetEffectiveOrigin(vm);
                    if (origin is FolderOriginKind.Manual or FolderOriginKind.External or FolderOriginKind.Style)
                    {
                        if (!includeProtected)
                        {
                            protectedCount++;
                            continue;
                        }
                        var cand = _scanner.FindBestNonExcluded(vm.FolderPath, _exclusions);
                        if (cand is not null)
                            readyItems.Add(new AutoPreFlightItem { Folder = vm, Candidate = cand, Reason = $"强制重扫（原：{GetOriginBadgeVisual(origin).Label}）" });
                        else
                            needManual.Add(vm);
                        continue;
                    }

                    if (origin == FolderOriginKind.Auto && !string.IsNullOrEmpty(vm.Inspection.ResolvedIconPath) && File.Exists(vm.Inspection.ResolvedIconPath))
                    {
                        ExclusionMatchResult? match = null;
                        try { match = _exclusions.FindBestMatch(File.ReadAllBytes(vm.Inspection.ResolvedIconPath)); } catch { }

                        if (match is not null)
                        {
                            if (!includeExcludedAuto) { validAutoCount++; continue; }
                            var replacement = _scanner.FindBestNonExcluded(vm.FolderPath, _exclusions);
                            if (replacement is not null)
                                readyItems.Add(new AutoPreFlightItem { Folder = vm, Candidate = replacement, Reason = $"原图命中排除「{match.Entry.Name}」" });
                            else
                                needManual.Add(vm);
                        }
                        else if (includeValidAuto)
                        {
                            var cand = _scanner.FindBestNonExcluded(vm.FolderPath, _exclusions);
                            if (cand is not null)
                                readyItems.Add(new AutoPreFlightItem { Folder = vm, Candidate = cand, Reason = "重选更佳图标" });
                            else
                                validAutoCount++;
                        }
                        else
                        {
                            validAutoCount++;
                        }
                        continue;
                    }

                    // Unset
                    if (!includeUnset) continue;
                    var best = _scanner.FindBestNonExcluded(vm.FolderPath, _exclusions);
                    if (best is not null)
                        readyItems.Add(new AutoPreFlightItem { Folder = vm, Candidate = best, Reason = "未设图标" });
                    else
                        needManual.Add(vm);
                }
            });
        }

        SetBusy(true, "正在扫描目录状态与候选图标...");
        try { await RunPreFlightScanAsync(); }
        finally { SetBusy(false); }

        var rootPanel = new StackPanel { Spacing = 10, MinWidth = 520 };
        var summaryText = new TextBlock { FontSize = 12, Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
        var listPanel = new StackPanel { Spacing = 6 };
        var scroll = new ScrollViewer { MaxHeight = 330, Content = listPanel };
        ContentDialog? dlg = null;

        // 顶部策略勾选栏（实时重扫，完全交给用户掌控！）
        var stratGrid = new Grid { ColumnSpacing = 12, RowSpacing = 2 };
        stratGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stratGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stratGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stratGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var chkUnset = new CheckBox { Content = "处理未设图标目录", IsChecked = true, FontSize = 12 };
        var chkExclAuto = new CheckBox { Content = "重扫命中排除库的目录", IsChecked = true, FontSize = 12 };
        var chkValidAuto = new CheckBox { Content = "包含已自动设置的目录", IsChecked = false, FontSize = 12 };
        var chkProtected = new CheckBox { Content = "允许覆盖手动/外部/样式", IsChecked = false, FontSize = 12 };

        Grid.SetColumn(chkUnset, 0); Grid.SetRow(chkUnset, 0);
        Grid.SetColumn(chkExclAuto, 1); Grid.SetRow(chkExclAuto, 0);
        Grid.SetColumn(chkValidAuto, 0); Grid.SetRow(chkValidAuto, 1);
        Grid.SetColumn(chkProtected, 1); Grid.SetRow(chkProtected, 1);
        stratGrid.Children.Add(chkUnset);
        stratGrid.Children.Add(chkExclAuto);
        stratGrid.Children.Add(chkValidAuto);
        stratGrid.Children.Add(chkProtected);

        var stratCard = new Border
        {
            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Child = stratGrid
        };

        void RebuildPreFlightList()
        {
            int checkedCount = readyItems.Count(x => x.IsChecked);
            summaryText.Text = $"待应用 {readyItems.Count} 个（已勾 {checkedCount} 个） · 需手动处理 {needManual.Count} 个 · 受保护跳过 {protectedCount} 个 · 保留正常 {validAutoCount} 个";
            if (dlg is not null)
            {
                dlg.IsPrimaryButtonEnabled = checkedCount > 0;
                dlg.PrimaryButtonText = checkedCount > 0 ? $"确认应用所选 ({checkedCount})" : "无待应用项";
            }

            listPanel.Children.Clear();
            if (readyItems.Count == 0 && needManual.Count == 0)
            {
                listPanel.Children.Add(new Border
                {
                    Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14),
                    Child = new TextBlock
                    {
                        Text = "当前策略下所有目录均已就绪。如需重新扫描已有图标的目录，可直接勾选上方「包含已自动设置的目录」或「允许覆盖手动/外部/样式」。",
                        FontSize = 12,
                        Opacity = 0.78,
                        TextWrapping = TextWrapping.Wrap
                    }
                });
                return;
            }

            foreach (var item in readyItems)
            {
                var row = new Border
                {
                    Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                    BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 7, 10, 7)
                };
                var g = new Grid { ColumnSpacing = 10 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var capItem = item;
                var chk = new CheckBox { IsChecked = capItem.IsChecked, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
                chk.Checked += (_, _) => { capItem.IsChecked = true; RebuildPreFlightList(); };
                chk.Unchecked += (_, _) => { capItem.IsChecked = false; RebuildPreFlightList(); };

                var img = new Image { Width = 36, Height = 36 };
                _ = SetImageFromPngBytesAsync(img, IcoCodec.ExtractBestPng(capItem.Candidate.OptimizedIcoBytes));

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
                info.Children.Add(new TextBlock { Text = capItem.Folder.Name, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(new TextBlock { Text = $"{capItem.Reason} → {capItem.Candidate.SourceLabel} ({capItem.Candidate.MaxPixelSize}px)", FontSize = 11, Opacity = 0.68, TextTrimming = TextTrimming.CharacterEllipsis });

                var exclBtn = new Button { Content = "排除此图", Padding = new Thickness(8, 3, 8, 3), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
                exclBtn.Click += async (_, _) =>
                {
                    await Task.Run(() => _exclusions.AddFromIco(null, capItem.Candidate.OptimizedIcoBytes));
                    RenderExclusionLibrary();
                    var next = await Task.Run(() => _scanner.FindBestNonExcluded(capItem.Folder.FolderPath, _exclusions));
                    if (next is not null)
                    {
                        capItem.Candidate = next;
                    }
                    else
                    {
                        readyItems.Remove(capItem);
                        needManual.Add(capItem.Folder);
                    }
                    RebuildPreFlightList();
                };

                Grid.SetColumn(img, 1);
                Grid.SetColumn(info, 2);
                Grid.SetColumn(exclBtn, 3);
                g.Children.Add(chk);
                g.Children.Add(img);
                g.Children.Add(info);
                g.Children.Add(exclBtn);
                row.Child = g;
                listPanel.Children.Add(row);
            }

            if (needManual.Count > 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = $"需手动处理（{needManual.Count} 个目录无可用非排除候选，可直接选图或定位）：",
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Margin = new Thickness(0, 8, 0, 2)
                });
                foreach (var vm in needManual.ToList())
                {
                    var capVm = vm;
                    var mRow = new Border
                    {
                        Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                        BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(10, 6, 10, 6)
                    };
                    var mg = new Grid { ColumnSpacing = 8 };
                    mg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    mg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    mg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    mg.Children.Add(new TextBlock { Text = capVm.Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

                    var pickBtn = new Button { Content = "选图/ICO", Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
                    pickBtn.Click += async (_, _) =>
                    {
                        var file = await PickImageOrIcoFileAsync();
                        if (file is null) return;
                        var ico = await Task.Run(() => IcoCodec.ConvertImageFileToPngIco(file.Path));
                        var res = await _writer.ApplyIconBytesAsync(capVm.FolderPath, ico);
                        if (res.Ok)
                        {
                            RecordFolderOrigin(capVm.FolderPath, FolderOriginKind.Manual);
                            needManual.Remove(capVm);
                            await RefreshSingleFolderAsync(capVm.FolderPath);
                            RebuildPreFlightList();
                        }
                    };
                    var focusBtn = new Button { Content = "去处理", Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
                    focusBtn.Click += (_, _) =>
                    {
                        SelectFolder(capVm);
                        dlg?.Hide();
                    };

                    Grid.SetColumn(pickBtn, 1);
                    Grid.SetColumn(focusBtn, 2);
                    mg.Children.Add(pickBtn);
                    mg.Children.Add(focusBtn);
                    mRow.Child = mg;
                    listPanel.Children.Add(mRow);
                }
            }
        }

        async void OnStrategyChanged(object s, RoutedEventArgs args)
        {
            includeUnset = chkUnset.IsChecked == true;
            includeExcludedAuto = chkExclAuto.IsChecked == true;
            includeValidAuto = chkValidAuto.IsChecked == true;
            includeProtected = chkProtected.IsChecked == true;
            await RunPreFlightScanAsync();
            RebuildPreFlightList();
        }

        chkUnset.Checked += OnStrategyChanged; chkUnset.Unchecked += OnStrategyChanged;
        chkExclAuto.Checked += OnStrategyChanged; chkExclAuto.Unchecked += OnStrategyChanged;
        chkValidAuto.Checked += OnStrategyChanged; chkValidAuto.Unchecked += OnStrategyChanged;
        chkProtected.Checked += OnStrategyChanged; chkProtected.Unchecked += OnStrategyChanged;

        rootPanel.Children.Add(stratCard);
        rootPanel.Children.Add(summaryText);
        rootPanel.Children.Add(scroll);

        dlg = new ContentDialog
        {
            Title = "智能自动设置 · 策略与预检确认",
            Content = rootPanel,
            PrimaryButtonText = "确认应用所选",
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.Content.XamlRoot
        };
        RebuildPreFlightList();

        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

        var toApply = readyItems.Where(i => i.IsChecked).ToList();
        if (toApply.Count == 0) return;

        SetBusy(true, $"正在批量应用 {toApply.Count} 个文件夹图标...");
        int applied = 0;
        try
        {
            foreach (var item in toApply)
            {
                var res = await _writer.ApplyIconBytesAsync(item.Folder.FolderPath, item.Candidate.OptimizedIcoBytes);
                if (res.Ok)
                {
                    RecordFolderOrigin(item.Folder.FolderPath, FolderOriginKind.Auto);
                    applied++;
                }
            }
            await LoadRootFolderAsync(RootFolderBox.Text.Trim());
            SetStatus("success", $"智能批量应用完成：成功 {applied} 个（保护跳过 {protectedCount} 个）。");
        }
        finally { SetBusy(false); }
    }

    // ==================== 右侧详情面板：目录内选图 + 原生系统图标 + 其他动作 ====================
    private async void InspPickInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null) return;
        var folder = _selectedFolder;
        SetBusy(true, $"正在扫描「{folder.Name}」内所有 ICO / EXE 图标...");
        List<IconCandidate> candidates;
        try
        {
            candidates = await Task.Run(() => _scanner.ScanCandidates(folder.FolderPath, _exclusions));
        }
        finally { SetBusy(false); }

        if (candidates.Count == 0)
        {
            SetStatus("warning", $"「{folder.Name}」内未找到任何 ICO 或 EXE 图标资源。");
            return;
        }

        var listPanel = new StackPanel { Spacing = 8, MinWidth = 460 };
        var scroll = new ScrollViewer { MaxHeight = 380, Content = listPanel };
        ContentDialog? dlg = null;

        foreach (var cand in candidates)
        {
            var cap = cand;
            var row = new Border
            {
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8)
            };
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var img = new Image { Width = 44, Height = 44 };
            _ = SetImageFromPngBytesAsync(img, IcoCodec.ExtractBestPng(cap.OptimizedIcoBytes));

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            info.Children.Add(new TextBlock { Text = cap.SourceLabel, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            string sub = $"{cap.MaxPixelSize}px · {cap.OptimizedIcoBytes.Length / 1024} KB"
                         + (cap.IsExcluded ? $" · 已匹配排除「{cap.ExclusionName}」({cap.ExclusionSimilarity * 100:F0}%)" : "");
            info.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 11,
                Opacity = cap.IsExcluded ? 0.9 : 0.65,
                Foreground = cap.IsExcluded ? new SolidColorBrush(Color.FromArgb(255, 251, 191, 36)) : null
            });

            var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var applyBtn = new Button { Content = "应用", Style = (Style)Application.Current.Resources["AccentButtonStyle"], Padding = new Thickness(10, 4, 10, 4), FontSize = 12 };
            applyBtn.Click += async (_, _) =>
            {
                dlg?.Hide();
                var res = await _writer.ApplyIconBytesAsync(folder.FolderPath, cap.OptimizedIcoBytes);
                if (res.Ok) RecordFolderOrigin(folder.FolderPath, FolderOriginKind.Manual);
                await RefreshSingleFolderAsync(folder.FolderPath);
                SetStatus(res.Ok ? "success" : "error", $"已从目录内选用「{cap.SourceLabel}」（{res.OptimizedBytes / 1024} KB）");
            };
            var exclBtn = new Button { Content = "排除", Padding = new Thickness(8, 4, 8, 4), FontSize = 12 };
            exclBtn.Click += async (_, _) =>
            {
                await Task.Run(() => _exclusions.AddFromIco(null, cap.OptimizedIcoBytes));
                RenderExclusionLibrary();
                exclBtn.Content = "已排除";
                exclBtn.IsEnabled = false;
            };
            acts.Children.Add(applyBtn);
            acts.Children.Add(exclBtn);

            Grid.SetColumn(info, 1);
            Grid.SetColumn(acts, 2);
            g.Children.Add(img);
            g.Children.Add(info);
            g.Children.Add(acts);
            row.Child = g;
            listPanel.Children.Add(row);
        }

        dlg = new ContentDialog
        {
            Title = $"目录内图标（{folder.Name} · 共 {candidates.Count} 个）",
            Content = scroll,
            CloseButtonText = "关闭",
            XamlRoot = this.Content.XamlRoot
        };
        await dlg.ShowAsync();
    }

    private async void InspSystemIcon_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null) return;
        var hwnd = WindowNative.GetWindowHandle(this);
        var ico = NativeIconPickerService.PickSystemIconIco(hwnd);
        if (ico is null) return;

        var res = await _writer.ApplyIconBytesAsync(_selectedFolder.FolderPath, ico);
        if (res.Ok) RecordFolderOrigin(_selectedFolder.FolderPath, FolderOriginKind.Manual);
        await RefreshSingleFolderAsync(_selectedFolder.FolderPath);
        SetStatus(res.Ok ? "success" : "error", $"已应用 Windows 系统图标（{res.OptimizedBytes / 1024} KB）");
    }

    private async void InspAutoMatch_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null) return;
        SetBusy(true, $"正在扫描 {_selectedFolder.Name} 的最佳图标...");
        try
        {
            var target = _selectedFolder.FolderPath;
            var best = await Task.Run(() => _scanner.FindBestNonExcluded(target, _exclusions));
            if (best is null)
            {
                SetStatus("warning", $"未在 {_selectedFolder.Name} 找到非排除的有效图标，可点击「目录内选图」或「1:1 截图」。");
                return;
            }
            var res = await _writer.ApplyIconBytesAsync(target, best.OptimizedIcoBytes);
            if (res.Ok) RecordFolderOrigin(target, FolderOriginKind.Auto);
            await RefreshSingleFolderAsync(target);
            SetStatus(res.Ok ? "success" : "error", $"{_selectedFolder.Name}：{res.Message}（来源：{best.SourceLabel}，{res.OptimizedBytes / 1024} KB）");
        }
        finally { SetBusy(false); }
    }

    private async void InspSnip_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null) return;
        var ico = await RunSquareSnipWithWindowHideAsync();
        if (ico is null) return;
        var res = await _writer.ApplyIconBytesAsync(_selectedFolder.FolderPath, ico);
        if (res.Ok) RecordFolderOrigin(_selectedFolder.FolderPath, FolderOriginKind.Manual);
        await RefreshSingleFolderAsync(_selectedFolder.FolderPath);
        SetStatus(res.Ok ? "success" : "error", $"截图取图完成：{res.Message}（{res.OptimizedBytes / 1024} KB）");
    }

    private async void InspPickFile_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null) return;
        var file = await PickImageOrIcoFileAsync();
        if (file is null) return;
        var ico = await Task.Run(() => IcoCodec.ConvertImageFileToPngIco(file.Path));
        var res = await _writer.ApplyIconBytesAsync(_selectedFolder.FolderPath, ico);
        if (res.Ok) RecordFolderOrigin(_selectedFolder.FolderPath, FolderOriginKind.Manual);
        await RefreshSingleFolderAsync(_selectedFolder.FolderPath);
        SetStatus(res.Ok ? "success" : "error", $"已应用所选图片：{res.Message}（{res.OptimizedBytes / 1024} KB）");
    }

    private void InspOpenStyles_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is not null)
        {
            _styleTargetFolderPath = _selectedFolder.FolderPath;
            _styleTargetManualOverride = false;
        }
        MainNav.SelectedItem = NavStylesItem;
        UpdateStyleTargetHeader();
        if (!string.IsNullOrEmpty(_styleTargetFolderPath))
        {
            _ = HarvestThumbsForTargetAsync();
        }
    }

    private async void InspCollect_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder?.Inspection.ResolvedIconPath is not string p || !File.Exists(p)) return;
        var item = await Task.Run(() => _library.ImportIcoBytes(File.ReadAllBytes(p), _selectedFolder.Name));
        InspCollectText.Text = "已收藏";
        InspCollectIcon.Glyph = "\uE735";
        var blue = new SolidColorBrush(Color.FromArgb(255, 96, 165, 250));
        InspCollectIcon.Foreground = blue;
        InspCollectText.Foreground = blue;
        SetStatus("success", $"已收藏到图标库：{item.DisplayName}（{item.SizeBytes / 1024} KB）");
    }

    private async void InspRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null) return;
        var res = await _writer.RestoreDefaultAsync(_selectedFolder.FolderPath);
        RecordFolderOrigin(_selectedFolder.FolderPath, FolderOriginKind.Unset);
        if (res.UndoSnapshot is not null)
        {
            _lastUndo = res.UndoSnapshot;
            UndoRestoreBtn.Visibility = Visibility.Visible;
        }
        await RefreshSingleFolderAsync(_selectedFolder.FolderPath);
        SetStatus("info", $"{_selectedFolder.Name}：{res.Message}");
    }

    private async void UndoRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_lastUndo is null) return;
        var snap = _lastUndo;
        _lastUndo = null;
        UndoRestoreBtn.Visibility = Visibility.Collapsed;
        var res = await _writer.RestoreFromSnapshotAsync(snap);
        await RefreshSingleFolderAsync(snap.FolderPath);
        SetStatus(res.Ok ? "success" : "error", res.Message);
    }

    private async void InspExclude_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder?.Inspection.ResolvedIconPath is not string p || !File.Exists(p)) return;
        var entry = await Task.Run(() => _exclusions.AddFromIco(null, File.ReadAllBytes(p)));
        RenderExclusionLibrary();
        if (_selectedFolder is not null) _ = UpdateInspectorBottomButtonStatesAsync(_selectedFolder);
        SetStatus("success", $"已加入视觉排除库（{entry.Name}，独立 PNG 存储），后续智能扫描将自动跳过相似图标。");
    }

    private void InspOpenDir_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is not null) OpenInExplorer(_selectedFolder.FolderPath);
    }

    private void InspectorCard_DragOver(object sender, DragEventArgs e) => e.AcceptedOperation = DataPackageOperation.Copy;

    private async void InspectorCard_Drop(object sender, DragEventArgs e)
    {
        if (_selectedFolder is null) return;
        await HandleDropOnFolderAsync(_selectedFolder.FolderPath, e);
    }

    private async Task HandleDropOnFolderAsync(string folderPath, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        if (items.FirstOrDefault() is not StorageFile file) return;

        try
        {
            byte[] ico;
            if (Path.GetExtension(file.Path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                var extracted = await Task.Run(() => IcoCodec.ExtractIconsFromExecutable(file.Path, 1));
                if (extracted.Count == 0) { SetStatus("warning", "该 EXE 不含有效图标资源。"); return; }
                ico = extracted[0].OptimizedIco;
            }
            else
            {
                ico = await Task.Run(() => IcoCodec.ConvertImageFileToPngIco(file.Path));
            }
            var res = await _writer.ApplyIconBytesAsync(folderPath, ico);
            if (res.Ok) RecordFolderOrigin(folderPath, FolderOriginKind.Manual);
            await RefreshSingleFolderAsync(folderPath);
            SetStatus(res.Ok ? "success" : "error", $"拖拽换图成功：{res.Message}（{res.OptimizedBytes / 1024} KB）");
        }
        catch (Exception ex)
        {
            SetStatus("error", $"拖拽换图失败：{ex.Message}");
        }
    }

    private async Task RefreshSingleFolderAsync(string folderPath)
    {
        var idx = _allFolders.FindIndex(f => string.Equals(f.FolderPath, folderPath, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            var di = new DirectoryInfo(folderPath);
            var updated = new FolderCardVm(folderPath, di.Name, di.CreationTime, di.LastWriteTime, _writer.Inspect(folderPath));
            _allFolders[idx] = updated;
            if (_selectedFolder is not null && string.Equals(_selectedFolder.FolderPath, folderPath, StringComparison.OrdinalIgnoreCase))
            {
                SelectFolder(updated);
                return;
            }
        }
        RenderFolderGrid();
    }

    private void SearchFolderBox_TextChanged(object sender, TextChangedEventArgs e) => RenderFolderGrid();
    private void SortBox_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_isInitializing) RenderFolderGrid(); }
    private void FilterAll_Click(object sender, RoutedEventArgs e) => SetFilterMode("all");
    private void FilterUnset_Click(object sender, RoutedEventArgs e) => SetFilterMode("unset");
    private void FilterSet_Click(object sender, RoutedEventArgs e) => SetFilterMode("set");

    private void SetFilterMode(string mode)
    {
        _filterMode = mode;
        var acc = (Style)Application.Current.Resources["AccentButtonStyle"];
        var def = (Style)Application.Current.Resources["DefaultButtonStyle"];
        FilterAllBtn.Style = mode == "all" ? acc : def;
        FilterUnsetBtn.Style = mode == "unset" ? acc : def;
        FilterSetBtn.Style = mode == "set" ? acc : def;
        RenderFolderGrid();
    }

    // ==================== 页面 2：文件夹样式工坊（显式目标锁定 + 3 子标签） ====================
    private void InitDemoCandidates()
    {
        _isRealCandidates = false;
        _candidateThumbs = FolderStyleComposer.GetDemoThumbnails().ToList();
        _selectedThumbIndices = Enumerable.Range(0, Math.Min(4, _candidateThumbs.Count)).ToList();
    }

    private List<byte[]> GetActiveSelectedThumbBytes()
    {
        var list = new List<byte[]>();
        foreach (var idx in _selectedThumbIndices)
        {
            if (idx >= 0 && idx < _candidateThumbs.Count)
                list.Add(_candidateThumbs[idx].PngBytes);
        }
        return list;
    }

    private void BuildStyleStudioVisuals()
    {
        BuildPeekLayoutCards();
        BuildCategoryPresetCards();
        BuildShellStyleCards();
        BuildColorSwatches();
        BuildBadgeButtons();
        BuildBadgeBackdropPills();
        RenderCandidateThumbsGrid();
        UpdateStyleTargetHeader();
    }

    private void UpdateStyleTargetHeader()
    {
        if (StyleTargetNameText is null || ApplyStyleBtnText is null || StyleUnbindTargetBtn is null) return;
        bool hasTarget = !string.IsNullOrEmpty(_styleTargetFolderPath) && Directory.Exists(_styleTargetFolderPath);
        if (hasTarget)
        {
            var name = Path.GetFileName(_styleTargetFolderPath!.TrimEnd('\\', '/'));
            StyleTargetNameText.Text = name;
            StyleTargetPathText.Text = _styleTargetFolderPath;
            StyleTargetBadgeText.Text = "已锁定目标";
            StyleTargetBadge.Background = new SolidColorBrush(Color.FromArgb(40, 56, 189, 248));
            StyleTargetBadgeText.Foreground = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            StyleTargetHeroCard.BorderBrush = new SolidColorBrush(Color.FromArgb(140, 56, 189, 248));
            ApplyStyleBtnText.Text = $"合成并应用到「{name}」";
            StyleUnbindTargetBtn.Visibility = Visibility.Visible;

            var insp = _writer.Inspect(_styleTargetFolderPath);
            var di = new DirectoryInfo(_styleTargetFolderPath);
            _ = LoadFolderPreviewIntoAsync(new FolderCardVm(_styleTargetFolderPath, name, di.CreationTime, di.LastWriteTime, insp), StyleTargetIconImg);
        }
        else
        {
            _styleTargetFolderPath = null;
            StyleTargetNameText.Text = "仅预览模式（未锁定目录）";
            StyleTargetPathText.Text = "点击右侧「选择目标文件夹」，或在工作台选中目录后点击「定制文件夹样式」";
            StyleTargetBadgeText.Text = "仅预览";
            StyleTargetBadge.Background = new SolidColorBrush(Color.FromArgb(36, 148, 163, 184));
            StyleTargetBadgeText.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
            StyleTargetHeroCard.BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
            ApplyStyleBtnText.Text = "选择目标文件夹并应用";
            StyleUnbindTargetBtn.Visibility = Visibility.Collapsed;

            var defaultPng = Path.Combine(AppContext.BaseDirectory, "Assets", "Folico.png");
            if (File.Exists(defaultPng)) StyleTargetIconImg.Source = new BitmapImage(new Uri(defaultPng));
        }

        // 若用户在样式页手动绑定了外部目录，而工作台当前选中的是另一个目录，给出清晰一键切换按钮
        bool showSyncBtn = _selectedFolder is not null &&
                           !string.Equals(_selectedFolder.FolderPath, _styleTargetFolderPath, StringComparison.OrdinalIgnoreCase);
        StyleSyncWorkbenchBtn.Visibility = showSyncBtn ? Visibility.Visible : Visibility.Collapsed;
        if (showSyncBtn && _selectedFolder is not null)
        {
            StyleSyncWorkbenchBtn.Content = $"切到「{_selectedFolder.Name}」";
        }
    }

    private async void StyleSyncWorkbench_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null) return;
        _styleTargetFolderPath = _selectedFolder.FolderPath;
        _styleTargetManualOverride = false;
        UpdateStyleTargetHeader();
        await HarvestThumbsForTargetAsync();
    }

    private async void StylePickTargetFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        _styleTargetFolderPath = folder.Path;
        _styleTargetManualOverride = true;
        UpdateStyleTargetHeader();
        await HarvestThumbsForTargetAsync();
    }

    private void StyleUnbindTarget_Click(object sender, RoutedEventArgs e)
    {
        _styleTargetFolderPath = null;
        _styleTargetManualOverride = true;
        InitDemoCandidates();
        StyleThumbCountText.Text = "当前展示 8 张示例素材；绑定目标目录后自动扫描真实图片/视频/图标";
        UpdateStyleTargetHeader();
        RenderCandidateThumbsGrid();
        BuildPeekLayoutCards();
        UpdateStylePreview();
    }

    private void StyleSubTabShell_Click(object sender, RoutedEventArgs e) => SwitchStyleSubTab(0);
    private void StyleSubTabBadge_Click(object sender, RoutedEventArgs e) => SwitchStyleSubTab(1);
    private void StyleSubTabThumbs_Click(object sender, RoutedEventArgs e) => SwitchStyleSubTab(2);

    private void SwitchStyleSubTab(int idx)
    {
        _styleSubTabIndex = idx;
        StyleSubPanelShell.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
        StyleSubPanelBadge.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        StyleSubPanelThumbs.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
        var acc = (Style)Application.Current.Resources["AccentButtonStyle"];
        var def = (Style)Application.Current.Resources["DefaultButtonStyle"];
        StyleSubTabShellBtn.Style = idx == 0 ? acc : def;
        StyleSubTabBadgeBtn.Style = idx == 1 ? acc : def;
        StyleSubTabThumbsBtn.Style = idx == 2 ? acc : def;
    }

    private void BuildPeekLayoutCards()
    {
        (FolderPeekLayout Layout, string Title, string Sub)[] defs =
        [
            (FolderPeekLayout.Grid4,  "四宫格视窗", "按实有数排 1~4 张"),
            (FolderPeekLayout.Hero1,  "单图大封面", "高清大图探出"),
            (FolderPeekLayout.Fan2,   "双卡扇形",   "双封面微倾展开"),
            (FolderPeekLayout.Stack3, "三联堆叠",   "多图错落层叠"),
        ];

        var thumbs = GetActiveSelectedThumbBytes();
        bool firstInit = _peekCardBorders[0] is null;
        if (firstInit) PeekLayoutsGrid.Children.Clear();

        for (int i = 0; i < defs.Length; i++)
        {
            var (layout, title, sub) = defs[i];
            bool active = _styleLayout == layout;
            Border card;
            Image img;

            if (firstInit)
            {
                card = new Border
                {
                    Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8)
                };
                var sp = new StackPanel { Spacing = 5, HorizontalAlignment = HorizontalAlignment.Center };
                img = new Image { Width = 54, Height = 54, HorizontalAlignment = HorizontalAlignment.Center };
                sp.Children.Add(img);
                sp.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
                sp.Children.Add(new TextBlock { Text = sub, FontSize = 10, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                card.Child = sp;

                var capLayout = layout;
                card.PointerPressed += (_, _) => SetPeekLayout(capLayout);
                Grid.SetColumn(card, i);
                PeekLayoutsGrid.Children.Add(card);
                _peekCardBorders[i] = card;
                _peekCardImages[i] = img;
            }
            else
            {
                card = _peekCardBorders[i]!;
                img = _peekCardImages[i]!;
            }

            card.BorderBrush = active
                ? new SolidColorBrush(Color.FromArgb(255, 56, 189, 248))
                : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
            card.BorderThickness = new Thickness(active ? 2 : 1);

            var previewPng = FolderStyleComposer.ComposePreviewPng(
                new FolderStyleConfig(_styleShell, layout, _customPrimaryHex, _customSecondaryHex, "none"),
                thumbs,
                useDemoIfEmpty: !_isRealCandidates);
            _ = SetImageFromPngBytesAsync(img, previewPng);
        }
    }

    private void BuildCategoryPresetCards()
    {
        CategoryPresetsGrid.Children.Clear();
        var presets = FolderStyleComposer.BuiltInCategoryPresets;
        for (int i = 0; i < presets.Count; i++)
        {
            var preset = presets[i];
            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8)
            };

            var sp = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
            var img = new Image { Width = 50, Height = 50, HorizontalAlignment = HorizontalAlignment.Center };
            var png = FolderStyleComposer.ComposePreviewPng(preset.Style, null, useDemoIfEmpty: false);
            _ = SetImageFromPngBytesAsync(img, png);

            sp.Children.Add(img);
            sp.Children.Add(new TextBlock { Text = preset.Name, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = preset.Description, FontSize = 10, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            card.Child = sp;

            var cap = preset;
            card.PointerPressed += (_, _) =>
            {
                _styleIsCategoryMode = true;
                _styleShell = cap.Style.ShellStyle;
                _customPrimaryHex = cap.Style.PrimaryColorHex;
                _customSecondaryHex = cap.Style.SecondaryColorHex;
                _styleBadgeBackdrop = cap.Style.BadgeBackdrop;
                int cIdx = Array.FindIndex(ColorPairs, p => p.Primary.Equals(cap.Style.PrimaryColorHex, StringComparison.OrdinalIgnoreCase));
                _styleColorIdx = cIdx;
                int bIdx = Array.FindIndex(BadgeDefs, b => b.Key.Equals(cap.Style.BadgeKey, StringComparison.OrdinalIgnoreCase));
                if (bIdx >= 0) _styleBadgeIdx = bIdx;
                BuildShellStyleCards();
                BuildColorSwatches();
                BuildBadgeButtons();
                BuildBadgeBackdropPills();
                UpdateStylePreview();
            };

            Grid.SetColumn(card, i % 4);
            Grid.SetRow(card, i / 4);
            CategoryPresetsGrid.Children.Add(card);
        }
    }

    private void BuildShellStyleCards()
    {
        bool firstInit = _shellCardBorders[0] is null;
        if (firstInit) ShellStylesGrid.Children.Clear();

        for (int i = 0; i < ShellStyleDefs.Length; i++)
        {
            var (style, title, sub) = ShellStyleDefs[i];
            bool active = _styleShell == style;
            Border card;
            Image img;

            if (firstInit)
            {
                card = new Border
                {
                    Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(7)
                };
                var sp = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
                img = new Image { Width = 46, Height = 46, HorizontalAlignment = HorizontalAlignment.Center };
                sp.Children.Add(img);
                sp.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
                sp.Children.Add(new TextBlock { Text = sub, FontSize = 9, Opacity = 0.62, HorizontalAlignment = HorizontalAlignment.Center });
                card.Child = sp;

                var cap = style;
                card.PointerPressed += (_, _) =>
                {
                    _styleShell = cap;
                    UpdateShellCardBordersOnly();
                    BuildPeekLayoutCards();
                    UpdateStylePreview();
                };

                Grid.SetColumn(card, i % 4);
                Grid.SetRow(card, i / 4);
                ShellStylesGrid.Children.Add(card);
                _shellCardBorders[i] = card;
                _shellCardImages[i] = img;
            }
            else
            {
                card = _shellCardBorders[i]!;
                img = _shellCardImages[i]!;
            }

            card.BorderBrush = active
                ? new SolidColorBrush(Color.FromArgb(255, 56, 189, 248))
                : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
            card.BorderThickness = new Thickness(active ? 2 : 1);

            var png = FolderStyleComposer.ComposePreviewPng(
                new FolderStyleConfig(style, FolderPeekLayout.CategoryOnly, _customPrimaryHex, _customSecondaryHex, "none"),
                null,
                useDemoIfEmpty: false);
            _ = SetImageFromPngBytesAsync(img, png);
        }
    }

    private void UpdateShellCardBordersOnly()
    {
        for (int i = 0; i < ShellStyleDefs.Length; i++)
        {
            var card = _shellCardBorders[i];
            if (card is null) continue;
            bool active = _styleShell == ShellStyleDefs[i].Style;
            card.BorderBrush = active
                ? new SolidColorBrush(Color.FromArgb(255, 56, 189, 248))
                : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
            card.BorderThickness = new Thickness(active ? 2 : 1);
        }
    }

    private async void ScheduleDebouncedColorRefreshAsync()
    {
        _colorDebounceCts?.Cancel();
        _colorDebounceCts = new CancellationTokenSource();
        var token = _colorDebounceCts.Token;
        try
        {
            await Task.Delay(65, token);
            if (token.IsCancellationRequested) return;
            UpdateStylePreview();
            BuildShellStyleCards();
            BuildPeekLayoutCards();
        }
        catch (TaskCanceledException) { }
    }

    private void BuildColorSwatches()
    {
        ColorSwatchesPanel.Children.Clear();
        ColorSwatchesPanel.Spacing = 6;
        for (int i = 0; i < ColorPairs.Length; i++)
        {
            var c = ColorPairs[i];
            bool active = _styleColorIdx == i;
            var ring = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(2),
                BorderThickness = new Thickness(active ? 2 : 0),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248))
            };
            var dot = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = c.SwatchA, Offset = 0 },
                        new GradientStop { Color = c.SwatchB, Offset = 1 }
                    }
                }
            };
            ToolTipService.SetToolTip(ring, c.Name);
            ring.Child = dot;
            int idxCap = i;
            ring.PointerPressed += (_, _) =>
            {
                _styleColorIdx = idxCap;
                _customPrimaryHex = ColorPairs[idxCap].Primary;
                _customSecondaryHex = ColorPairs[idxCap].Secondary;
                BuildColorSwatches();
                BuildShellStyleCards();
                BuildPeekLayoutCards();
                UpdateStylePreview();
            };
            ColorSwatchesPanel.Children.Add(ring);
        }
    }

    private void PrimaryColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isInitializing) return;
        var c = args.NewColor;
        _customPrimaryHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        _styleColorIdx = -1;
        BuildColorSwatches();
        ScheduleDebouncedColorRefreshAsync();
    }

    private void SecondaryColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isInitializing) return;
        var c = args.NewColor;
        _customSecondaryHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        _styleColorIdx = -1;
        BuildColorSwatches();
        ScheduleDebouncedColorRefreshAsync();
    }

    private string GetCustomBadgesDir()
    {
        var dir = Path.Combine(_dataDir, "badges");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private void BuildBadgeButtons()
    {
        if (BadgeCardsRepeater is null) return;
        var cards = new List<Border>();

        // 1. 内置「无角标」+ 10 枚现代 Fluent 2 彩色图标
        for (int i = 0; i < BadgeDefs.Length; i++)
        {
            var b = BadgeDefs[i];
            bool active = _styleBadgeIdx == i && string.IsNullOrEmpty(_customBadgePath);
            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                BorderBrush = active
                    ? new SolidColorBrush(Color.FromArgb(255, 56, 189, 248))
                    : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(active ? 2 : 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6)
            };

            var sp = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var png = FolderStyleComposer.GetBuiltInBadgePng(b.Key);
            if (png is not null)
            {
                var img = new Image { Width = 38, Height = 38, HorizontalAlignment = HorizontalAlignment.Center };
                _ = SetImageFromPngBytesAsync(img, png);
                sp.Children.Add(img);
            }
            else
            {
                sp.Children.Add(new FontIcon
                {
                    FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                    Glyph = b.Glyph,
                    FontSize = 22,
                    Opacity = 0.65,
                    Margin = new Thickness(0, 8, 0, 8)
                });
            }
            sp.Children.Add(new TextBlock { Text = b.Label, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
            card.Child = sp;

            int idxCap = i;
            card.PointerPressed += (_, _) =>
            {
                _styleBadgeIdx = idxCap;
                _customBadgePath = null;
                CustomBadgeLabel.Text = $"已选内置 Fluent 2 图标：{BadgeDefs[idxCap].Label}";
                BuildBadgeButtons();
                UpdateStylePreview();
            };
            cards.Add(card);
        }

        // 2. 用户永久保存的自定义角标库（<DataDir>\badges\*.png）
        var customFiles = Directory.EnumerateFiles(GetCustomBadgesDir(), "*.png")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();

        foreach (var filePath in customFiles)
        {
            var capPath = filePath;
            var fileName = Path.GetFileNameWithoutExtension(capPath);
            bool active = !string.IsNullOrEmpty(_customBadgePath) &&
                          string.Equals(_customBadgePath, capPath, StringComparison.OrdinalIgnoreCase);

            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                BorderBrush = active
                    ? new SolidColorBrush(Color.FromArgb(255, 56, 189, 248))
                    : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(active ? 2 : 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6)
            };

            var root = new Grid();
            var sp = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var img = new Image { Width = 38, Height = 38, HorizontalAlignment = HorizontalAlignment.Center };
            try { _ = SetImageFromPngBytesAsync(img, File.ReadAllBytes(capPath)); } catch { }
            sp.Children.Add(img);
            sp.Children.Add(new TextBlock
            {
                Text = fileName,
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            });
            root.Children.Add(sp);

            var delBtn = new Button
            {
                Content = "✕",
                Padding = new Thickness(4, 0, 4, 0),
                FontSize = 9,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top
            };
            ToolTipService.SetToolTip(delBtn, "从自定义角标库删除");
            delBtn.Click += (_, _) =>
            {
                try { File.Delete(capPath); } catch { }
                if (string.Equals(_customBadgePath, capPath, StringComparison.OrdinalIgnoreCase)) _customBadgePath = null;
                BuildBadgeButtons();
                UpdateStylePreview();
            };
            root.Children.Add(delBtn);

            card.Child = root;
            card.PointerPressed += (_, _) =>
            {
                _customBadgePath = capPath;
                CustomBadgeLabel.Text = $"已选自定义角标：{fileName}";
                BuildBadgeButtons();
                UpdateStylePreview();
            };
            cards.Add(card);
        }

        BadgeCardsRepeater.ItemsSource = cards;
    }

    private void BuildBadgeBackdropPills()
    {
        BadgeBackdropPillsPanel.Children.Clear();
        var acc = (Style)Application.Current.Resources["AccentButtonStyle"];
        var def = (Style)Application.Current.Resources["DefaultButtonStyle"];
        foreach (var (style, label) in BackdropDefs)
        {
            var cap = style;
            var btn = new Button
            {
                Content = label,
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11,
                Style = _styleBadgeBackdrop == cap ? acc : def
            };
            btn.Click += (_, _) =>
            {
                _styleBadgeBackdrop = cap;
                BuildBadgeBackdropPills();
                UpdateStylePreview();
            };
            BadgeBackdropPillsPanel.Children.Add(btn);
        }
    }

    private async void PickCustomBadgeBackdrop_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickImageOrIcoFileAsync();
        if (file is null) return;
        _customBadgeBackdropPath = file.Path;
        _styleBadgeBackdrop = BadgeBackdropStyle.CustomImage;
        BuildBadgeBackdropPills();
        UpdateStylePreview();
    }

    private void BadgeBackdropColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isInitializing) return;
        var c = args.NewColor;
        _styleBadgeBackdropColorHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        if (_styleBadgeBackdrop == BadgeBackdropStyle.None) _styleBadgeBackdrop = BadgeBackdropStyle.SolidRounded;
        BuildBadgeBackdropPills();
        UpdateStylePreview();
    }

    private void RenderCandidateThumbsGrid()
    {
        if (CandidateThumbsRepeater is null) return;
        var cards = new List<Border>(_candidateThumbs.Count);

        for (int i = 0; i < _candidateThumbs.Count; i++)
        {
            var item = _candidateThumbs[i];
            int orderPos = _selectedThumbIndices.IndexOf(i);
            bool selected = orderPos >= 0;

            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                BorderBrush = selected
                    ? new SolidColorBrush(Color.FromArgb(255, 56, 189, 248))
                    : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(selected ? 2 : 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6)
            };

            var root = new Grid();
            var content = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var img = new Image { Width = 62, Height = 62, HorizontalAlignment = HorizontalAlignment.Center };
            _ = SetImageFromPngBytesAsync(img, item.PngBytes);
            content.Children.Add(img);
            content.Children.Add(new TextBlock
            {
                Text = item.Label,
                FontSize = 10,
                Opacity = 0.8,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            });
            root.Children.Add(content);

            if (selected)
            {
                var badge = new Border
                {
                    Width = 20,
                    Height = 20,
                    CornerRadius = new CornerRadius(10),
                    Background = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248)),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock
                    {
                        Text = (orderPos + 1).ToString(),
                        FontSize = 11,
                        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                        Foreground = new SolidColorBrush(Colors.White),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                root.Children.Add(badge);
            }

            int idxCap = i;
            var exclBtn = new Button
            {
                Content = "✕",
                Padding = new Thickness(5, 1, 5, 1),
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top
            };
            ToolTipService.SetToolTip(exclBtn, _isRealCandidates ? "加入视觉排除库并自动补位（可撤销）" : "移出本次预览（可撤销）");
            exclBtn.Click += async (_, args) =>
            {
                if (idxCap >= _candidateThumbs.Count) return;
                var removed = _candidateThumbs[idxCap];
                string? exclId = null;
                if (_isRealCandidates)
                {
                    var entry = await Task.Run(() => _exclusions.AddFromPng(null, removed.PngBytes));
                    exclId = entry.Id;
                    RenderExclusionLibrary();
                }
                _lastExcludedThumb = (removed, idxCap, exclId);
                RemoveCandidateAt(idxCap);
                StyleUndoExcludeText.Text = $"已排除「{removed.Label}」并自动顺位补齐（剩余 {_candidateThumbs.Count} 张可选）";
                StyleUndoExcludeBar.Visibility = Visibility.Visible;
            };
            root.Children.Add(exclBtn);

            card.Child = root;
            card.PointerPressed += (_, _) => ToggleCandidateSelection(idxCap);
            cards.Add(card);
        }

        CandidateThumbsRepeater.ItemsSource = cards;
    }

    private void ToggleCandidateSelection(int idx)
    {
        if (idx < 0 || idx >= _candidateThumbs.Count) return;
        if (_selectedThumbIndices.Contains(idx))
        {
            _selectedThumbIndices.Remove(idx);
        }
        else
        {
            if (_selectedThumbIndices.Count >= 4) _selectedThumbIndices.RemoveAt(0);
            _selectedThumbIndices.Add(idx);
        }
        RenderCandidateThumbsGrid();
        BuildPeekLayoutCards();
        UpdateStylePreview();
    }

    private void RemoveCandidateAt(int idx)
    {
        if (idx < 0 || idx >= _candidateThumbs.Count) return;
        bool wasSelected = _selectedThumbIndices.Contains(idx);
        _candidateThumbs.RemoveAt(idx);
        _selectedThumbIndices = _selectedThumbIndices
            .Where(x => x != idx)
            .Select(x => x > idx ? x - 1 : x)
            .ToList();

        // 自动顺位补齐下一张未被选中的候选素材，确保用户排除后不会断档没图可选！
        if (wasSelected && _selectedThumbIndices.Count < 4)
        {
            for (int cand = 0; cand < _candidateThumbs.Count; cand++)
            {
                if (!_selectedThumbIndices.Contains(cand))
                {
                    _selectedThumbIndices.Add(cand);
                    break;
                }
            }
        }

        RenderCandidateThumbsGrid();
        BuildPeekLayoutCards();
        UpdateStylePreview();
    }

    private void UndoExcludeThumb_Click(object sender, RoutedEventArgs e)
    {
        if (_lastExcludedThumb is null) return;
        var (thumb, origIdx, exclId) = _lastExcludedThumb.Value;
        _lastExcludedThumb = null;
        StyleUndoExcludeBar.Visibility = Visibility.Collapsed;

        if (!string.IsNullOrEmpty(exclId))
        {
            _exclusions.RemoveCustom(exclId);
            RenderExclusionLibrary();
        }
        int insertIdx = Math.Clamp(origIdx, 0, _candidateThumbs.Count);
        _candidateThumbs.Insert(insertIdx, thumb);
        _selectedThumbIndices = _selectedThumbIndices.Select(x => x >= insertIdx ? x + 1 : x).ToList();
        if (_selectedThumbIndices.Count < 4) _selectedThumbIndices.Add(insertIdx);
        RenderCandidateThumbsGrid();
        BuildPeekLayoutCards();
        UpdateStylePreview();
    }

    private void TogglePreviewBg_Click(object sender, RoutedEventArgs e)
    {
        _previewLightBg = !_previewLightBg;
        StylePreviewStage.Background = new SolidColorBrush(_previewLightBg
            ? Color.FromArgb(255, 226, 232, 240)
            : Color.FromArgb(255, 24, 27, 34));
    }

    private void StyleModePeek_Click(object sender, RoutedEventArgs e)
    {
        _styleIsCategoryMode = false;
        StylePeekCard.Visibility = Visibility.Visible;
        StyleCategoryCard.Visibility = Visibility.Collapsed;
        StyleModePeekBtn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        StyleModeCatBtn.Style = (Style)Application.Current.Resources["DefaultButtonStyle"];
        UpdateStylePreview();
    }

    private void StyleModeCat_Click(object sender, RoutedEventArgs e)
    {
        _styleIsCategoryMode = true;
        StylePeekCard.Visibility = Visibility.Collapsed;
        StyleCategoryCard.Visibility = Visibility.Visible;
        StyleModeCatBtn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        StyleModePeekBtn.Style = (Style)Application.Current.Resources["DefaultButtonStyle"];
        UpdateStylePreview();
    }

    private void SetPeekLayout(FolderPeekLayout layout)
    {
        _styleLayout = layout;
        BuildPeekLayoutCards();
        UpdateStylePreview();
    }

    private FolderStyleConfig BuildCurrentStyleConfig()
    {
        var badge = BadgeDefs[Math.Clamp(_styleBadgeIdx, 0, BadgeDefs.Length - 1)].Key;
        var layout = _styleIsCategoryMode ? FolderPeekLayout.CategoryOnly : _styleLayout;
        return new FolderStyleConfig(
            _styleShell,
            layout,
            _customPrimaryHex,
            _customSecondaryHex,
            badge,
            _customFramePath,
            _customBadgePath,
            _styleBadgeBackdrop,
            _styleBadgeBackdropColorHex,
            _customBadgeBackdropPath,
            DrawOpaqueThumbBorder: false);
    }

    private void UpdateStylePreview()
    {
        if (StyleLivePreviewImg is null) return;
        var cfg = BuildCurrentStyleConfig();
        var rawThumbs = GetActiveSelectedThumbBytes();
        var png = FolderStyleComposer.ComposePreviewPng(cfg, rawThumbs, useDemoIfEmpty: !_isRealCandidates);
        _ = SetImageFromPngBytesAsync(StyleLivePreviewImg, png);

        var colName = _styleColorIdx >= 0 && _styleColorIdx < ColorPairs.Length ? ColorPairs[_styleColorIdx].Name : _customPrimaryHex;
        var layoutName = _styleIsCategoryMode
            ? $"分类预设 · {BadgeDefs[Math.Clamp(_styleBadgeIdx, 0, BadgeDefs.Length - 1)].Label}"
            : _styleLayout switch
            {
                FolderPeekLayout.Hero1 => "单图大封面",
                FolderPeekLayout.Fan2 => "双卡扇形",
                FolderPeekLayout.Stack3 => "三联堆叠",
                _ => "四宫格视窗"
            };
        StylePreviewMetaTitle.Text = $"{layoutName} · {colName}";
        StylePreviewMetaSub.Text = _isRealCandidates || _styleIsCategoryMode
            ? $"已选 {rawThumbs.Count} 张素材 · PNG-ICO 6 尺寸 · 约 {Math.Max(28, png.Length / 1024 + 14)} KB"
            : $"示例预览（已选 {rawThumbs.Count} / {_candidateThumbs.Count} 张）· 绑定目录后抓取真实内容";
    }

    private async void HarvestThumbs_Click(object sender, RoutedEventArgs e) => await HarvestThumbsForTargetAsync();

    private async Task HarvestThumbsForTargetAsync()
    {
        if (string.IsNullOrEmpty(_styleTargetFolderPath) || !Directory.Exists(_styleTargetFolderPath))
        {
            SetStatus("warning", "请先点击上方「选择目标文件夹」绑定要抓取的目录。");
            return;
        }
        var target = _styleTargetFolderPath;
        var name = Path.GetFileName(target.TrimEnd('\\', '/'));
        StyleThumbCountText.Text = $"正在智能抓取「{name}」内的图片 / 视频 / 图标（最多 16 个候选）...";
        var harvested = await Task.Run(() => _scanner.HarvestInnerThumbnailsDetailed(target, _exclusions, _writer, maxCount: 16));
        _isRealCandidates = true;
        _candidateThumbs = harvested;
        _selectedThumbIndices = Enumerable.Range(0, Math.Min(4, _candidateThumbs.Count)).ToList();
        StyleThumbCountText.Text = _candidateThumbs.Count > 0
            ? $"已从「{name}」扫描到 {_candidateThumbs.Count} 张候选素材（默认勾选前 {_selectedThumbIndices.Count} 张，点击任意卡片自由切换或点 ✕ 排除）"
            : $"「{name}」内未发现有效图片或视频，可点击右侧「+ 选图」或「✂ 截图」补充";
        RenderCandidateThumbsGrid();
        BuildPeekLayoutCards();
        UpdateStylePreview();
    }

    private async void StyleAddThumbFile_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickImageOrIcoFileAsync();
        if (file is null) return;
        try
        {
            var ico = await Task.Run(() => IcoCodec.ConvertImageFileToPngIco(file.Path));
            var png = IcoCodec.ExtractBestPng(ico);
            if (!_isRealCandidates)
            {
                _isRealCandidates = true;
                _candidateThumbs.Clear();
                _selectedThumbIndices.Clear();
            }
            _candidateThumbs.Insert(0, new HarvestedThumb(file.Path, file.Name, png));
            _selectedThumbIndices = _selectedThumbIndices.Select(x => x + 1).Prepend(0).Take(4).ToList();
            StyleThumbCountText.Text = $"已添加自定义素材：{file.Name}（当前选中 {_selectedThumbIndices.Count} 张）";
            RenderCandidateThumbsGrid();
            BuildPeekLayoutCards();
            UpdateStylePreview();
        }
        catch { }
    }

    private async void StyleSnipThumb_Click(object sender, RoutedEventArgs e)
    {
        var ico = await RunSquareSnipWithWindowHideAsync();
        if (ico is null) return;
        var png = IcoCodec.ExtractBestPng(ico);
        if (!_isRealCandidates)
        {
            _isRealCandidates = true;
            _candidateThumbs.Clear();
            _selectedThumbIndices.Clear();
        }
        _candidateThumbs.Insert(0, new HarvestedThumb("", $"截图_{DateTime.Now:HHmmss}", png));
        _selectedThumbIndices = _selectedThumbIndices.Select(x => x + 1).Prepend(0).Take(4).ToList();
        StyleThumbCountText.Text = $"已添加 1:1 截图素材（当前选中 {_selectedThumbIndices.Count} 张）";
        RenderCandidateThumbsGrid();
        BuildPeekLayoutCards();
        UpdateStylePreview();
    }

    private async void PickCustomBadge_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickImageOrIcoFileAsync();
        if (file is null) return;
        try
        {
            var ico = await Task.Run(() => IcoCodec.ConvertImageFileToPngIco(file.Path));
            var png = IcoCodec.ExtractBestPng(ico);
            var safeName = Path.GetFileNameWithoutExtension(file.Name);
            if (string.IsNullOrWhiteSpace(safeName)) safeName = $"角标_{DateTime.Now:HHmmss}";
            var destPath = Path.Combine(GetCustomBadgesDir(), $"{safeName}.png");
            if (File.Exists(destPath)) destPath = Path.Combine(GetCustomBadgesDir(), $"{safeName}_{DateTime.Now:HHmmss}.png");
            File.WriteAllBytes(destPath, png);
            _customBadgePath = destPath;
            CustomBadgeLabel.Text = $"已新增并选中自定义角标：{Path.GetFileNameWithoutExtension(destPath)}";
            BuildBadgeButtons();
            UpdateStylePreview();
        }
        catch (Exception ex)
        {
            SetStatus("error", $"新增自定义角标失败：{ex.Message}");
        }
    }

    private async void SnipCustomBadge_Click(object sender, RoutedEventArgs e)
    {
        var ico = await RunSquareSnipWithWindowHideAsync();
        if (ico is null) return;
        var png = IcoCodec.ExtractBestPng(ico);
        var path = Path.Combine(GetCustomBadgesDir(), $"截图角标_{DateTime.Now:MMdd_HHmmss}.png");
        File.WriteAllBytes(path, png);
        _customBadgePath = path;
        CustomBadgeLabel.Text = $"已新增并选中截图角标：{Path.GetFileNameWithoutExtension(path)}";
        BuildBadgeButtons();
        UpdateStylePreview();
    }

    private async void PickCustomFrame_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickImageOrIcoFileAsync();
        if (file is null) return;
        _customFramePath = file.Path;
        CustomFrameLabel.Text = file.Name;
        UpdateStylePreview();
    }

    private void ClearCustomFrame_Click(object sender, RoutedEventArgs e)
    {
        _customFramePath = null;
        CustomFrameLabel.Text = "未选用自定义外框";
        UpdateStylePreview();
    }

    private async void ApplyStyleToFolder_Click(object sender, RoutedEventArgs e)
    {
        // 显式目标保护：如果未锁定目标目录，主动弹出目录选择器让用户明确选定，绝不误改工作台随便点过的文件夹
        if (string.IsNullOrEmpty(_styleTargetFolderPath) || !Directory.Exists(_styleTargetFolderPath))
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            _styleTargetFolderPath = folder.Path;
            UpdateStyleTargetHeader();
            if (!_styleIsCategoryMode && !_isRealCandidates)
            {
                await HarvestThumbsForTargetAsync();
            }
        }

        var targetPath = _styleTargetFolderPath!;
        var cfg = BuildCurrentStyleConfig();
        var rawThumbs = _styleIsCategoryMode ? [] : GetActiveSelectedThumbBytes();
        var ico = await Task.Run(() => FolderStyleComposer.ComposeIco(cfg, rawThumbs));
        var res = await _writer.ApplyIconBytesAsync(targetPath, ico);
        if (res.Ok) RecordFolderOrigin(targetPath, FolderOriginKind.Style);

        if (!_styleIsCategoryMode && StyleAutoWatchToggle.IsOn)
        {
            _peekWatches.RemoveAll(w => string.Equals(w.FolderPath, targetPath, StringComparison.OrdinalIgnoreCase));
            _peekWatches.Add(new PeekWatchRecord { FolderPath = targetPath, Style = cfg, AutoWatch = true });
            _store.SavePeekWatches(_peekWatches);
        }

        await RefreshSingleFolderAsync(targetPath);
        SetStatus(res.Ok ? "success" : "error", $"文件夹样式已应用到「{Path.GetFileName(targetPath.TrimEnd('\\', '/'))}」（{res.OptimizedBytes / 1024} KB）");
    }

    private async void SaveCustomStylePreset_Click(object sender, RoutedEventArgs e)
    {
        var nameBox = new TextBox { PlaceholderText = "例如：我的暗黑霓虹游戏夹", Text = $"我的样式 {_customPresets.Count + 1}" };
        var dlg = new ContentDialog
        {
            Title = "存为我的常用样式预设",
            Content = nameBox,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.Content.XamlRoot
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        var name = nameBox.Text.Trim();
        if (string.IsNullOrEmpty(name)) return;

        _customPresets.Add(new CustomStylePreset { Name = name, Style = BuildCurrentStyleConfig() });
        _store.SaveCustomPresets(_customPresets);
        RenderQuickPresetsInInspector();
        SetStatus("success", $"已保存自定义样式预设「{name}」，可在工作台右侧面板一键套用。");
    }

    private async void RefreshAllPeekFolders_Click(object sender, RoutedEventArgs e)
    {
        int count = 0;
        foreach (var w in _peekWatches.ToList())
        {
            if (!Directory.Exists(w.FolderPath)) continue;
            var thumbs = await Task.Run(() => _scanner.HarvestInnerThumbnails(w.FolderPath, _exclusions, _writer, 4));
            var ico = await Task.Run(() => FolderStyleComposer.ComposeIco(w.Style, thumbs));
            var res = await _writer.ApplyIconBytesAsync(w.FolderPath, ico);
            if (res.Ok) count++;
        }
        if (!string.IsNullOrWhiteSpace(RootFolderBox.Text)) await LoadRootFolderAsync(RootFolderBox.Text.Trim());
        SetStatus("success", $"已刷新 {count} 个透视缩略图文件夹。");
    }

    // ==================== 页面 3：图标收藏库 ====================
    private void RenderIconLibrary()
    {
        if (LibraryListPanel is null) return;
        LibraryListPanel.Children.Clear();

        var refs = _allFolders.Select(f => f.Inspection.ResolvedIconPath ?? "");
        var items = _library.ListIcons(refs);
        if (items.Count == 0)
        {
            LibraryListPanel.Children.Add(new TextBlock { Text = "收藏库暂无图标。可点击上方「导入图片 / ICO」或「方形截图入库」。", Opacity = 0.65, FontSize = 12 });
            return;
        }

        foreach (var item in items)
        {
            var row = new Border
            {
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var img = new Image { Width = 42, Height = 42 };
            _ = Task.Run(() => IcoCodec.ExtractBestPng(File.ReadAllBytes(item.FullPath)))
                .ContinueWith(t => { if (t.IsCompletedSuccessfully) DispatcherQueue.TryEnqueue(() => _ = SetImageFromPngBytesAsync(img, t.Result)); });

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            mid.Children.Add(new TextBlock { Text = item.DisplayName, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            mid.Children.Add(new TextBlock { Text = $"{item.SizeBytes / 1024} KB  ·  {(item.UsageCount > 0 ? $"使用中 ({item.UsageCount} 处)" : "未使用")}", FontSize = 11, Opacity = 0.68 });

            var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var applyBtn = new Button { Content = "应用到所选", Padding = new Thickness(10, 5, 10, 5) };
            var cap = item;
            applyBtn.Click += async (_, _) =>
            {
                if (_selectedFolder is null) { SetStatus("warning", "请先在工作台选中文件夹。"); return; }
                var res = await _writer.ApplySharedIconAsync(_selectedFolder.FolderPath, cap.FullPath);
                if (res.Ok) RecordFolderOrigin(_selectedFolder.FolderPath, FolderOriginKind.Manual);
                await RefreshSingleFolderAsync(_selectedFolder.FolderPath);
                RenderIconLibrary();
                SetStatus(res.Ok ? "success" : "error", res.Message);
            };
            var delBtn = new Button { Content = "删除", Padding = new Thickness(10, 5, 10, 5) };
            delBtn.Click += (_, _) =>
            {
                bool ok = _library.TryDelete(cap.FileName, cap.UsageCount, out var msg);
                SetStatus(ok ? "success" : "warning", msg);
                RenderIconLibrary();
            };
            acts.Children.Add(applyBtn);
            acts.Children.Add(delBtn);

            Grid.SetColumn(mid, 1);
            Grid.SetColumn(acts, 2);
            grid.Children.Add(img);
            grid.Children.Add(mid);
            grid.Children.Add(acts);
            row.Child = grid;
            LibraryListPanel.Children.Add(row);
        }
    }

    private async void LibraryImportFile_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickImageOrIcoFileAsync();
        if (file is null) return;
        await Task.Run(() => _library.ImportImageFile(file.Path));
        RenderIconLibrary();
        SetStatus("success", $"已导入收藏库：{file.Name}");
    }

    private async void LibrarySnip_Click(object sender, RoutedEventArgs e)
    {
        var ico = await RunSquareSnipWithWindowHideAsync();
        if (ico is null) return;
        var item = await Task.Run(() => _library.ImportIcoBytes(ico, $"截图图标_{DateTime.Now:HHmmss}"));
        RenderIconLibrary();
        SetStatus("success", $"已截图入库：{item.DisplayName}（{item.SizeBytes / 1024} KB）");
    }

    private void LibraryOpenDir_Click(object sender, RoutedEventArgs e) => OpenInExplorer(_library.LibraryDirectory);

    // ==================== 页面 4：智能排除库（可视化卡片网格 + 独立 PNG 文件存储） ====================
    private void RenderExclusionLibrary()
    {
        if (ExclusionGridRepeater is null) return;
        var entries = _exclusions.GetEntries();
        var cards = new List<Border>(entries.Count);

        foreach (var entry in entries)
        {
            var cap = entry;
            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12)
            };

            var sp = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
            var imgBox = new Border
            {
                Height = 68,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(255, 24, 27, 34)),
                Child = new Image { Width = 52, Height = 52, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            _ = SetImageFromPngBytesAsync((Image)imgBox.Child, cap.PreviewPng);
            sp.Children.Add(imgBox);

            sp.Children.Add(new TextBlock
            {
                Text = cap.Name,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var foot = new Grid();
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sw = new ToggleSwitch { IsOn = cap.IsEnabled, OnContent = "启用", OffContent = "停用", MinWidth = 0 };
            sw.Toggled += (_, _) => _exclusions.SetEnabled(cap.Id, sw.IsOn);
            foot.Children.Add(sw);

            if (!cap.IsBuiltIn)
            {
                var del = new Button { Content = "删除", Padding = new Thickness(8, 3, 8, 3), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
                del.Click += (_, _) => { _exclusions.RemoveCustom(cap.Id); RenderExclusionLibrary(); };
                Grid.SetColumn(del, 1);
                foot.Children.Add(del);
            }
            else
            {
                var builtInTag = new TextBlock { Text = "内置", FontSize = 10, Opacity = 0.55, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(builtInTag, 1);
                foot.Children.Add(builtInTag);
            }

            sp.Children.Add(foot);
            card.Child = sp;
            cards.Add(card);
        }

        ExclusionGridRepeater.ItemsSource = cards;
    }

    private void StrictnessSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_isInitializing) return;
        _exclusions.Strictness = e.NewValue / 100.0;
        UpdateStrictnessLabel();
    }

    private void UpdateStrictnessLabel()
    {
        if (StrictnessLabel is null) return;
        int pct = (int)Math.Round(StrictnessSlider.Value);
        string tag = pct <= 78 ? "宽松" : pct >= 90 ? "严格" : "均衡";
        StrictnessLabel.Text = $"{tag} ({pct}%)";
    }

    private async void ExclusionAdd_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickImageOrIcoFileAsync();
        if (file is null) return;
        var ico = await Task.Run(() => IcoCodec.ConvertImageFileToPngIco(file.Path));
        var entry = _exclusions.AddFromIco(null, ico);
        RenderExclusionLibrary();
        SetStatus("success", $"已添加独立 PNG 排除参考图：{entry.Name}");
    }

    private void ExclusionOpenDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(_dataDir, "exclusions");
        Directory.CreateDirectory(dir);
        OpenInExplorer(dir);
    }

    // ==================== 页面 5：外观与设置 & 自更新 ====================
    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.Theme = ThemeBox.SelectedIndex switch { 1 => "Light", 2 => "Dark", _ => "System" };
        _store.SaveSettings(_settings);
        ApplyAppearanceFromSettings();
    }

    private void BackdropBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.Backdrop = BackdropBox.SelectedIndex == 1 ? "Acrylic" : "Mica";
        _store.SaveSettings(_settings);
        ApplyAppearanceFromSettings();
    }

    private void GlobalHotkeyToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.EnableGlobalSnipHotkey = GlobalHotkeyToggle.IsOn;
        _store.SaveSettings(_settings);
        SyncGlobalHotkeyRegistration();
        SetStatus("info", _settings.EnableGlobalSnipHotkey
            ? (_hotkeyRegistered ? "已启用全局 1:1 截图快捷键（Ctrl + Shift + Alt + S）。" : "快捷键可能被其他软件占用，请稍后重试。")
            : "已关闭全局截图快捷键。");
    }

    private void BackgroundWatchToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.EnableBackgroundWatch = BackgroundWatchToggle.IsOn;
        _store.SaveSettings(_settings);
    }

    private void UpdateChannelBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.UpdateChannel = UpdateChannelBox.SelectedIndex == 1 ? "Beta" : "Stable";
        _store.SaveSettings(_settings);
        _pendingUpdate = null;
        UpdateInfoBar.IsOpen = false;
        UpdateStatusText.Text = $"已切换至「{_settings.UpdateChannel}」更新通道，正在自动检查...";
        _ = CheckUpdateAsync(silentIfLatest: false);
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e) => OpenInExplorer(_dataDir);
    private void OpenCacheDir_Click(object sender, RoutedEventArgs e) => OpenInExplorer(_cacheDir);

    private async void ChangeDataDir_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        await PromptAndMigrateDirAsync(isCache: false, newPath: folder.Path, isReset: false);
    }

    private async void ResetDataDir_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_storage.CustomDataDir)) return;
        await PromptAndMigrateDirAsync(isCache: false, newPath: null, isReset: true);
    }

    private async void ChangeCacheDir_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        await PromptAndMigrateDirAsync(isCache: true, newPath: folder.Path, isReset: false);
    }

    private async void ResetCacheDir_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_storage.CustomCacheDir)) return;
        await PromptAndMigrateDirAsync(isCache: true, newPath: null, isReset: true);
    }

    private async Task PromptAndMigrateDirAsync(bool isCache, string? newPath, bool isReset)
    {
        string kindName = isCache ? "缓存目录" : "配置目录";
        string targetPath = isCache ? _storage.ResolveCacheDir(newPath) : _storage.ResolveDataDir(newPath);

        var preserveTargetCheck = new CheckBox
        {
            Content = "迁入保留：目标目录已有配置/缓存时直接保留（仅补齐缺失文件）",
            IsChecked = true
        };
        var keepSourceCheck = new CheckBox
        {
            Content = "保留原目录中的旧文件（仅复制，不删除原目录文件）",
            IsChecked = true
        };

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = isReset
                ? $"将恢复默认{kindName}：\n{targetPath}"
                : $"将把 Folico 的{kindName}切换并迁移至：\n{targetPath}",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13
        });
        panel.Children.Add(preserveTargetCheck);
        panel.Children.Add(keepSourceCheck);

        var dialog = new ContentDialog
        {
            Title = isReset ? $"恢复默认{kindName}并迁移" : $"更改{kindName}并迁移",
            Content = panel,
            PrimaryButtonText = "确认迁移（免重启生效）",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.Content.XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        bool preserveTarget = preserveTargetCheck.IsChecked == true;
        bool keepSource = keepSourceCheck.IsChecked == true;

        int migrated = await Task.Run(() => isCache
            ? _storage.SwitchCacheDirAndMigrate(newPath, preserveTarget, keepSource)
            : _storage.SwitchDataDirAndMigrate(newPath, preserveTarget, keepSource));

        _dataDir = _storage.DataDir;
        _iconsDir = _storage.IconsDir;
        _cacheDir = _storage.CacheDir;
        if (!isCache)
        {
            _store = new LocalStoreService(_dataDir);
            _exclusions = new ExclusionLibrary(_dataDir);
            _library = new ConvertedIconLibrary(_iconsDir);
            _writer = new FolderIconWriter(_library.LibraryDirectory);
            _settings = _store.LoadSettings();
            _peekWatches = _store.LoadPeekWatches();
            _customPresets = _store.LoadCustomPresets();
            _folderOrigins = _store.LoadFolderOrigins();
            RenderIconLibrary();
            RenderExclusionLibrary();
            RenderQuickPresetsInInspector();
        }
        RefreshStoragePathUi();

        var keepHint = keepSource ? "（已保留原目录旧文件）" : "（已清理原目录旧文件）";
        UpdateStatusText.Text = $"{kindName}已切换至 {targetPath}，自动迁移 {migrated} 个文件{keepHint}，已免重启立即生效！";
        SetStatus("success", UpdateStatusText.Text);
    }

    private async void RebuildCache_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = await SystemIconCacheService.RebuildExplorerIconCacheAsync();
        SetStatus(ok ? "success" : "warning", msg);
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await CheckUpdateAsync(silentIfLatest: false);

    private async Task CheckUpdateAsync(bool silentIfLatest)
    {
        try
        {
            if (!silentIfLatest) UpdateStatusText.Text = "正在检查 GitHub 最新版本...";
            var info = await SelfUpdateService.CheckUpdateAsync(CurrentVersion, _settings.UpdateChannel, _installRoot);
            if (info.HasUpdate)
            {
                _pendingUpdate = info;
                UpdateInfoBar.Title = $"发现 Folico v{info.LatestVersion}" + (info.IsPrerelease ? "（测试版）" : "");
                UpdateInfoBar.Message = "点击右侧即可自动下载并无感替换更新。";
                UpdateInfoBar.IsOpen = true;
                UpdateStatusText.Text = $"发现新版本 v{info.LatestVersion}，可立即自动更新。";
            }
            else if (!silentIfLatest)
            {
                _pendingUpdate = null;
                UpdateInfoBar.IsOpen = false;
                UpdateStatusText.Text = !string.IsNullOrWhiteSpace(info.StatusNote)
                    ? info.StatusNote
                    : $"当前已是最新版本 v{CurrentVersion}。";
            }
        }
        catch (Exception ex)
        {
            if (!silentIfLatest) UpdateStatusText.Text = $"检查更新失败：{ex.Message}";
        }
    }

    private async void ApplyUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is null || string.IsNullOrEmpty(_pendingUpdate.DownloadUrl)) return;
        SetBusy(true, $"正在下载 Folico v{_pendingUpdate.LatestVersion} ...");
        try
        {
            var tempRoot = Path.Combine(_cacheDir, $"update_{DateTime.Now:yyyyMMddHHmmss}");
            var zipPath = Path.Combine(tempRoot, _pendingUpdate.AssetName);
            await SelfUpdateService.DownloadAssetAsync(_pendingUpdate.DownloadUrl, zipPath);
            SelfUpdateService.LaunchSelfUpdateScript(_installRoot, _cacheDir, tempRoot, zipPath);
            Application.Current.Exit();
        }
        catch (Exception ex)
        {
            SetStatus("error", $"下载更新失败：{ex.Message}");
        }
        finally { SetBusy(false); }
    }

    private void OpenInstallDir_Click(object sender, RoutedEventArgs e) => OpenInExplorer(_installRoot);

    private void EnsureBackgroundWatcherIfEnabled()
    {
        if (!_settings.EnableBackgroundWatch || _peekWatches.Count == 0) return;
        try
        {
            var launcher = Path.Combine(_installRoot, "Folico.exe");
            if (File.Exists(launcher))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = launcher,
                    Arguments = "--watch",
                    WorkingDirectory = _installRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
        }
        catch { }
    }

    // ==================== 通用辅助 ====================
    private async Task<byte[]?> RunSquareSnipWithWindowHideAsync()
    {
        if (_snipInProgress) return null;
        _snipInProgress = true;
        this.AppWindow.Hide();
        await Task.Delay(180);
        try
        {
            return await SquareSnipService.CaptureSquareIcoAsync();
        }
        finally
        {
            this.AppWindow.Show();
            _snipInProgress = false;
        }
    }

    private async Task<StorageFile?> PickImageOrIcoFileAsync()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".webp");
        picker.FileTypeFilter.Add(".bmp");
        picker.FileTypeFilter.Add(".ico");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return await picker.PickSingleFileAsync();
    }

    private static async Task SetImageFromPngBytesAsync(Image target, byte[] pngBytes)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(pngBytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
            }
            stream.Seek(0);
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(stream);
            target.Source = bmp;
        }
        catch { }
    }

    private void SetStatus(string tone, string message)
    {
        StatusBarText.Text = message;
        (StatusBarIcon.Glyph, StatusBarIcon.Foreground) = tone switch
        {
            "success" => ("\uE930", new SolidColorBrush(Color.FromArgb(255, 52, 211, 153))),
            "error"   => ("\uEA39", new SolidColorBrush(Color.FromArgb(255, 248, 113, 113))),
            "warning" => ("\uE7BA", new SolidColorBrush(Color.FromArgb(255, 251, 191, 36))),
            _         => ("\uE946", new SolidColorBrush(Color.FromArgb(255, 96, 165, 250))),
        };
    }

    private void SetBusy(bool busy, string? message = null)
    {
        BusyRing.IsActive = busy;
        BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ScanAllBtn.IsEnabled = !busy;
        AutoApplyAllBtn.IsEnabled = !busy;
        if (!string.IsNullOrEmpty(message)) SetStatus("info", message);
    }

    private static void OpenInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); } catch { }
    }
}

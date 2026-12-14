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
    private List<FolderCardVm> _allFolders = [];
    private FolderCardVm? _selectedFolder;
    private FolderUndoSnapshot? _lastUndo;
    private AppUpdateInfo? _pendingUpdate;

    private string _filterMode = "all"; // all | unset | set
    private bool _styleIsCategoryMode;
    private FolderPeekLayout _styleLayout = FolderPeekLayout.Grid4;
    private FolderShellStyle _styleShell = FolderShellStyle.FluentGlass;
    private int _styleColorIdx = 0;
    private int _styleBadgeIdx = 1;
    private bool _previewLightBg;
    private string? _customFramePath;
    private string? _customBadgePath;
    private List<HarvestedThumb> _styleThumbs = [];
    private bool _isInitializing = true;

    private SubclassProc? _subclassProc;
    private const uint WM_GETMINMAXINFO = 0x0024;
    private const nuint MinSizeSubclassId = 2001;
    private delegate nint SubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

    [DllImport("comctl32.dll", SetLastError = true)] private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hWnd);

    private static readonly (string Name, string Primary, string Secondary, Color SwatchA, Color SwatchB)[] ColorPairs =
    [
        ("宝石蓝", "#38BDF8", "#1D4ED8", Color.FromArgb(255, 56, 189, 248), Color.FromArgb(255, 29, 78, 216)),
        ("幻影紫", "#A78BFA", "#5B21B6", Color.FromArgb(255, 167, 139, 250), Color.FromArgb(255, 91, 33, 182)),
        ("翡翠绿", "#34D399", "#047857", Color.FromArgb(255, 52, 211, 153), Color.FromArgb(255, 4, 120, 87)),
        ("琥珀金", "#FBBF24", "#C2410C", Color.FromArgb(255, 251, 191, 36), Color.FromArgb(255, 194, 65, 12)),
        ("绯樱红", "#FB7185", "#BE123C", Color.FromArgb(255, 251, 113, 133), Color.FromArgb(255, 190, 18, 60)),
        ("极光青", "#22D3EE", "#0E7490", Color.FromArgb(255, 34, 211, 238), Color.FromArgb(255, 14, 116, 144)),
        ("曜石灰", "#94A3B8", "#334155", Color.FromArgb(255, 148, 163, 184), Color.FromArgb(255, 51, 65, 85)),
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
        ("docs",  "文档",   "\uE8A5"),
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
        SelfUpdateService.CleanupResidualUpdateTemp(_cacheDir);
        SelfUpdateService.SyncUninstallRegistryVersion(CurrentVersion);

        ConfigureWindowChrome();
        ApplyAppearanceFromSettings();
        InitializeControlsFromSettings();
        BuildStyleStudioVisuals();
        _isInitializing = false;

        RootGrid.ActualThemeChanged += (_, _) => SyncTitleBarColors();
        SyncTitleBarColors();

        this.Closed += (_, _) =>
        {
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
        InstallMinWindowSizeHook();

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Folico.ico");
        if (File.Exists(icoPath)) this.AppWindow.SetIcon(icoPath);

        var pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Folico.png");
        if (File.Exists(pngPath))
        {
            var bmp = new BitmapImage(new Uri(pngPath));
            TitleBarIcon.Source = bmp;
            AboutIcon.Source = bmp;
        }
    }

    private void InstallMinWindowSizeHook()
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
                return DefSubclassProc(hWnd, uMsg, wParam, lParam);
            };
            SetWindowSubclass(hwnd, _subclassProc, MinSizeSubclassId, 0);
        }
        catch { }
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
            UpdateStyleTargetHeader();
            if (_selectedFolder is not null && _styleThumbs.Count == 0)
            {
                _ = HarvestThumbsForSelectedAsync();
            }
            else
            {
                UpdateStylePreview();
            }
        }
    }

    // ==================== 页面 1：文件夹工作台 ====================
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
        _store.SaveSettings(_settings);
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
                    // 自动静默清理残缺空 desktop.ini
                    FolderIconWriter.TryCleanEmptyBrokenIni(dir);
                    var di = new DirectoryInfo(dir);
                    var insp = _writer.Inspect(dir);
                    items.Add(new FolderCardVm(dir, name, di.CreationTime, di.LastWriteTime, insp));
                }
                return items;
            });

            _allFolders = list;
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

            bool hasIcon = vm.Inspection.HasIcon;
            var statusPill = new Border
            {
                Background = new SolidColorBrush(hasIcon ? Color.FromArgb(34, 16, 185, 129) : Color.FromArgb(26, 148, 163, 184)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 1, 8, 1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = new TextBlock
                {
                    Text = hasIcon ? (vm.Inspection.IsManaged ? "已设置" : "外部自定义") : "未设置",
                    FontSize = 10,
                    Foreground = new SolidColorBrush(hasIcon ? Color.FromArgb(255, 52, 211, 153) : Color.FromArgb(255, 148, 163, 184))
                }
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
        if (_selectedFolder is null || !string.Equals(_selectedFolder.FolderPath, vm.FolderPath, StringComparison.OrdinalIgnoreCase))
        {
            _styleThumbs.Clear();
        }
        _selectedFolder = vm;
        InspectorNameText.Text = vm.Name;
        InspectorStatusText.Text = vm.Inspection.HasIcon
            ? $"已设置图标 · {(vm.Inspection.IsManaged ? "Folico 托管（已无损 PNG 优化）" : vm.Inspection.RawReference)}"
            : "尚未设置自定义图标";

        InspAutoBtn.IsEnabled = true;
        InspSnipBtn.IsEnabled = true;
        InspPickFileBtn.IsEnabled = true;
        InspStyleBtn.IsEnabled = true;
        InspCollectBtn.IsEnabled = vm.Inspection.HasIcon;
        InspRestoreBtn.IsEnabled = vm.Inspection.HasIcon;
        InspExcludeBtn.IsEnabled = vm.Inspection.HasIcon;
        InspOpenDirBtn.IsEnabled = true;

        _ = LoadFolderPreviewIntoAsync(vm, InspectorPreviewImg);
        RenderFolderGrid();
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
        if (File.Exists(defaultPng))
        {
            target.Source = new BitmapImage(new Uri(defaultPng));
        }
    }

    private async void AutoApplyAll_Click(object sender, RoutedEventArgs e)
    {
        if (_allFolders.Count == 0) return;
        SetBusy(true, "正在智能扫描并自动设置未设图标的文件夹...");
        int applied = 0, skipped = 0;

        try
        {
            await Task.Run(async () =>
            {
                foreach (var vm in _allFolders)
                {
                    if (vm.Inspection.HasIcon) { skipped++; continue; }
                    var best = _scanner.FindBestNonExcluded(vm.FolderPath, _exclusions);
                    if (best is null) continue;
                    var res = await _writer.ApplyIconBytesAsync(vm.FolderPath, best.OptimizedIcoBytes);
                    if (res.Ok && res.Changed) applied++;
                }
            });

            await LoadRootFolderAsync(RootFolderBox.Text.Trim());
            SetStatus("success", $"批量自动设置完成：新应用 {applied} 个（已跳过 {skipped} 个已有图标目录，全部自动无损 PNG 压缩）。");
        }
        finally
        {
            SetBusy(false);
        }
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
                SetStatus("warning", $"未在 {_selectedFolder.Name} 找到非排除的有效图标，可点击「截图取图」或「选图/ICO」。");
                return;
            }
            var res = await _writer.ApplyIconBytesAsync(target, best.OptimizedIcoBytes);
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
        await RefreshSingleFolderAsync(_selectedFolder.FolderPath);
        SetStatus(res.Ok ? "success" : "error", $"已应用所选图片：{res.Message}（{res.OptimizedBytes / 1024} KB）");
    }

    private void InspOpenStyles_Click(object sender, RoutedEventArgs e)
    {
        MainNav.SelectedItem = NavStylesItem;
        if (_selectedFolder is not null) _ = HarvestThumbsForSelectedAsync();
    }

    private async void InspCollect_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder?.Inspection.ResolvedIconPath is not string p || !File.Exists(p)) return;
        var item = await Task.Run(() => _library.ImportIcoBytes(File.ReadAllBytes(p), _selectedFolder.Name));
        SetStatus("success", $"已收藏到图标库：{item.DisplayName}（{item.SizeBytes / 1024} KB）");
    }

    private async void InspRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null) return;
        var res = await _writer.RestoreDefaultAsync(_selectedFolder.FolderPath);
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
        await Task.Run(() => _exclusions.AddFromIco($"排除 · {_selectedFolder.Name}", File.ReadAllBytes(p)));
        RenderExclusionLibrary();
        SetStatus("success", "已将该图标加入智能视觉排除库，后续自动扫描将跳过相似图标。");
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

    // ==================== 页面 2：文件夹样式工坊（全可视化交互） ====================
    private void BuildStyleStudioVisuals()
    {
        BuildPeekLayoutCards();
        BuildCategoryPresetCards();
        BuildShellStylePills();
        BuildColorSwatches();
        BuildBadgeButtons();
        RenderThumbSlots();
        UpdateStyleTargetHeader();
    }

    private void UpdateStyleTargetHeader()
    {
        if (StyleTargetSubtitle is null || ApplyStyleBtnText is null) return;
        if (_selectedFolder is not null)
        {
            StyleTargetSubtitle.Text = $"当前目标文件夹：{_selectedFolder.Name}（{_selectedFolder.FolderPath}）";
            ApplyStyleBtnText.Text = $"合成并应用到「{_selectedFolder.Name}」";
        }
        else
        {
            StyleTargetSubtitle.Text = "当前为效果预览模式；在「文件夹工作台」选中任意文件夹后即可自动抓取内容并一键应用";
            ApplyStyleBtnText.Text = "合成并应用到当前选中文件夹";
        }
    }

    private void BuildPeekLayoutCards()
    {
        PeekLayoutsGrid.Children.Clear();
        (FolderPeekLayout Layout, string Title, string Sub)[] defs =
        [
            (FolderPeekLayout.Grid4,  "四宫格视窗", "2×2 大视野合集"),
            (FolderPeekLayout.Hero1,  "单图大封面", "高清大图探出"),
            (FolderPeekLayout.Fan2,   "双卡扇形",   "双封面微倾展开"),
            (FolderPeekLayout.Stack3, "三联堆叠",   "多图错落层叠"),
        ];

        var col = ColorPairs[_styleColorIdx];
        for (int i = 0; i < defs.Length; i++)
        {
            var (layout, title, sub) = defs[i];
            bool active = _styleLayout == layout;
            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                BorderBrush = active
                    ? new SolidColorBrush(Color.FromArgb(255, 56, 189, 248))
                    : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(active ? 2 : 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 10, 10, 10)
            };

            var sp = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            var img = new Image { Width = 62, Height = 62, HorizontalAlignment = HorizontalAlignment.Center };
            var previewPng = FolderStyleComposer.ComposePreviewPng(
                new FolderStyleConfig(_styleShell, layout, col.Primary, col.Secondary, "none"),
                _styleThumbs.Select(t => t.PngBytes).ToList(),
                useDemoIfEmpty: true);
            _ = SetImageFromPngBytesAsync(img, previewPng);

            sp.Children.Add(img);
            sp.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = sub, FontSize = 10, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            card.Child = sp;

            var capLayout = layout;
            card.PointerPressed += (_, _) => SetPeekLayout(capLayout);
            Grid.SetColumn(card, i);
            PeekLayoutsGrid.Children.Add(card);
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
                Padding = new Thickness(10, 10, 10, 10)
            };

            var sp = new StackPanel { Spacing = 5, HorizontalAlignment = HorizontalAlignment.Center };
            var img = new Image { Width = 54, Height = 54, HorizontalAlignment = HorizontalAlignment.Center };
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
                int cIdx = Array.FindIndex(ColorPairs, p => p.Primary.Equals(cap.Style.PrimaryColorHex, StringComparison.OrdinalIgnoreCase));
                if (cIdx >= 0) _styleColorIdx = cIdx;
                int bIdx = Array.FindIndex(BadgeDefs, b => b.Key.Equals(cap.Style.BadgeKey, StringComparison.OrdinalIgnoreCase));
                if (bIdx >= 0) _styleBadgeIdx = bIdx;
                BuildShellStylePills();
                BuildColorSwatches();
                BuildBadgeButtons();
                UpdateStylePreview();
            };

            Grid.SetColumn(card, i % 4);
            Grid.SetRow(card, i / 4);
            CategoryPresetsGrid.Children.Add(card);
        }
    }

    private void BuildShellStylePills()
    {
        ShellStylePillsPanel.Children.Clear();
        (FolderShellStyle Style, string Name)[] shells =
        [
            (FolderShellStyle.FluentGlass, "Fluent 磨砂玻璃"),
            (FolderShellStyle.ClassicSoft, "经典立体"),
            (FolderShellStyle.FlatBorder,  "极简扁平"),
            (FolderShellStyle.DarkNeon,    "暗黑霓虹"),
        ];
        var acc = (Style)Application.Current.Resources["AccentButtonStyle"];
        var def = (Style)Application.Current.Resources["DefaultButtonStyle"];
        foreach (var (s, name) in shells)
        {
            var btn = new Button
            {
                Content = name,
                Padding = new Thickness(11, 5, 11, 5),
                FontSize = 12,
                Style = _styleShell == s ? acc : def
            };
            var cap = s;
            btn.Click += (_, _) =>
            {
                _styleShell = cap;
                BuildShellStylePills();
                BuildPeekLayoutCards();
                UpdateStylePreview();
            };
            ShellStylePillsPanel.Children.Add(btn);
        }
    }

    private void BuildColorSwatches()
    {
        ColorSwatchesPanel.Children.Clear();
        for (int i = 0; i < ColorPairs.Length; i++)
        {
            var c = ColorPairs[i];
            bool active = _styleColorIdx == i;
            var ring = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(15),
                Padding = new Thickness(2),
                BorderThickness = new Thickness(active ? 2 : 0),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248))
            };
            var dot = new Border
            {
                CornerRadius = new CornerRadius(13),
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
                BuildColorSwatches();
                BuildPeekLayoutCards();
                UpdateStylePreview();
            };
            ColorSwatchesPanel.Children.Add(ring);
        }
    }

    private void BuildBadgeButtons()
    {
        BadgeButtonsGrid.Children.Clear();
        var acc = (Style)Application.Current.Resources["AccentButtonStyle"];
        var def = (Style)Application.Current.Resources["DefaultButtonStyle"];
        for (int i = 0; i < BadgeDefs.Length; i++)
        {
            var b = BadgeDefs[i];
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 5, 8, 5),
                Style = _styleBadgeIdx == i ? acc : def,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new FontIcon { FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"], Glyph = b.Glyph, FontSize = 12 },
                        new TextBlock { Text = b.Label, FontSize = 11 }
                    }
                }
            };
            int idxCap = i;
            btn.Click += (_, _) =>
            {
                _styleBadgeIdx = idxCap;
                BuildBadgeButtons();
                UpdateStylePreview();
            };
            Grid.SetColumn(btn, i % 5);
            Grid.SetRow(btn, i / 5);
            BadgeButtonsGrid.Children.Add(btn);
        }
    }

    private void RenderThumbSlots()
    {
        ThumbSlotsGrid.Children.Clear();
        var demos = FolderStyleComposer.GetDemoThumbnails();

        for (int i = 0; i < 4; i++)
        {
            bool hasReal = i < _styleThumbs.Count;
            var slot = new Border
            {
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 7, 8, 7)
            };

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var img = new Image { Width = 38, Height = 38 };
            var pngBytes = hasReal ? _styleThumbs[i].PngBytes : demos[i];
            _ = SetImageFromPngBytesAsync(img, pngBytes);
            var imgBox = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(6), Child = img, Opacity = hasReal ? 1.0 : 0.48 };

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
            textStack.Children.Add(new TextBlock
            {
                Text = hasReal ? _styleThumbs[i].Label : $"槽位 {i + 1}（示例）",
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            textStack.Children.Add(new TextBlock { Text = "点击换图", FontSize = 10, Opacity = 0.62 });

            Grid.SetColumn(textStack, 1);
            row.Children.Add(imgBox);
            row.Children.Add(textStack);
            slot.Child = row;

            int slotIdx = i;
            slot.PointerPressed += async (_, _) => await ReplaceSingleThumbSlotAsync(slotIdx);
            Grid.SetColumn(slot, i);
            ThumbSlotsGrid.Children.Add(slot);
        }
    }

    private async Task ReplaceSingleThumbSlotAsync(int slotIdx)
    {
        var file = await PickImageOrIcoFileAsync();
        if (file is null) return;
        try
        {
            var ico = await Task.Run(() => IcoCodec.ConvertImageFileToPngIco(file.Path));
            var png = IcoCodec.ExtractBestPng(ico);
            var item = new HarvestedThumb(file.Path, file.Name, png);
            if (slotIdx < _styleThumbs.Count) _styleThumbs[slotIdx] = item;
            else _styleThumbs.Add(item);
            StyleThumbCountText.Text = $"已就绪 {_styleThumbs.Count} 张真实素材（已手动自定义）";
            RenderThumbSlots();
            BuildPeekLayoutCards();
            UpdateStylePreview();
        }
        catch { }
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
        var color = ColorPairs[Math.Clamp(_styleColorIdx, 0, ColorPairs.Length - 1)];
        var badge = BadgeDefs[Math.Clamp(_styleBadgeIdx, 0, BadgeDefs.Length - 1)].Key;
        var layout = _styleIsCategoryMode ? FolderPeekLayout.CategoryOnly : _styleLayout;
        return new FolderStyleConfig(_styleShell, layout, color.Primary, color.Secondary, badge, _customFramePath, _customBadgePath);
    }

    private void UpdateStylePreview()
    {
        if (StyleLivePreviewImg is null) return;
        var cfg = BuildCurrentStyleConfig();
        var rawThumbs = _styleThumbs.Select(t => t.PngBytes).ToList();
        var png = FolderStyleComposer.ComposePreviewPng(cfg, rawThumbs, useDemoIfEmpty: true);
        _ = SetImageFromPngBytesAsync(StyleLivePreviewImg, png);

        var colName = ColorPairs[Math.Clamp(_styleColorIdx, 0, ColorPairs.Length - 1)].Name;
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
        StylePreviewMetaSub.Text = _styleThumbs.Count > 0 || _styleIsCategoryMode
            ? $"PNG 无损压缩 ICO · 完整 6 尺寸 · 约 {Math.Max(28, png.Length / 1024 + 14)} KB"
            : "当前为示例预览 · 选中文件夹将自动抓取真实图片/视频";
    }

    private async void HarvestThumbs_Click(object sender, RoutedEventArgs e) => await HarvestThumbsForSelectedAsync();

    private async Task HarvestThumbsForSelectedAsync()
    {
        if (_selectedFolder is null)
        {
            SetStatus("warning", "请先在「文件夹工作台」选中一个目标文件夹。");
            return;
        }
        var target = _selectedFolder.FolderPath;
        StyleThumbCountText.Text = $"正在智能抓取「{_selectedFolder.Name}」内的图片 / 视频 / 图标...";
        _styleThumbs = await Task.Run(() => _scanner.HarvestInnerThumbnailsDetailed(target, _exclusions, _writer, maxCount: 4));
        StyleThumbCountText.Text = _styleThumbs.Count > 0
            ? $"已从「{_selectedFolder.Name}」智能抓取 {_styleThumbs.Count} 张高清素材（已自动过滤碎图与去重）"
            : $"「{_selectedFolder.Name}」内未发现有效高清图片或视频，可点击下方槽位手动选图或截图补充";
        RenderThumbSlots();
        BuildPeekLayoutCards();
        UpdateStylePreview();
    }

    private async void StyleSnipThumb_Click(object sender, RoutedEventArgs e)
    {
        var ico = await RunSquareSnipWithWindowHideAsync();
        if (ico is null) return;
        var png = IcoCodec.ExtractBestPng(ico);
        _styleThumbs.Insert(0, new HarvestedThumb("", $"截图_{DateTime.Now:HHmmss}", png));
        if (_styleThumbs.Count > 4) _styleThumbs = _styleThumbs.Take(4).ToList();
        StyleThumbCountText.Text = $"已就绪 {_styleThumbs.Count} 张素材（含 1:1 截图）";
        RenderThumbSlots();
        BuildPeekLayoutCards();
        UpdateStylePreview();
    }

    private async void PickCustomBadge_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickImageOrIcoFileAsync();
        if (file is null) return;
        _customBadgePath = file.Path;
        CustomBadgeLabel.Text = file.Name;
        UpdateStylePreview();
    }

    private async void SnipCustomBadge_Click(object sender, RoutedEventArgs e)
    {
        var ico = await RunSquareSnipWithWindowHideAsync();
        if (ico is null) return;
        var png = IcoCodec.ExtractBestPng(ico);
        var badgeDir = Path.Combine(_dataDir, "badges");
        Directory.CreateDirectory(badgeDir);
        var path = Path.Combine(badgeDir, $"badge-{DateTime.Now:yyyyMMddHHmmss}.png");
        File.WriteAllBytes(path, png);
        _customBadgePath = path;
        CustomBadgeLabel.Text = Path.GetFileName(path);
        UpdateStylePreview();
    }

    private void ClearCustomBadge_Click(object sender, RoutedEventArgs e)
    {
        _customBadgePath = null;
        CustomBadgeLabel.Text = "未选用自定义角标";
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
        if (_selectedFolder is null)
        {
            SetStatus("warning", "请先在「文件夹工作台」选中要应用样式的文件夹。");
            return;
        }
        var cfg = BuildCurrentStyleConfig();
        if (!_styleIsCategoryMode && _styleThumbs.Count == 0)
        {
            await HarvestThumbsForSelectedAsync();
        }
        var rawThumbs = _styleThumbs.Select(t => t.PngBytes).ToList();
        var ico = await Task.Run(() => FolderStyleComposer.ComposeIco(cfg, rawThumbs));
        var res = await _writer.ApplyIconBytesAsync(_selectedFolder.FolderPath, ico);

        if (!_styleIsCategoryMode && StyleAutoWatchToggle.IsOn)
        {
            _peekWatches.RemoveAll(w => string.Equals(w.FolderPath, _selectedFolder.FolderPath, StringComparison.OrdinalIgnoreCase));
            _peekWatches.Add(new PeekWatchRecord { FolderPath = _selectedFolder.FolderPath, Style = cfg, AutoWatch = true });
            _store.SavePeekWatches(_peekWatches);
        }

        await RefreshSingleFolderAsync(_selectedFolder.FolderPath);
        SetStatus(res.Ok ? "success" : "error", $"文件夹样式已应用：{res.Message}（{res.OptimizedBytes / 1024} KB）");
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

    // ==================== 页面 4：智能排除库 ====================
    private void RenderExclusionLibrary()
    {
        if (ExclusionListPanel is null) return;
        ExclusionListPanel.Children.Clear();

        foreach (var entry in _exclusions.GetEntries())
        {
            var row = new Border
            {
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10)
            };

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var img = new Image { Width = 36, Height = 36 };
            _ = SetImageFromPngBytesAsync(img, entry.PreviewPng);

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            mid.Children.Add(new TextBlock { Text = entry.Name, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            mid.Children.Add(new TextBlock { Text = entry.IsBuiltIn ? "内置引擎默认图标" : "自定义视觉排除参考图", FontSize = 11, Opacity = 0.65 });

            var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            var sw = new ToggleSwitch { IsOn = entry.IsEnabled, OnContent = "启用", OffContent = "停用", MinWidth = 0 };
            var cap = entry;
            sw.Toggled += (_, _) => _exclusions.SetEnabled(cap.Id, sw.IsOn);
            acts.Children.Add(sw);

            if (!entry.IsBuiltIn)
            {
                var del = new Button { Content = "删除", Padding = new Thickness(8, 4, 8, 4) };
                del.Click += (_, _) => { _exclusions.RemoveCustom(cap.Id); RenderExclusionLibrary(); };
                acts.Children.Add(del);
            }

            Grid.SetColumn(mid, 1);
            Grid.SetColumn(acts, 2);
            grid.Children.Add(img);
            grid.Children.Add(mid);
            grid.Children.Add(acts);
            row.Child = grid;
            ExclusionListPanel.Children.Add(row);
        }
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
        _exclusions.AddFromIco(Path.GetFileNameWithoutExtension(file.Name), ico);
        RenderExclusionLibrary();
        SetStatus("success", $"已添加排除参考图：{file.Name}");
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

        // 免重启热切换对应存储与引擎实例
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
            RenderIconLibrary();
            RenderExclusionLibrary();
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
        this.AppWindow.Hide();
        await Task.Delay(220);
        try
        {
            return await SquareSnipService.CaptureSquareIcoAsync();
        }
        finally
        {
            this.AppWindow.Show();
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

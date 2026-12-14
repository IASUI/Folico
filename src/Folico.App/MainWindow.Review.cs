using Folico.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Folico.App;

public sealed partial class MainWindow
{
    private HashSet<string> _hits = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _manualPaths;
    private string? _manualRoot;
    private bool _reviewBusy;
    private string? _reviewTarget;
    private int _hitGeneration;
    private List<ReviewRow> _reviewRows = [];
    private sealed class ReviewRow(FolderCardVm folder, bool hit, List<IconCandidate> choices)
    {
        public FolderCardVm Folder { get; } = folder;
        public bool Hit { get; } = hit;
        public List<IconCandidate> Choices { get; } = choices;
        public IconCandidate? Candidate { get; set; } = choices.FirstOrDefault();
        public bool Selected { get; set; } = true;
        public bool Picked { get; set; }
        public int Group => Candidate != null ? 0 : Hit ? 1 : 2;
    }

    private static byte[] CurrentIco(FolderCardVm f)
    {
        var path = f.Inspection.ResolvedIconPath ?? throw new IOException("没有可读取的图标。");
        if (Path.GetExtension(path).Equals(".ico", StringComparison.OrdinalIgnoreCase))
            return File.ReadAllBytes(path);
        int index = f.Inspection.IconIndex;
        var icons = IcoCodec.ExtractIconsFromExecutable(path, index < 0 ? 512 : Math.Clamp(index + 1, 1, 512));
        return index < 0 ? icons.First(i => i.GroupId == $"#{-index}").OptimizedIco : icons[index].OptimizedIco;
    }

    private bool IsHit(FolderCardVm f)
    {
        if (!f.Inspection.HasIcon) return false;
        try { return _exclusions.FindBestMatch(CurrentIco(f)) != null; }
        catch { return false; }
    }

    private async Task RefreshExclusionHitsAsync(bool render = true)
    {
        int id = ++_hitGeneration;
        var snapshot = _allFolders.ToArray();
        var hits = await Task.Run(() => snapshot.Where(IsHit).Select(f => f.FolderPath).ToHashSet(StringComparer.OrdinalIgnoreCase));
        if (id != _hitGeneration) return;
        _hits = hits;
        if (render) { RenderFolderGrid(); UpdateInspectorUi(); }
    }

    private bool NeedsLegacyReview(FolderCardVm f) =>
        !f.Inspection.HasIcon && GetEffectiveOrigin(f) == FolderOriginKind.Manual;

    private bool MatchesFilter(FolderCardVm f, string mode) => mode switch
    {
        "all" => true,
        "hit" => _hits.Contains(f.FolderPath),
        "legacy" => NeedsLegacyReview(f),
        "Manual" => f.Inspection.HasIcon && GetEffectiveOrigin(f) == FolderOriginKind.Manual,
        "pending" => _manualPaths?.Contains(f.FolderPath) == true,
        "unset" => !f.Inspection.HasIcon,
        _ => string.Equals(GetEffectiveOrigin(f).ToString(), mode, StringComparison.OrdinalIgnoreCase)
    };

    private void SetFilterMode(string mode)
    {
        _filterMode = mode;
        if (mode == "legacy")
            SetStatus("info","这些目录保留了旧版手动偏好，缺少原图引用。选中目录后，点击右侧「从图库选图标」。");
        if (mode != "pending" && _manualPaths?.Count == 0) _manualPaths = null;
        RenderFolderGrid();
    }

    private void UpdateFilters()
    {
        FilterBar.Children.Clear();
        var q = SearchFolderBox.Text.Trim();
        var rows = _allFolders.Where(f => f.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();
        (string Key,string Label,byte R,byte G,byte B)[] defs = [
            ("pending","待处理",236,130,35), ("all","全部",128,140,152), ("legacy","待核对",226,122,60),
            ("unset","未设图标",133,143,164),
            ("hit","命中排除",232,151,12), ("Auto","自动设置",22,170,122), ("Manual","手动设置",58,137,235),
            ("Style","文件夹样式",167,112,232), ("External","外部 / 旧版",217,123,91)];
        foreach (var d in defs)
        {
            if (d.Key == "pending" && _manualPaths == null) continue;
            if (d.Key == "legacy" && _filterMode != "legacy" && !_allFolders.Any(NeedsLegacyReview)) continue;
            var btn = new Button { Content = $"{d.Label}  {rows.Count(f => MatchesFilter(f,d.Key))}",
                FontSize = 12, Padding = new Thickness(9,5,9,5), CornerRadius = new CornerRadius(12) };
            if (d.Key == _filterMode) btn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            else btn.Background = new SolidColorBrush(Color.FromArgb(d.Key == "hit" ? (byte)58 : (byte)34,d.R,d.G,d.B));
            if (d.Key == "legacy") ToolTipService.SetToolTip(btn,"保留了手动选择偏好，但原图引用缺失。默认自动设置会跳过这些目录。");
            btn.Click += (_,_) => SetFilterMode(d.Key);
            FilterBar.Children.Add(btn);
        }
    }

    private async void AutoApplyAll_Click(object sender, RoutedEventArgs e) => await ShowReviewAsync(null);

    private async Task ShowReviewAsync(string? target)
    {
        if (_allFolders.Count == 0) { SetStatus("warning","请先选择父目录。"); return; }
        _reviewTarget = target;
        _reviewRows.Clear();
        ReviewMode.SelectedIndex = 0;
        ReviewMode.Visibility = target == null ? Visibility.Visible : Visibility.Collapsed;
        WorkbenchPage.Visibility = Visibility.Collapsed;
        ReviewPage.Visibility = Visibility.Visible;
        await ScanReviewAsync();
    }

    private void CloseReview()
    {
        ReviewPage.Visibility = Visibility.Collapsed;
        WorkbenchPage.Visibility = Visibility.Visible;
        _reviewRows.Clear();
        ReviewList.Children.Clear();
    }

    private void ReviewBack_Click(object sender, RoutedEventArgs e)
    {
        if (!_reviewBusy) CloseReview();
    }

    private async void ReviewModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing && ReviewPage?.Visibility == Visibility.Visible && !_reviewBusy)
            await ScanReviewAsync();
    }

    private void MarkReviewBusy(bool busy)
    {
        _reviewBusy = busy;
        ReviewPage.IsHitTestVisible = !busy;
        ReviewMode.IsEnabled = !busy;
        ReviewScroll.IsEnabled = !busy;
        if (busy) ReviewApply.IsEnabled = false;
        foreach (var entry in MainNav.MenuItems.OfType<NavigationViewItem>()) entry.IsEnabled = !busy;
        SetBusy(busy);
    }

    private async Task ScanReviewAsync(bool preserve = false)
    {
        MarkReviewBusy(true);
        int mode = ReviewMode.SelectedIndex;
        ReviewHint.Text = "正在核对当前图标、排除规则和目录内备选…";
        ReviewHint.ClearValue(TextBlock.ForegroundProperty);
        ReviewApply.IsEnabled = false;
        try
        {
            await RefreshExclusionHitsAsync(false);
            var previous = _reviewRows.ToDictionary(r => r.Folder.FolderPath, StringComparer.OrdinalIgnoreCase);
            var scope = _allFolders.Where(f => _reviewTarget != null ? f.FolderPath == _reviewTarget :
                _hits.Contains(f.FolderPath) || GetEffectiveOrigin(f) == FolderOriginKind.Unset ||
                mode == 2 || (mode == 1 && GetEffectiveOrigin(f) == FolderOriginKind.Auto)).ToArray();
            var hits = _hits;
            _reviewRows = await Task.Run(() => scope.Select(f =>
            {
                var choices = _scanner.ScanCandidates(f.FolderPath, _exclusions).Where(c => !c.IsExcluded).ToList();
                var row = new ReviewRow(f, hits.Contains(f.FolderPath), choices);
                if (preserve && previous.TryGetValue(f.FolderPath,out var prior))
                {
                    row.Selected = prior.Selected;
                    if (prior.Picked && prior.Candidate is { } pick && _exclusions.FindBestMatch(pick.OptimizedIcoBytes) == null)
                    {
                        row.Picked = true;
                        row.Candidate = pick;
                    }
                }
                return row;
            }).ToList());
            ReviewHint.Text = _reviewTarget != null ? "图标已加入排除库。确认后处理当前目录，同类图标可在「命中排除」中查看。" :
                mode switch {
                    2 => "注意：将同时重检手动、样式、保留默认和外部目录。请逐项核对后执行。",
                    1 => "补齐、清理，并重新选择已自动设置的图标。",
                    _ => "只补齐未设图标的目录并处理命中排除的图标。其余图标和保留默认的目录不变。" };
            if (mode == 2) ReviewHint.Foreground = new SolidColorBrush(Color.FromArgb(255,224,74,64));
            DrawReview();
            RenderFolderGrid();
            if (!preserve) ReviewScroll.ChangeView(null,0,null);
        }
        catch (Exception ex) { ReviewHint.Text = ex.Message; ReviewList.Children.Clear(); ReviewApply.IsEnabled = false; }
        finally { MarkReviewBusy(false); }
    }

    private void RefreshApplyButton()
    {
        int apply = _reviewRows.Count(r => r.Selected && r.Group == 0);
        int clear = _reviewRows.Count(r => r.Selected && r.Group == 1);
        ReviewApply.Content = $"确认执行（设置 {apply} 个 · 恢复默认 {clear} 个）";
        ReviewApply.IsEnabled = apply + clear > 0;
    }

    private void DrawReview()
    {
        ReviewList.Children.Clear();
        string[] titles = ["设置或替换图标", "撤下已排除图标，恢复默认", "无可用候选，需手动处理"];
        for (int i = 0; i < titles.Length; i++)
        {
            var rows = _reviewRows.Where(r => r.Group == i).ToArray();
            ReviewList.Children.Add(new TextBlock { Text = $"{titles[i]}  ·  {rows.Length}", FontSize = 17,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0,8,0,2) });
            if (i == 2 && rows.Length > 0)
            {
                var pending = new Button { Content = $"在工作台查看这 {rows.Length} 个目录" };
                pending.Click += (_,_) =>
                {
                    _manualPaths = rows.Select(r => r.Folder.FolderPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    _manualRoot = RootFolderBox.Text.Trim();
                    CloseReview();
                    SearchFolderBox.Text = "";
                    SetFilterMode("pending");
                    SelectFolder(rows[0].Folder);
                };
                ReviewList.Children.Add(pending);
                ReviewList.Children.Add(new TextBlock { Text = string.Join("、", rows.Select(r => r.Folder.Name)), TextWrapping = TextWrapping.Wrap, Opacity = .72 });
            }
            else foreach (var row in rows) DrawReviewRow(row);
        }
        RefreshApplyButton();
    }

    private void DrawReviewRow(ReviewRow row)
    {
        var panel = new Grid { ColumnSpacing = 10 };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1,GridUnitType.Star), GridLength.Auto })
            panel.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        void Add(FrameworkElement e, int i) { e.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(e,i); panel.Children.Add(e); }
        var check = new CheckBox { IsChecked = row.Selected, MinWidth = 28 };
        check.Click += (_,_) => { row.Selected = check.IsChecked == true; RefreshApplyButton(); };
        Add(check,0);
        var old = new Image { Width = 68, Height = 68 };
        if (row.Folder.Inspection.HasIcon) { Add(old,1); _ = LoadFolderPreviewIntoAsync(row.Folder,old); }
        else Add(new TextBlock { Text = "默认", Width = 68, TextAlignment = TextAlignment.Center },1);
        Add(new TextBlock { Text = "→", FontSize = 20 },2);
        var text = new StackPanel { Spacing = 5 };
        text.Children.Add(new TextBlock { Text = row.Folder.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = (row.Hit ? "命中排除 · " : "") + (row.Candidate?.SourceLabel ?? "无替代图，将恢复默认"), Opacity = .72, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        Add(text,4);
        var gallery = new Button { Content = "从图库选图标", FontSize = 12 };
        gallery.Click += (_,_) => OpenGallery(row.Folder, row);
        if (row.Candidate is { } candidate)
        {
            var next = new Image { Width = 76, Height = 76 };
            _ = SetImageFromPngBytesAsync(next,IcoCodec.ExtractBestPng(candidate.OptimizedIcoBytes));
            Add(next,3);
            var actions = new StackPanel { Spacing = 4 };
            var exclude = new Button { Content = "排除此图并换备选", FontSize = 12 };
            exclude.Click += async (_,_) =>
            {
                try
                {
                    _exclusions.AddFromIco(null,candidate.OptimizedIcoBytes);
                    RenderExclusionLibrary();
                    await ScanReviewAsync(true);
                }
                catch (Exception ex) { SetStatus("error",ex.Message); }
            };
            actions.Children.Add(exclude);
            var change = new Button { Content = "换目录内其他图", FontSize = 12, IsEnabled = row.Choices.Any(c=>c!=candidate) };
            var choices = new StackPanel { Spacing = 4 };
            var menu = new Flyout { Content = new ScrollViewer { Content = choices, MaxHeight = 360 } };
            foreach (var choice in row.Choices.Where(c => c != candidate))
            {
                var image = new Image { Width = 48, Height = 48 };
                _ = SetImageFromPngBytesAsync(image,IcoCodec.ExtractBestPng(choice.OptimizedIcoBytes));
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                line.Children.Add(image);
                line.Children.Add(new TextBlock { Text = choice.SourceLabel, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 230, TextTrimming = TextTrimming.CharacterEllipsis });
                var item = new Button { Content = line };
                item.Click += (_,_) => { row.Candidate = choice; row.Picked = true; row.Selected = true; DrawReview(); };
                choices.Children.Add(item);
            }
            change.Flyout = menu;
            actions.Children.Add(change);
            actions.Children.Add(gallery);
            Add(actions,5);
        }
        else
        {
            Add(new TextBlock { Text = "恢复默认", Width = 76, TextAlignment = TextAlignment.Center },3);
            Add(gallery,5);
        }
        ReviewList.Children.Add(new Border { Child = panel, Padding = new Thickness(12,8,12,8), CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"] });
    }

    private async void ApplyReview_Click(object sender, RoutedEventArgs e)
    {
        if (_reviewBusy) return;
        MarkReviewBusy(true);
        int set = 0, clear = 0;
        var failures = new List<string>();
        try
        {
            foreach (var r in _reviewRows.Where(r => r.Selected && r.Group != 2).ToArray())
            {
                string path = r.Folder.FolderPath;
                try
                {
                    if (!Directory.Exists(path) || _writer.Inspect(path) != r.Folder.Inspection ||
                        (r.Group == 1 && !IsHit(r.Folder)) ||
                        (r.Candidate != null && _exclusions.FindBestMatch(r.Candidate.OptimizedIcoBytes) != null))
                    { failures.Add(r.Folder.Name); continue; }
                    var result = r.Candidate == null ? await _writer.RestoreDefaultAsync(path) :
                        await _writer.ApplyIconBytesAsync(path,r.Candidate.OptimizedIcoBytes);
                    if (!result.Ok) { failures.Add(r.Folder.Name); continue; }
                    RecordFolderOrigin(path, r.Candidate == null ? FolderOriginKind.Unset :
                        r.Picked ? FolderOriginKind.Manual : FolderOriginKind.Auto);
                    if (r.Candidate == null) clear++; else set++;
                }
                catch { failures.Add(r.Folder.Name); }
            }
            var pending = _reviewRows.Where(r => r.Group == 2).Select(r=>r.Folder.FolderPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _manualPaths = pending.Count == 0 ? null : pending;
            _manualRoot = RootFolderBox.Text.Trim();
            _filterMode = "all";
            CloseReview();
            await LoadRootFolderAsync(RootFolderBox.Text.Trim());
            SetStatus(failures.Count == 0 ? "success" : "warning",
                $"已设置 {set} 个，恢复默认 {clear} 个。" + (failures.Count == 0 ? "" : $"未处理 {failures.Count} 个：{string.Join("、",failures.Take(3))}"));
        }
        finally { MarkReviewBusy(false); }
    }
}

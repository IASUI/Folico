using Folico.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Folico.App;

public sealed partial class MainWindow
{
    private FrameworkElement? _galleryParent;
    private FolderCardVm? _galleryFolder;
    private ReviewRow? _galleryRow;
    private List<LibraryIconItem> _galleryIcons = [];
    private LibraryIconItem? _gallerySelection;
    private byte[]? _galleryBytes;
    private int _galleryViewId;
    private bool _galleryApplying;

    private void InspGallery_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder != null) OpenGallery(_selectedFolder, null);
    }

    private void StyleGallery_Click(object sender, RoutedEventArgs e) => OpenGallery(null, null);

    private void OpenGallery(FolderCardVm? folder, ReviewRow? row)
    {
        if (_galleryParent != null) return;
        try { _galleryIcons = _library.ListIcons(); }
        catch (Exception ex) { SetStatus("error",ex.Message); return; }
        _galleryFolder = folder;
        _galleryRow = row;
        _galleryParent = row != null ? ReviewPage : folder != null ? WorkbenchPage : StylesPage;
        _galleryParent.Visibility = Visibility.Collapsed;
        GalleryTarget.Text = folder?.Name ?? "文件夹样式 · 透视缩略图";
        ToolTipService.SetToolTip(GalleryTarget,folder?.FolderPath ?? "作为首张缩略图添加到当前样式");
        GalleryConfirm.Content = row != null ? "加入本次审查" : folder != null ? "应用到当前文件夹" : "添加到样式素材";
        GalleryPicker.Visibility = Visibility.Visible;
        if (GalleryQuery.Text.Length == 0) RenderGallery();
        else GalleryQuery.Text = "";
        GalleryQuery.Focus(FocusState.Programmatic);
    }

    private void CloseGallery()
    {
        ++_galleryViewId;
        GalleryPicker.Visibility = Visibility.Collapsed;
        if (_galleryParent != null) _galleryParent.Visibility = Visibility.Visible;
        _galleryParent = null;
        _galleryRow = null;
        _galleryFolder = null;
        _galleryIcons = [];
        GalleryGrid.Items.Clear();
        ClearGalleryChoice();
    }

    private void GalleryBack_Click(object sender, RoutedEventArgs e)
    {
        if (!_galleryApplying) CloseGallery();
    }

    private void Gallery_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && !_galleryApplying) { e.Handled = true; CloseGallery(); }
    }

    private void GalleryQueryChanged(object sender, TextChangedEventArgs e)
    {
        if (_galleryParent != null) RenderGallery();
    }

    private void ClearGalleryChoice()
    {
        _gallerySelection = null;
        _galleryBytes = null;
        GalleryPreview.Source = null;
        GalleryChoice.Text = "选择一个图标";
        GalleryNote.Text = "单击预览，双击确认。按 Esc 返回。";
        GalleryConfirm.IsEnabled = false;
    }

    private void RenderGallery()
    {
        int generation = ++_galleryViewId;
        ClearGalleryChoice();
        GalleryGrid.Items.Clear();
        var query = GalleryQuery.Text.Trim();
        foreach (var item in _galleryIcons.Where(i => i.DisplayName.Contains(query,StringComparison.OrdinalIgnoreCase) ||
                                                i.FileName.Contains(query,StringComparison.OrdinalIgnoreCase)))
        {
            var thumb = new Image { Width = 88,Height = 88,Stretch = Stretch.Uniform };
            var contents = new StackPanel { Spacing = 6 };
            contents.Children.Add(thumb);
            contents.Children.Add(new TextBlock { Text = item.DisplayName,FontSize = 12,MaxLines = 2,Height = 34,
                TextTrimming = TextTrimming.CharacterEllipsis,TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
            var card = new Border { Width = 134, Padding = new Thickness(8,12,8,8), Child = contents, Tag = item,
                CornerRadius = new CornerRadius(8), Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"] };
            ToolTipService.SetToolTip(card,item.DisplayName);
            card.DoubleTapped += async (_,args) =>
            {
                args.Handled = true;
                if (_gallerySelection == item && GalleryConfirm.IsEnabled) await ApplyGalleryAsync();
            };
            GalleryGrid.Items.Add(card);
            _ = LoadGalleryThumbAsync(item,thumb,generation);
        }
        int count = GalleryGrid.Items.Count;
        GalleryCount.Text = $"{count} / {_galleryIcons.Count} 个";
        GalleryEmpty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        GalleryEmpty.Text = _galleryIcons.Count == 0 ? "图库为空。请先在「图标收藏库」导入图片或截图。" : "没有匹配的图标，换个关键词试试。";
        if (count > 0) GalleryGrid.ScrollIntoView(GalleryGrid.Items[0]);
    }

    private static readonly SemaphoreSlim GalleryReaders = new(4);

    private async Task LoadGalleryThumbAsync(LibraryIconItem item, Image image, int generation)
    {
        await GalleryReaders.WaitAsync();
        try
        {
            if (generation != _galleryViewId) return;
            var png = await Task.Run(() => IcoCodec.ExtractBestPng(File.ReadAllBytes(item.FullPath)));
            if (generation == _galleryViewId) await SetImageFromPngBytesAsync(image,png);
        }
        catch { ToolTipService.SetToolTip(image,"图标无法读取"); }
        finally { GalleryReaders.Release(); }
    }

    private async void GallerySelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if (GalleryPreview == null) return;
        ClearGalleryChoice();
        if (GalleryGrid.SelectedItem is not Border { Tag: LibraryIconItem item }) return;
        _gallerySelection = item;
        GalleryChoice.Text = item.DisplayName;
        GalleryNote.Text = "正在读取图标…";
        int generation = _galleryViewId;
        try
        {
            var bytes = await File.ReadAllBytesAsync(item.FullPath);
            var data = await Task.Run(() => (Png:IcoCodec.ExtractBestPng(bytes),Hit:_exclusions.FindBestMatch(bytes)));
            var preview = new Image();
            await SetImageFromPngBytesAsync(preview,data.Png);
            if (_gallerySelection != item || generation != _galleryViewId) return;
            GalleryPreview.Source = preview.Source;
            _galleryBytes = bytes;
            GalleryNote.Text = _galleryFolder == null ? "将作为第一张素材加入当前样式。" :
                data.Hit != null ? (_galleryRow == null ? "此图命中排除库。手动应用后仍会出现在「命中排除」中。" : "此图命中排除库，请换一张。") :
                _galleryRow != null ? "先预览，确认执行后记为手动设置。" : "图标将保存在当前文件夹内，并记为手动设置。";
            GalleryConfirm.IsEnabled = _galleryRow == null || data.Hit == null;
        }
        catch (Exception ex)
        {
            if (_gallerySelection == item && generation == _galleryViewId) GalleryNote.Text = $"读取失败 · {ex.Message}";
        }
    }

    private async void GalleryConfirm_Click(object sender, RoutedEventArgs e) => await ApplyGalleryAsync();

    private async Task ApplyGalleryAsync()
    {
        if (_galleryApplying || !GalleryConfirm.IsEnabled || _gallerySelection is not { } item || _galleryBytes is not { } bytes) return;
        _galleryApplying = true;
        GalleryPicker.IsHitTestVisible = false;
        GalleryConfirm.IsEnabled = false;
        foreach (var nav in MainNav.MenuItems.OfType<NavigationViewItem>()) nav.IsEnabled = false;
        try
        {
            if (_galleryRow is { } row)
            {
                if (_exclusions.FindBestMatch(bytes) != null) throw new IOException("此图已被排除，请换一张。");
                row.Candidate = new IconCandidate(item.FullPath, "图库 · " + item.DisplayName, bytes,
                    IcoCodec.ReadSizes(bytes).DefaultIfEmpty(0).Max(),false,null,0,0);
                row.Picked = row.Selected = true;
                CloseGallery();
                DrawReview();
            }
            else if (_galleryFolder is { } folder)
            {
                if (_selectedFolder?.FolderPath != folder.FolderPath || !Directory.Exists(folder.FolderPath) ||
                    _writer.Inspect(folder.FolderPath) != folder.Inspection) throw new IOException("目标目录已变化，请返回工作台刷新后再试。");
                var res = await _writer.ApplyIconBytesAsync(folder.FolderPath,bytes);
                if (!res.Ok) throw new IOException(res.Message);
                RecordFolderOrigin(folder.FolderPath,FolderOriginKind.Manual);
                CloseGallery();
                await RefreshSingleFolderAsync(folder.FolderPath);
                SetStatus("success",$"已将「{item.DisplayName}」应用到「{folder.Name}」并记为手动设置。");
            }
            else
            {
                var png = IcoCodec.ExtractBestPng(bytes);
                if (!_isRealCandidates) { _isRealCandidates = true; _candidateThumbs.Clear(); _selectedThumbIndices.Clear(); }
                int previous = _candidateThumbs.FindIndex(t => t.PngBytes.AsSpan().SequenceEqual(png));
                if (previous < 0) { _candidateThumbs.Insert(0,new HarvestedThumb(item.FullPath,item.DisplayName,png)); }
                _selectedThumbIndices = _selectedThumbIndices.Select(i => previous < 0 ? i + 1 : i)
                    .Prepend(Math.Max(0,previous)).Distinct().Take(4).ToList();
                CloseGallery();
                StyleThumbCountText.Text = $"图库 · {item.DisplayName}（已选 {_selectedThumbIndices.Count} 张）";
                RenderCandidateThumbsGrid();
                BuildPeekLayoutCards();
                UpdateStylePreview();
            }
        }
        catch (Exception ex)
        {
            if (_galleryParent != null) { GalleryNote.Text = ex.Message; GalleryConfirm.IsEnabled = true; }
            else SetStatus("error",ex.Message);
        }
        finally
        {
            foreach (var nav in MainNav.MenuItems.OfType<NavigationViewItem>()) nav.IsEnabled = true;
            GalleryPicker.IsHitTestVisible = true;
            _galleryApplying = false;
        }
    }
}

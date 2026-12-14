using Folico.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Folico.App;

public sealed partial class MainWindow
{
    private async void MigrateLegacy_Click(object sender, RoutedEventArgs e)
    {
        async Task<string?> PickAsync()
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            return (await picker.PickSingleFolderAsync())?.Path;
        }
        var root = await PickAsync();
        if (root == null) return;
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(RootFolderBox.Text.Trim())) parents.Add(RootFolderBox.Text.Trim());
        try
        {
            while (true)
            {
                SetBusy(true,"正在核对旧图标引用…");
                var plan = await Task.Run(() => LegacyMigration.Analyze(root, parents));
                SetBusy(false);
                var unresolved = plan.Rows.Where(r => r.Action is LegacyAction.Unresolved or LegacyAction.ProtectManual or LegacyAction.Missing).ToArray();
                var panel = new StackPanel { Spacing = 10 };
                panel.Children.Add(new TextBlock { Text = $"图库 {plan.Gallery.Length} 个 · 可接管 {plan.Rows.Count(r => r.Action == LegacyAction.Copy)} 个目录 · 待核对 {unresolved.Length} 个",
                    TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                panel.Children.Add(new TextBlock { Text = "导入图库与排除规则，仅接管所选父目录下能确定原图的文件夹。现有 Folico 图标保持不变。原设置将备份到数据目录。",
                    TextWrapping = TextWrapping.Wrap });
                foreach (var parent in parents)
                {
                    var check = new CheckBox { Content = parent, IsChecked = true, MaxWidth = 460 };
                    check.Unchecked += (_,_) => parents.Remove(parent);
                    check.Checked += (_,_) => parents.Add(parent);
                    panel.Children.Add(check);
                }
                panel.Children.Add(new ScrollViewer { MaxHeight = 220, Content = new TextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = string.Join(Environment.NewLine,plan.Rows.Select(r => $"{r.Note} · {Path.GetFileName(r.Folder)}")) } });
                var dlg = new ContentDialog { Title = "核对旧版图标", Content = panel, PrimaryButtonText = "迁移所选目录",
                    SecondaryButtonText = "添加父目录", CloseButtonText = "取消", XamlRoot = Content.XamlRoot };
                var action = await dlg.ShowAsync();
                if (action == ContentDialogResult.Secondary)
                {
                    if (await PickAsync() is { } extra) parents.Add(extra);
                    continue;
                }
                if (action != ContentDialogResult.Primary) return;
                plan = plan with { Rows = plan.Rows.Where(r => parents.Contains(Path.GetDirectoryName(r.Folder)!)).ToArray() };
                SetBusy(true,"正在迁移并备份原设置…");
                var result = await Task.Run(() => LegacyMigration.ApplyAsync(plan,_dataDir,_writer,_library,_exclusions));
                foreach (var row in result.Completed)
                    _folderOrigins[row.Folder] = row.Preference switch { 1 => FolderOriginKind.Auto, 3 => FolderOriginKind.WindowsDefault, _ => FolderOriginKind.Manual };
                _store.SaveFolderOrigins(_folderOrigins);
                RenderIconLibrary();
                RenderExclusionLibrary();
                if (Directory.Exists(RootFolderBox.Text)) await LoadRootFolderAsync(RootFolderBox.Text);
                SetStatus(result.Errors.Count == 0 ? "success" : "warning",
                    $"已处理图库 {result.Imported} 个，新增排除 {result.Rules} 条，接管 {result.Completed.Count(r => r.Action == LegacyAction.Copy)} 个目录。失败 {result.Errors.Count} 个。备份位于 {result.Backup}");
                return;
            }
        }
        catch (Exception ex) { SetStatus("error", ex.Message); }
        finally { SetBusy(false); }
    }
}

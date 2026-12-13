using System.Runtime.InteropServices;
using System.Threading;
using Folico.Engine;
using Microsoft.UI.Xaml;

namespace Folico.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "Global\\Folico_SingleInstance_Mutex_v1";
    private static Mutex? _instanceMutex;
    private Window? _window;

    public App()
    {
        this.InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 支持无头轻量刷新模式（供 Rust 低占用后台监听在目录真有变化时按需调用，执行完立即退出释放全部内存）
        var cmdArgs = Environment.GetCommandLineArgs();
        for (int i = 1; i < cmdArgs.Length - 1; i++)
        {
            if (cmdArgs[i].Equals("--refresh-peek", StringComparison.OrdinalIgnoreCase))
            {
                RunHeadlessPeekRefresh(cmdArgs[i + 1]);
                Environment.Exit(0);
                return;
            }
        }

        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            ActivateExistingWindow();
            Environment.Exit(0);
            return;
        }

        _window = new MainWindow();
        _window.Closed += (_, _) =>
        {
            try { _instanceMutex?.ReleaseMutex(); } catch { }
            _instanceMutex?.Dispose();
        };
        _window.Activate();
    }

    private static void RunHeadlessPeekRefresh(string folderPath)
    {
        try
        {
            var root = LocalStoreService.ResolveInstallRoot();
            var storage = new StoragePathService(root);
            var store = new LocalStoreService(storage.DataDir);
            var watchList = store.LoadPeekWatches();
            var rec = watchList.FirstOrDefault(w => string.Equals(w.FolderPath, folderPath, StringComparison.OrdinalIgnoreCase));
            if (rec is null || !Directory.Exists(folderPath)) return;

            var exclusions = new ExclusionLibrary(storage.DataDir);
            var writer = new FolderIconWriter(Path.Combine(storage.IconsDir, "Converted"));
            var scanner = new IconScanner();
            var thumbs = scanner.HarvestInnerThumbnails(folderPath, exclusions, writer, maxCount: 4);
            var ico = FolderStyleComposer.ComposeIco(rec.Style, thumbs);
            writer.ApplyIconBytesAsync(folderPath, ico).GetAwaiter().GetResult();
        }
        catch { }
    }

    private static void ActivateExistingWindow()
    {
        try
        {
            var hwnd = FindWindowW(null, "Folico · 匣徽");
            if (hwnd != 0)
            {
                ShowWindow(hwnd, 9); // SW_RESTORE
                SetForegroundWindow(hwnd);
            }
        }
        catch { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);
}

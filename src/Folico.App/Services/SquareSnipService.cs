using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Folico.Engine;

namespace Folico.App;

/// <summary>
/// 原生 Win32 全屏「1:1 锁定正方形截图取图」覆盖层：
/// - 强制 1:1 正方形选区，支持拖动移动、四角等比拉伸、方向键逐像素微调；
/// - 回车或双击确认后自动裁切并无损编码为 6 尺寸 PNG-ICO。
/// </summary>
public static class SquareSnipService
{
    public static Task<byte[]?> CaptureSquareIcoAsync()
    {
        var tcs = new TaskCompletionSource<byte[]?>();
        var thread = new Thread(() =>
        {
            try
            {
                var result = RunModalSnip();
                tcs.TrySetResult(result);
            }
            catch
            {
                tcs.TrySetResult(null);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    private static byte[]? RunModalSnip()
    {
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (vw <= 0 || vh <= 0) return null;

        using var screenBmp = new Bitmap(vw, vh, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(screenBmp))
        {
            g.CopyFromScreen(vx, vy, 0, 0, new Size(vw, vh), CopyPixelOperation.SourceCopy);
        }

        // 预生成暗化底图，绘制零卡顿
        using var dimmedBmp = new Bitmap(vw, vh, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dimmedBmp))
        {
            g.DrawImageUnscaled(screenBmp, 0, 0);
            using var dim = new SolidBrush(Color.FromArgb(148, 0, 0, 0));
            g.FillRectangle(dim, 0, 0, vw, vh);
        }

        var session = new SnipSession(screenBmp, dimmedBmp, vx, vy, vw, vh);
        return session.Run();
    }

    private sealed class SnipSession
    {
        private readonly Bitmap _screen;
        private readonly Bitmap _dimmed;
        private readonly int _vx, _vy, _vw, _vh;

        private int _selX, _selY, _selSize;
        private string _dragMode = "none"; // none | draw | move | tl | tr | bl | br
        private int _dragStartX, _dragStartY;
        private int _origX, _origY, _origSize;
        private bool _confirmed;
        private bool _done;
        private nint _hwnd;
        private WndProcDelegate? _wndProc;

        public SnipSession(Bitmap screen, Bitmap dimmed, int vx, int vy, int vw, int vh)
        {
            _screen = screen;
            _dimmed = dimmed;
            _vx = vx; _vy = vy; _vw = vw; _vh = vh;
            _selSize = 256;
            _selX = Math.Max(0, (vw - _selSize) / 2);
            _selY = Math.Max(0, (vh - _selSize) / 2);
        }

        public byte[]? Run()
        {
            string className = "FolicoSquareSnipOverlay_" + Guid.NewGuid().ToString("N");
            _wndProc = WndProc;

            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                style = CS_DBLCLKS | CS_HREDRAW | CS_VREDRAW,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = GetModuleHandleW(null),
                hCursor = LoadCursorW(0, IDC_CROSS),
                lpszClassName = className
            };

            if (RegisterClassExW(ref wc) == 0) return null;

            try
            {
                _hwnd = CreateWindowExW(
                    WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
                    className,
                    "Folico 1:1 方形截图",
                    WS_POPUP | WS_VISIBLE,
                    _vx, _vy, _vw, _vh,
                    0, 0, wc.hInstance, 0);

                if (_hwnd == 0) return null;
                SetForegroundWindow(_hwnd);
                InvalidateRect(_hwnd, 0, false);

                while (!_done && GetMessageW(out var msg, 0, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }

                if (!_confirmed || _selSize < 16) return null;

                var rect = new Rectangle(
                    Math.Clamp(_selX, 0, _vw - 1),
                    Math.Clamp(_selY, 0, _vh - 1),
                    Math.Clamp(_selSize, 16, _vw - _selX),
                    Math.Clamp(_selSize, 16, _vh - _selY));

                using var cropped = _screen.Clone(rect, PixelFormat.Format32bppArgb);
                return IcoCodec.ConvertBitmapToPngIco(cropped);
            }
            finally
            {
                if (_hwnd != 0) DestroyWindow(_hwnd);
                UnregisterClassW(className, wc.hInstance);
            }
        }

        private nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
        {
            switch (msg)
            {
                case WM_ERASEBKGND:
                    return 1;

                case WM_PAINT:
                    PaintOverlay(hwnd);
                    return 0;

                case WM_KEYDOWN:
                    int vk = (int)wParam;
                    if (vk == VK_ESCAPE) { _confirmed = false; _done = true; PostQuitMessage(0); return 0; }
                    if (vk == VK_RETURN) { _confirmed = true; _done = true; PostQuitMessage(0); return 0; }
                    if (vk == VK_LEFT) _selX = Math.Max(0, _selX - 1);
                    else if (vk == VK_RIGHT) _selX = Math.Min(_vw - _selSize, _selX + 1);
                    else if (vk == VK_UP) _selY = Math.Max(0, _selY - 1);
                    else if (vk == VK_DOWN) _selY = Math.Min(_vh - _selSize, _selY + 1);
                    InvalidateRect(hwnd, 0, false);
                    return 0;

                case WM_RBUTTONDOWN:
                    _confirmed = false; _done = true; PostQuitMessage(0);
                    return 0;

                case WM_LBUTTONDBLCLK:
                    int dx = (short)(lParam.ToInt64() & 0xFFFF);
                    int dy = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                    if (dx >= _selX && dx <= _selX + _selSize && dy >= _selY && dy <= _selY + _selSize)
                    {
                        _confirmed = true; _done = true; PostQuitMessage(0);
                    }
                    return 0;

                case WM_LBUTTONDOWN:
                    int mx = (short)(lParam.ToInt64() & 0xFFFF);
                    int my = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                    _dragStartX = mx; _dragStartY = my;
                    _origX = _selX; _origY = _selY; _origSize = _selSize;
                    _dragMode = HitTest(mx, my);
                    if (_dragMode == "draw")
                    {
                        _selX = mx; _selY = my; _selSize = 32;
                    }
                    SetCapture(hwnd);
                    InvalidateRect(hwnd, 0, false);
                    return 0;

                case WM_MOUSEMOVE:
                    if (_dragMode != "none")
                    {
                        int cx = (short)(lParam.ToInt64() & 0xFFFF);
                        int cy = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                        UpdateSelection(cx, cy);
                        InvalidateRect(hwnd, 0, false);
                    }
                    return 0;

                case WM_LBUTTONUP:
                    if (_dragMode != "none")
                    {
                        _dragMode = "none";
                        ReleaseCapture();
                        InvalidateRect(hwnd, 0, false);
                    }
                    return 0;
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        private string HitTest(int x, int y)
        {
            const int r = 14;
            if (Math.Abs(x - _selX) <= r && Math.Abs(y - _selY) <= r) return "tl";
            if (Math.Abs(x - (_selX + _selSize)) <= r && Math.Abs(y - _selY) <= r) return "tr";
            if (Math.Abs(x - _selX) <= r && Math.Abs(y - (_selY + _selSize)) <= r) return "bl";
            if (Math.Abs(x - (_selX + _selSize)) <= r && Math.Abs(y - (_selY + _selSize)) <= r) return "br";
            if (x >= _selX && x <= _selX + _selSize && y >= _selY && y <= _selY + _selSize) return "move";
            return "draw";
        }

        private void UpdateSelection(int cx, int cy)
        {
            int dx = cx - _dragStartX;
            int dy = cy - _dragStartY;

            if (_dragMode == "move")
            {
                _selX = Math.Clamp(_origX + dx, 0, _vw - _selSize);
                _selY = Math.Clamp(_origY + dy, 0, _vh - _selSize);
            }
            else if (_dragMode == "draw")
            {
                int side = Math.Max(32, Math.Max(Math.Abs(dx), Math.Abs(dy)));
                int nx = dx >= 0 ? _dragStartX : _dragStartX - side;
                int ny = dy >= 0 ? _dragStartY : _dragStartY - side;
                _selSize = Math.Min(side, Math.Min(_vw, _vh));
                _selX = Math.Clamp(nx, 0, _vw - _selSize);
                _selY = Math.Clamp(ny, 0, _vh - _selSize);
            }
            else if (_dragMode == "br")
            {
                int d = Math.Abs(dx) > Math.Abs(dy) ? dx : dy;
                int maxS = Math.Min(_vw - _origX, _vh - _origY);
                _selSize = Math.Clamp(_origSize + d, 32, maxS);
            }
            else if (_dragMode == "tl")
            {
                int d = Math.Abs(dx) > Math.Abs(dy) ? -dx : -dy;
                int right = _origX + _origSize;
                int bottom = _origY + _origSize;
                int maxS = Math.Min(right, bottom);
                int ns = Math.Clamp(_origSize + d, 32, maxS);
                _selSize = ns;
                _selX = right - ns;
                _selY = bottom - ns;
            }
            else if (_dragMode == "tr")
            {
                int d = Math.Abs(dx) > Math.Abs(dy) ? dx : -dy;
                int bottom = _origY + _origSize;
                int maxS = Math.Min(_vw - _origX, bottom);
                int ns = Math.Clamp(_origSize + d, 32, maxS);
                _selSize = ns;
                _selY = bottom - ns;
            }
            else if (_dragMode == "bl")
            {
                int d = Math.Abs(dx) > Math.Abs(dy) ? -dx : dy;
                int right = _origX + _origSize;
                int maxS = Math.Min(right, _vh - _origY);
                int ns = Math.Clamp(_origSize + d, 32, maxS);
                _selSize = ns;
                _selX = right - ns;
            }
        }

        private void PaintOverlay(nint hwnd)
        {
            nint hdc = BeginPaint(hwnd, out var ps);
            try
            {
                using var frame = new Bitmap(_vw, _vh, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(frame))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.DrawImageUnscaled(_dimmed, 0, 0);

                    var selRect = new Rectangle(_selX, _selY, _selSize, _selSize);
                    g.DrawImage(_screen, selRect, selRect, GraphicsUnit.Pixel);

                    using var borderPen = new Pen(Color.FromArgb(255, 56, 189, 248), 2.5f);
                    g.DrawRectangle(borderPen, selRect);

                    // 四角手柄
                    int hr = 5;
                    Point[] corners =
                    [
                        new(_selX, _selY),
                        new(_selX + _selSize, _selY),
                        new(_selX, _selY + _selSize),
                        new(_selX + _selSize, _selY + _selSize)
                    ];
                    foreach (var pt in corners)
                    {
                        var r = new Rectangle(pt.X - hr, pt.Y - hr, hr * 2, hr * 2);
                        g.FillEllipse(Brushes.White, r);
                        g.DrawEllipse(borderPen, r);
                    }

                    // 顶部实时像素与快捷提示胶囊
                    string label = $"1:1 正方形 · {_selSize} × {_selSize} px   |   双击或按 Enter 确认生成 ICO   |   右键或 Esc 取消";
                    using var font = new Font("Microsoft YaHei UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
                    var textSize = g.MeasureString(label, font);
                    int pillW = (int)textSize.Width + 24;
                    int pillH = 30;
                    int pillX = Math.Clamp(_selX, 12, _vw - pillW - 12);
                    int pillY = _selY >= pillH + 12 ? _selY - pillH - 8 : _selY + _selSize + 10;

                    using var pillBg = new SolidBrush(Color.FromArgb(228, 22, 26, 36));
                    g.FillRectangle(pillBg, pillX, pillY, pillW, pillH);
                    g.DrawRectangle(borderPen, pillX, pillY, pillW, pillH);
                    g.DrawString(label, font, Brushes.White, pillX + 12, pillY + 7);
                }

                using var screenG = Graphics.FromHdc(hdc);
                screenG.DrawImageUnscaled(frame, 0, 0);
            }
            finally
            {
                EndPaint(hwnd, ref ps);
            }
        }
    }

    private delegate nint WndProcDelegate(nint hwnd, uint msg, nuint wParam, nint lParam);

    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
    private const uint CS_VREDRAW = 0x0001, CS_HREDRAW = 0x0002, CS_DBLCLKS = 0x0008;
    private const uint WS_POPUP = 0x80000000, WS_VISIBLE = 0x10000000;
    private const uint WS_EX_TOPMOST = 0x00000008, WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014, WM_KEYDOWN = 0x0100;
    private const uint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONDOWN = 0x0204;
    private const int VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28;
    private const int IDC_CROSS = 32515;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize; public uint style; public nint lpfnWndProc; public int cbClsExtra; public int cbWndExtra;
        public nint hInstance; public nint hIcon; public nint hCursor; public nint hbrBackground;
        public string? lpszMenuName; public string lpszClassName; public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public nint hwnd; public uint message; public nuint wParam; public nint lParam; public uint time; public int ptX; public int ptY; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT { public nint hdc; public bool fErase; public int rcLeft, rcTop, rcRight, rcBottom; public bool fRestore; public bool fIncUpdate; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved; }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? lpModuleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadCursorW(nint hInstance, int lpCursorName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEX lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string lpClassName, nint hInstance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint hWnd, nint lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern nint SetCapture(nint hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int nExitCode);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint BeginPaint(nint hWnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(nint hWnd, ref PAINTSTRUCT lpPaint);
}

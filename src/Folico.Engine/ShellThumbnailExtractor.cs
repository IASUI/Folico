using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Folico.Engine;

/// <summary>
/// 调用 Windows 原生 IShellItemImageFactory 获取任意文件（视频 mp4/mkv/webm/avi/mov、WebP/AVIF/PNG/JPG、文件夹等）的 256px 高清缩略图。
/// </summary>
public static class ShellThumbnailExtractor
{
    public static byte[]? TryExtractThumbnailPng(string filePath, int size = 256)
    {
        if (string.IsNullOrWhiteSpace(filePath) || (!File.Exists(filePath) && !Directory.Exists(filePath)))
            return null;

        Guid iid = typeof(IShellItemImageFactory).GUID;
        int hr = SHCreateItemFromParsingName(filePath, 0, ref iid, out var factory);
        if (hr != 0 || factory is null) return null;

        nint hBitmap = 0;
        try
        {
            var sz = new SIZE { cx = size, cy = size };
            // 优先仅取真实缩略图（避免回退成通用白纸图标）
            hr = factory.GetImage(sz, SIIGBF_THUMBNAILONLY | SIIGBF_BIGGERSIZEOK, out hBitmap);
            if (hr != 0 || hBitmap == 0) return null;

            using var bmp = Image.FromHbitmap(hBitmap);
            // 过滤掉过小或极端长条无用图
            if (bmp.Width < 48 || bmp.Height < 48) return null;
            double ratio = (double)Math.Max(bmp.Width, bmp.Height) / Math.Min(bmp.Width, bmp.Height);
            if (ratio > 3.2) return null;

            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != 0) DeleteObject(hBitmap);
            Marshal.ReleaseComObject(factory);
        }
    }

    private const uint SIIGBF_BIGGERSIZEOK = 0x00000001;
    private const uint SIIGBF_THUMBNAILONLY = 0x00000008;

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx; public int cy; }

    [ComImport]
    [Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, uint flags, out nint phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath, nint pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint hObject);
}

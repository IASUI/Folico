using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Folico.Engine;

namespace Folico.App;

/// <summary>
/// 调用 Windows 原生系统图标选择器（shell32.dll PickIconDlg），支持从 shell32.dll / imageres.dll 等系统资源中选图标并高清无损转为 PNG-ICO。
/// </summary>
public static class NativeIconPickerService
{
    public static byte[]? PickSystemIconIco(nint ownerHwnd)
    {
        var pathBuf = new StringBuilder(Path.Combine(Environment.SystemDirectory, "imageres.dll"), 512);
        int iconIndex = 3; // 默认文件夹图标位置

        int res = PickIconDlg(ownerHwnd, pathBuf, pathBuf.Capacity, ref iconIndex);
        if (res == 0) return null;

        string chosenPath = Environment.ExpandEnvironmentVariables(pathBuf.ToString());
        if (!File.Exists(chosenPath)) return null;

        // 优先用 PrivateExtractIconsW 提取 256px 高清系统图标
        nint[] hIcons = new nint[1];
        uint[] ids = new uint[1];
        uint extracted = PrivateExtractIconsW(chosenPath, iconIndex, 256, 256, hIcons, ids, 1, 0);
        if (extracted > 0 && hIcons[0] != 0)
        {
            try
            {
                using var icon = Icon.FromHandle(hIcons[0]);
                using var bmp = icon.ToBitmap();
                return IcoCodec.ConvertBitmapToPngIco(bmp);
            }
            finally
            {
                DestroyIcon(hIcons[0]);
            }
        }

        // 回退：从 EXE/DLL 资源组直接提取
        var groups = IcoCodec.ExtractIconsFromExecutable(chosenPath, maxGroups: 300);
        if (iconIndex >= 0 && iconIndex < groups.Count)
        {
            return groups[iconIndex].OptimizedIco;
        }
        return null;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "#62")]
    private static extern int PickIconDlg(nint hwndOwner, StringBuilder lpstrFile, int nMaxFile, ref int lpdwIconIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIconsW(
        string szFileName, int nIconIndex, int cxIcon, int cyIcon,
        [Out] nint[] phicon, [Out] uint[] piconid, uint nIcons, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint hIcon);
}

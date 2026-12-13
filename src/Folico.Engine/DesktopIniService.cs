using System.Runtime.InteropServices;
using System.Text;

namespace Folico.Engine;

/// <summary>
/// 无损 desktop.ini 读写、残缺空文件自动清理与 Windows Shell 即时通知。
/// </summary>
public sealed class DesktopIniDocument
{
    private readonly List<string> _lines;

    private DesktopIniDocument(List<string> lines) => _lines = lines;

    public string? IconReference { get; private set; }
    public int IconIndex { get; private set; }
    public bool HasIconSettings => !string.IsNullOrWhiteSpace(IconReference);

    public bool IsEffectivelyEmpty
    {
        get
        {
            foreach (var raw in _lines)
            {
                var line = raw.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith(';') || line.StartsWith('#')) continue;
                if (line.Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase)) continue;
                return false;
            }
            return true;
        }
    }

    public static DesktopIniDocument Read(string iniPath)
    {
        if (!File.Exists(iniPath))
        {
            return new DesktopIniDocument([]);
        }

        string text;
        var bytes = File.ReadAllBytes(iniPath);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }
        else
        {
            text = Encoding.UTF8.GetString(bytes);
        }

        text = text.TrimStart('\uFEFF');
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        while (lines.Count > 0 && string.IsNullOrEmpty(lines[^1])) lines.RemoveAt(lines.Count - 1);

        var doc = new DesktopIniDocument(lines);
        doc.ParseIconInfo();
        return doc;
    }

    private void ParseIconInfo()
    {
        bool inShell = false;
        string? iconFile = null;
        int iconIndex = 0;

        foreach (var raw in _lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inShell = line.Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inShell) continue;

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var val = line[(eq + 1)..].Trim();

            if (key.Equals("IconResource", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(val))
            {
                int comma = val.LastIndexOf(',');
                if (comma > 0 && int.TryParse(val[(comma + 1)..].Trim(), out int idx))
                {
                    IconReference = val[..comma].Trim().Trim('"');
                    IconIndex = idx;
                }
                else
                {
                    IconReference = val.Trim('"');
                    IconIndex = 0;
                }
                return;
            }
            if (key.Equals("IconFile", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(val))
            {
                iconFile = val.Trim('"');
            }
            else if (key.Equals("IconIndex", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int idx2))
            {
                iconIndex = idx2;
            }
        }

        if (!string.IsNullOrEmpty(iconFile))
        {
            IconReference = iconFile;
            IconIndex = iconIndex;
        }
    }

    /// <summary>
    /// 无损更新 [.ShellClassInfo] 下的 IconResource，保留其余所有节与注释。
    /// 使用 UTF-16 LE BOM 编码以完美支持所有中日韩与特殊符号路径。
    /// </summary>
    public byte[] WithIcon(string iconReference, int iconIndex = 0)
    {
        var output = new List<string>();
        bool inShell = false;
        bool hasShellSection = false;
        bool wroteIcon = false;

        foreach (var raw in _lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                if (inShell && !wroteIcon)
                {
                    output.Add($"IconResource={iconReference},{iconIndex}");
                    wroteIcon = true;
                }
                inShell = line.Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase);
                if (inShell) hasShellSection = true;
                output.Add(raw);
                continue;
            }

            if (inShell)
            {
                int eq = line.IndexOf('=');
                if (eq > 0)
                {
                    var key = line[..eq].Trim();
                    if (key.Equals("IconResource", StringComparison.OrdinalIgnoreCase)
                        || key.Equals("IconFile", StringComparison.OrdinalIgnoreCase)
                        || key.Equals("IconIndex", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!wroteIcon)
                        {
                            output.Add($"IconResource={iconReference},{iconIndex}");
                            wroteIcon = true;
                        }
                        continue;
                    }
                }
            }

            output.Add(raw);
        }

        if (!hasShellSection)
        {
            if (output.Count > 0) output.Add("");
            output.Add("[.ShellClassInfo]");
            output.Add($"IconResource={iconReference},{iconIndex}");
        }
        else if (!wroteIcon)
        {
            output.Add($"IconResource={iconReference},{iconIndex}");
        }

        var content = string.Join("\r\n", output) + "\r\n";
        return Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(content)).ToArray();
    }

    public byte[]? WithoutIcon()
    {
        var output = new List<string>();
        bool inShell = false;

        foreach (var raw in _lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inShell = line.Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase);
                output.Add(raw);
                continue;
            }
            if (inShell)
            {
                int eq = line.IndexOf('=');
                if (eq > 0)
                {
                    var key = line[..eq].Trim();
                    if (key.Equals("IconResource", StringComparison.OrdinalIgnoreCase)
                        || key.Equals("IconFile", StringComparison.OrdinalIgnoreCase)
                        || key.Equals("IconIndex", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }
            }
            output.Add(raw);
        }

        var cleaned = new DesktopIniDocument(output);
        if (cleaned.IsEffectivelyEmpty) return null;

        var content = string.Join("\r\n", output) + "\r\n";
        return Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(content)).ToArray();
    }

    public static void NotifyShellFolderChanged(string folderPath)
    {
        try
        {
            SHChangeNotify(SHCNE_ATTRIBUTES, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, folderPath, 0);
            SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, folderPath, 0);
            var parent = Path.GetDirectoryName(folderPath.TrimEnd('\\', '/'));
            if (!string.IsNullOrEmpty(parent))
            {
                SHChangeNotify(SHCNE_UPDATEDIR, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, parent, 0);
            }
        }
        catch { }
    }

    private const uint SHCNE_ATTRIBUTES = 0x00000800;
    private const uint SHCNE_UPDATEDIR = 0x00001000;
    private const uint SHCNE_UPDATEITEM = 0x00002000;
    private const uint SHCNF_PATHW = 0x0005;
    private const uint SHCNF_FLUSHNOWAIT = 0x2000;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, string dwItem1, nint dwItem2);
}

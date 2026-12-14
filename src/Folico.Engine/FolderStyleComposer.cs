using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Folico.Engine;

public enum FolderShellStyle
{
    FluentGlass,   // 0. Win11 磨砂云母
    ClassicSoft,   // 1. 柔和极简圆角
    MacSleek,      // 2. 亚克力玻璃口袋
    DarkNeon,      // 3. 暗黑极光黑曜石
    VerticalCase,  // 4. 立式极简封面盒
    CrystalFrame,  // 5. 透明水晶画框
    DualToneTab,   // 6. 双层索引标签夹
    FlatBorder     // 7. 极简双线框
}

public enum FolderPeekLayout
{
    CategoryOnly,  // 纯分类预设文件夹
    Grid4,         // 四宫格视窗（按实际数量自适应 1~4 张，绝不重复填坑）
    Hero1,         // 单图大封面探出
    Fan2,          // 双卡扇形展开（仅 1 张时自动退化为单图）
    Stack3         // 三联卡片堆叠（按实际 1~3 张绘制，绝不重复）
}

public enum BadgeBackdropStyle
{
    None,          // 无底图（纯透明悬浮 Fluent 2 彩色图标）
    FrostedCircle, // 磨砂圆章
    SolidRounded,  // 纯色圆角方章
    GlossMedallion,// 渐变高光徽章
    CustomImage    // 自定义底图 PNG
}

public sealed record FolderStyleConfig(
    FolderShellStyle ShellStyle = FolderShellStyle.FluentGlass,
    FolderPeekLayout Layout = FolderPeekLayout.Grid4,
    string PrimaryColorHex = "#38BDF8",
    string SecondaryColorHex = "#1D4ED8",
    string BadgeKey = "none",
    string? CustomFramePngPath = null,
    string? CustomBadgeImagePath = null,
    BadgeBackdropStyle BadgeBackdrop = BadgeBackdropStyle.None,
    string BadgeBackdropColorHex = "#1E293B",
    string? CustomBadgeBackdropPath = null,
    bool DrawOpaqueThumbBorder = false
);

public sealed record FolderCategoryPreset(
    string Id,
    string Name,
    string Description,
    FolderStyleConfig Style
);

/// <summary>
/// 「文件夹样式工坊」现代 Windows 11 Fluent Design 2 分层渲染引擎 v3：
/// - 嵌入 8 款严格正视图 Fluent Design 2 文件夹外壳与 10 枚 Fluent Design 2 彩色图标；
/// - 保留玻璃高光与立体阴影的实时双色渐变着色；
/// - 透视模式采用「后盖完整外壳 → 75% 大视野缩略图探出 → 低位半透明磨砂前盖（仅遮底端 ~28%）→ 彩色角标」4 层真实夹层合成；
/// - 智能透明图检测（绝不加丑框）+ 绝不重复填坑 + 内置 8 张多样示例图。
/// </summary>
public static class FolderStyleComposer
{
    private static readonly ConcurrentDictionary<string, byte[]?> EmbeddedAssetCache = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<FolderCategoryPreset> BuiltInCategoryPresets { get; } =
    [
        new("cat-game",  "游戏库",   "幻影紫 · 游戏手柄", new(FolderShellStyle.FluentGlass,  FolderPeekLayout.CategoryOnly, "#A78BFA", "#5B21B6", "game",  BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-video", "影视动画", "琥珀金 · 电影场记", new(FolderShellStyle.ClassicSoft,  FolderPeekLayout.CategoryOnly, "#FBBF24", "#C2410C", "video", BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-photo", "图片相册", "翡翠绿 · 风景画框", new(FolderShellStyle.MacSleek,     FolderPeekLayout.CategoryOnly, "#34D399", "#047857", "photo", BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-music", "无损音乐", "绯樱红 · 渐变音符", new(FolderShellStyle.FluentGlass,  FolderPeekLayout.CategoryOnly, "#FB7185", "#BE123C", "music", BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-tools", "装机工具", "宝石蓝 · 齿轮扳手", new(FolderShellStyle.DualToneTab,  FolderPeekLayout.CategoryOnly, "#60A5FA", "#1D4ED8", "tools", BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-code",  "代码工程", "暗黑青 · 代码终端", new(FolderShellStyle.DarkNeon,     FolderPeekLayout.CategoryOnly, "#22D3EE", "#0E7490", "code",  BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-star",  "精选收藏", "立式盒 · 鎏金星标", new(FolderShellStyle.VerticalCase, FolderPeekLayout.CategoryOnly, "#FCD34D", "#B45309", "star",  BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-docs",  "归档资料", "曜石灰 · 书签文档", new(FolderShellStyle.FlatBorder,   FolderPeekLayout.CategoryOnly, "#94A3B8", "#334155", "docs",  BadgeBackdrop: BadgeBackdropStyle.None)),
    ];

    private static readonly Lazy<List<HarvestedThumb>> DemoThumbs = new(CreateDemoThumbnails);

    public static IReadOnlyList<HarvestedThumb> GetDemoThumbnails() => DemoThumbs.Value;

    public static byte[]? GetBuiltInBadgePng(string badgeKey)
    {
        if (string.IsNullOrWhiteSpace(badgeKey) || badgeKey.Equals("none", StringComparison.OrdinalIgnoreCase))
            return null;
        return LoadEmbeddedAsset($"Assets.Badges.{badgeKey.ToLowerInvariant()}.png");
    }

    public static byte[] ComposePreviewPng(FolderStyleConfig style, IReadOnlyList<byte[]>? thumbnails = null, bool useDemoIfEmpty = true)
    {
        var effective = (thumbnails is { Count: > 0 })
            ? thumbnails
            : (useDemoIfEmpty && style.Layout != FolderPeekLayout.CategoryOnly
                ? DemoThumbs.Value.Take(4).Select(t => t.PngBytes).ToList()
                : []);
        using var bmp = Render256(style, effective);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    public static byte[] ComposeIco(FolderStyleConfig style, IReadOnlyList<byte[]>? thumbnails = null)
    {
        using var bmp = Render256(style, thumbnails ?? []);
        return IcoCodec.ConvertBitmapToPngIco(bmp);
    }

    private static string GetShellAssetFileName(FolderShellStyle shell) => shell switch
    {
        FolderShellStyle.ClassicSoft  => "classic_soft.png",
        FolderShellStyle.MacSleek     => "mac_sleek.png",
        FolderShellStyle.DarkNeon     => "dark_neon.png",
        FolderShellStyle.VerticalCase => "vertical_case.png",
        FolderShellStyle.CrystalFrame => "crystal_frame.png",
        FolderShellStyle.DualToneTab  => "dual_tone_tab.png",
        FolderShellStyle.FlatBorder   => "flat_border.png",
        _                             => "fluent_glass.png",
    };

    private static byte[]? LoadEmbeddedAsset(string suffix)
    {
        return EmbeddedAssetCache.GetOrAdd(suffix, key =>
        {
            var asm = Assembly.GetExecutingAssembly();
            var match = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(key, StringComparison.OrdinalIgnoreCase));
            if (match is null) return null;
            using var s = asm.GetManifestResourceStream(match);
            if (s is null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        });
    }

    private static Bitmap? LoadTintedShell(FolderShellStyle shell, Color primary, Color secondary)
    {
        var raw = LoadEmbeddedAsset($"Assets.Shells.{GetShellAssetFileName(shell)}");
        if (raw is null) return null;

        using var ms = new MemoryStream(raw);
        using var src = new Bitmap(ms);
        var dst = new Bitmap(256, 256, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, new Rectangle(0, 0, 256, 256));
        }

        // 保留 Fluent 2 玻璃高光与层次的实时双色渐变着色
        var bd = dst.LockBits(new Rectangle(0, 0, 256, 256), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        byte[] buf = new byte[256 * 256 * 4];
        Marshal.Copy(bd.Scan0, buf, 0, buf.Length);

        bool isDarkShell = shell == FolderShellStyle.DarkNeon;
        bool isOutlineShell = shell == FolderShellStyle.FlatBorder;

        for (int y = 0; y < 256; y++)
        {
            float ty = y / 255f;
            for (int x = 0; x < 256; x++)
            {
                int o = (y * 256 + x) * 4;
                byte a = buf[o + 3];
                if (a == 0) continue;

                float tx = x / 255f;
                float grad = Math.Clamp(tx * 0.45f + ty * 0.55f, 0f, 1f);
                float tr = primary.R + (secondary.R - primary.R) * grad;
                float tg = primary.G + (secondary.G - primary.G) * grad;
                float tb = primary.B + (secondary.B - primary.B) * grad;

                float lum = (buf[o + 2] * 0.299f + buf[o + 1] * 0.587f + buf[o] * 0.114f) / 255f;

                if (isDarkShell)
                {
                    // 暗黑黑曜石壳：保持深邃炭黑机身，仅给边缘高光/折耳微光染上主色
                    if (lum > 0.34f)
                    {
                        float k = Math.Clamp((lum - 0.34f) / 0.45f, 0f, 1f);
                        buf[o + 2] = (byte)Math.Clamp(buf[o + 2] * (1f - k * 0.85f) + primary.R * (k * 1.15f), 0, 255);
                        buf[o + 1] = (byte)Math.Clamp(buf[o + 1] * (1f - k * 0.85f) + primary.G * (k * 1.15f), 0, 255);
                        buf[o]     = (byte)Math.Clamp(buf[o]     * (1f - k * 0.85f) + primary.B * (k * 1.15f), 0, 255);
                    }
                    else
                    {
                        // 给深色机身叠一层极克制的 12% 氛围色光
                        buf[o + 2] = (byte)Math.Clamp(buf[o + 2] * 0.88f + tr * 0.14f, 0, 255);
                        buf[o + 1] = (byte)Math.Clamp(buf[o + 1] * 0.88f + tg * 0.14f, 0, 255);
                        buf[o]     = (byte)Math.Clamp(buf[o]     * 0.88f + tb * 0.14f, 0, 255);
                    }
                }
                else if (isOutlineShell)
                {
                    // 极简双线框：深灰线条染饱和主色，浅色玻璃内填充染轻盈淡色
                    if (lum < 0.78f)
                    {
                        float k = Math.Clamp((0.78f - lum) / 0.30f, 0.4f, 1f);
                        buf[o + 2] = (byte)Math.Clamp(tr * (0.72f + 0.35f * k), 0, 255);
                        buf[o + 1] = (byte)Math.Clamp(tg * (0.72f + 0.35f * k), 0, 255);
                        buf[o]     = (byte)Math.Clamp(tb * (0.72f + 0.35f * k), 0, 255);
                    }
                    else
                    {
                        // 极轻盈的半透明主色洗底
                        buf[o + 2] = (byte)Math.Clamp(255 * 0.72f + tr * 0.28f, 0, 255);
                        buf[o + 1] = (byte)Math.Clamp(255 * 0.72f + tg * 0.28f, 0, 255);
                        buf[o]     = (byte)Math.Clamp(255 * 0.72f + tb * 0.28f, 0, 255);
                    }
                }
                else
                {
                    // 现代 Fluent 2 亮色/磨砂玻璃壳：保留阴影层次与白色斜向高光
                    // lum ∈ [0.55..0.96] -> 映射到舒适的明暗曲线，同时在 lum > 0.88 处保留清透白色高光
                    float shade = Math.Clamp((lum - 0.40f) / 0.55f, 0.32f, 1.08f);
                    float spec = lum > 0.87f ? Math.Clamp((lum - 0.87f) / 0.12f, 0f, 0.42f) : 0f;

                    float r = tr * shade * (1f - spec) + 255f * spec;
                    float gCol = tg * shade * (1f - spec) + 255f * spec;
                    float b = tb * shade * (1f - spec) + 255f * spec;

                    buf[o + 2] = (byte)Math.Clamp(r, 0, 255);
                    buf[o + 1] = (byte)Math.Clamp(gCol, 0, 255);
                    buf[o]     = (byte)Math.Clamp(b, 0, 255);
                }
            }
        }

        Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
        dst.UnlockBits(bd);
        return dst;
    }

    private static Bitmap Render256(FolderStyleConfig style, IReadOnlyList<byte[]> thumbnails)
    {
        var bmp = new Bitmap(256, 256, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.Clear(Color.Transparent);

        var primary = ParseHex(style.PrimaryColorHex, Color.FromArgb(56, 189, 248));
        var secondary = ParseHex(style.SecondaryColorHex, Color.FromArgb(29, 78, 216));

        var loadedThumbs = new List<Bitmap>();
        using var tintedShell = LoadTintedShell(style.ShellStyle, primary, secondary);

        try
        {
            foreach (var raw in thumbnails.Take(4))
            {
                try
                {
                    using var ms = new MemoryStream(raw);
                    loadedThumbs.Add(new Bitmap(ms));
                }
                catch { }
            }

            bool isVertical = style.ShellStyle == FolderShellStyle.VerticalCase;
            bool isCrystal = style.ShellStyle == FolderShellStyle.CrystalFrame;
            bool hasCustomBadge = !string.IsNullOrWhiteSpace(style.CustomBadgeImagePath) && File.Exists(style.CustomBadgeImagePath);
            bool hasBadge = hasCustomBadge || !string.Equals(style.BadgeKey, "none", StringComparison.OrdinalIgnoreCase);

            // 0. 极柔和现代阴影
            DrawSoftShadow(g, isVertical ? new RectangleF(46, 232, 164, 16) : new RectangleF(20, 224, 216, 18));

            if (style.Layout == FolderPeekLayout.CategoryOnly || loadedThumbs.Count == 0)
            {
                // 纯分类预设模式：完整展示 Fluent 2 现代正视图外壳 + 居中彩色 Fluent 2 图标
                if (tintedShell is not null)
                {
                    g.DrawImage(tintedShell, new Rectangle(0, 0, 256, 256));
                }
                if (hasBadge)
                {
                    var box = isVertical ? new RectangleF(78, 76, 100, 100) : new RectangleF(76, 86, 104, 104);
                    DrawStyledBadge(g, style, primary, box, isCorner: false);
                }
            }
            else
            {
                // 透视缩略图 4 层真实合成：
                // 第 1 层：后盖完整 Fluent 2 外壳（略微下沉 8px，为上方探出的缩略图留足大视野！）
                if (tintedShell is not null)
                {
                    g.DrawImage(tintedShell, new Rectangle(0, isVertical || isCrystal ? 0 : 8, 256, 256));
                }

                // 第 2 层：大视野缩略图夹层（透明图去框，绝不重复填坑）
                DrawAdaptivePeekThumbnails(g, style, loadedThumbs);

                // 第 3 层：低位半透明磨砂前盖（仅轻盖底端 ~28% 高度，露出 ~75% 超大缩略图视野！）
                if (tintedShell is not null && !isVertical && !isCrystal)
                {
                    DrawLowFrostedFrontLip(g, tintedShell, primary, style.Layout == FolderPeekLayout.Grid4 ? 186 : 172);
                }

                // 第 4 层：右下角 Fluent 2 彩色角标
                if (hasBadge)
                {
                    DrawStyledBadge(g, style, primary, new RectangleF(172, 170, 74, 74), isCorner: true);
                }
            }

            if (!string.IsNullOrWhiteSpace(style.CustomFramePngPath) && File.Exists(style.CustomFramePngPath))
            {
                try
                {
                    using var frameBmp = new Bitmap(style.CustomFramePngPath);
                    g.DrawImage(frameBmp, new Rectangle(0, 0, 256, 256));
                }
                catch { }
            }
        }
        finally
        {
            foreach (var tb in loadedThumbs) tb.Dispose();
        }

        return bmp;
    }

    /// <summary>
    /// 从 Fluent 2 外壳底端截取「低位半透明磨砂前盖」，加上柔和渐变边缘与顶部高光玻璃线，
    /// 让缩略图真正被「夹」在文件夹口袋里，同时露出高达 75% 的大视野缩略图！
    /// </summary>
    private static void DrawLowFrostedFrontLip(Graphics g, Bitmap tintedShell, Color primary, int lipTopY)
    {
        int lipHeight = Math.Max(40, 256 - lipTopY);
        using var lipBmp = new Bitmap(256, 256, PixelFormat.Format32bppArgb);
        using (var lg = Graphics.FromImage(lipBmp))
        {
            lg.DrawImage(tintedShell, new Rectangle(0, 8, 256, 256));
        }

        var bd = lipBmp.LockBits(new Rectangle(0, 0, 256, 256), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        byte[] buf = new byte[256 * 256 * 4];
        Marshal.Copy(bd.Scan0, buf, 0, buf.Length);

        for (int y = 0; y < 256; y++)
        {
            float alphaFactor;
            if (y < lipTopY) alphaFactor = 0f;
            else if (y < lipTopY + 12) alphaFactor = ((y - lipTopY) / 12f) * 0.78f; // 顶部 12px 丝滑羽化过渡
            else alphaFactor = 0.78f; // 半透明磨砂感，底层缩略图底端微透

            for (int x = 0; x < 256; x++)
            {
                int o = (y * 256 + x) * 4;
                buf[o + 3] = (byte)(buf[o + 3] * alphaFactor);
            }
        }
        Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
        lipBmp.UnlockBits(bd);

        g.DrawImage(lipBmp, new Rectangle(0, 0, 256, 256));

        // 顶部一条极细腻的磨砂玻璃高光唇线
        using var rimPen = new Pen(Color.FromArgb(145, 255, 255, 255), 1.6f);
        g.DrawLine(rimPen, 26, lipTopY + 2, 230, lipTopY + 2);
        using var glowBrush = new LinearGradientBrush(
            new RectangleF(24, lipTopY, 208, Math.Min(26, lipHeight)),
            Color.FromArgb(46, 255, 255, 255),
            Color.FromArgb(0, primary),
            LinearGradientMode.Vertical);
        g.FillRectangle(glowBrush, 24, lipTopY + 2, 208, Math.Min(24, lipHeight));
    }

    private static void DrawAdaptivePeekThumbnails(Graphics g, FolderStyleConfig style, List<Bitmap> thumbs)
    {
        int n = thumbs.Count;
        bool border = style.DrawOpaqueThumbBorder;
        bool isVertical = style.ShellStyle == FolderShellStyle.VerticalCase;
        bool isCrystal = style.ShellStyle == FolderShellStyle.CrystalFrame;

        if (isVertical)
        {
            if (n == 1 || style.Layout == FolderPeekLayout.Hero1)
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(56, 30, 146, 194), 12, border);
            else
            {
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(56, 28, 146, 94), 10, border);
                DrawSmartThumbnail(g, thumbs[1], new RectangleF(56, 130, 146, 94), 10, border);
            }
            return;
        }

        if (isCrystal)
        {
            if (n == 1 || style.Layout == FolderPeekLayout.Hero1)
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(46, 46, 164, 164), 14, border);
            else if (n == 2)
            {
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(46, 52, 78, 152), 12, border);
                DrawSmartThumbnail(g, thumbs[1], new RectangleF(132, 52, 78, 152), 12, border);
            }
            else
            {
                DrawGridCells(g, thumbs, new RectangleF(46, 46, 164, 164), border);
            }
            return;
        }

        // 标准宽比例 Fluent 2 文件夹：大视野探出（顶部直达 y=14，底部被 y=172~186 低位磨砂前盖轻夹！）
        if (style.Layout == FolderPeekLayout.Hero1 || n == 1)
        {
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(32, 14, 192, 188), 16, border, withDropShadow: true);
            return;
        }

        if (style.Layout == FolderPeekLayout.Fan2 || (style.Layout == FolderPeekLayout.Stack3 && n == 2))
        {
            DrawRotatedSmartThumbnail(g, thumbs[0], new RectangleF(24, 18, 136, 168), -8.5f, 14, border);
            DrawRotatedSmartThumbnail(g, thumbs[1], new RectangleF(96, 18, 136, 168), 8.5f, 14, border);
            return;
        }

        if (style.Layout == FolderPeekLayout.Stack3)
        {
            DrawSmartThumbnail(g, thumbs[2], new RectangleF(56, 10, 144, 146), 14, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[1], new RectangleF(40, 26, 176, 158), 16, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(26, 44, 204, 158), 16, border, withDropShadow: true);
            return;
        }

        // Grid4：按 2 / 3 / 4 张大视野自适应排版，绝不留空黑块或重复填坑
        DrawGridCells(g, thumbs, new RectangleF(26, 26, 204, 174), border);
    }

    private static void DrawGridCells(Graphics g, List<Bitmap> thumbs, RectangleF area, bool border)
    {
        float gap = 8;
        int n = thumbs.Count;
        if (n == 2)
        {
            float w = (area.Width - gap) / 2f;
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(area.X, area.Y, w, area.Height), 12, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[1], new RectangleF(area.X + w + gap, area.Y, w, area.Height), 12, border, withDropShadow: true);
        }
        else if (n == 3)
        {
            float w = (area.Width - gap) / 2f;
            float h = (area.Height - gap) / 2f;
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(area.X, area.Y, w, area.Height), 12, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[1], new RectangleF(area.X + w + gap, area.Y, w, h), 10, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[2], new RectangleF(area.X + w + gap, area.Y + h + gap, w, h), 10, border, withDropShadow: true);
        }
        else
        {
            float w = (area.Width - gap) / 2f;
            float h = (area.Height - gap) / 2f;
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(area.X, area.Y, w, h), 10, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[1], new RectangleF(area.X + w + gap, area.Y, w, h), 10, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[2], new RectangleF(area.X, area.Y + h + gap, w, h), 10, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[3], new RectangleF(area.X + w + gap, area.Y + h + gap, w, h), 10, border, withDropShadow: true);
        }
    }

    private static bool HasTransparentBackground(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        if (w < 4 || h < 4) return false;
        int transparentCount = 0;
        int samples = 0;
        int stepX = Math.Max(1, w / 8);
        int stepY = Math.Max(1, h / 8);
        for (int x = 0; x < w; x += stepX)
        {
            if (bmp.GetPixel(x, 0).A < 200) transparentCount++;
            if (bmp.GetPixel(x, h - 1).A < 200) transparentCount++;
            samples += 2;
        }
        for (int y = 0; y < h; y += stepY)
        {
            if (bmp.GetPixel(0, y).A < 200) transparentCount++;
            if (bmp.GetPixel(w - 1, y).A < 200) transparentCount++;
            samples += 2;
        }
        return samples > 0 && (double)transparentCount / samples >= 0.25;
    }

    private static void DrawSmartThumbnail(Graphics g, Bitmap thumb, RectangleF target, float radius, bool drawOpaqueBorder, bool withDropShadow = false)
    {
        bool isTransparent = HasTransparentBackground(thumb);
        if (isTransparent)
        {
            // 透明图标/PNG：保持原比例居中完整浮空绘制，绝不加矩形白框！
            float scale = Math.Min(target.Width / thumb.Width, target.Height / thumb.Height);
            float dw = thumb.Width * scale;
            float dh = thumb.Height * scale;
            float dx = target.X + (target.Width - dw) / 2f;
            float dy = target.Y + (target.Height - dh) / 2f;
            g.DrawImage(thumb, new RectangleF(dx, dy, dw, dh));
            return;
        }

        if (withDropShadow)
        {
            using var sp = CreateRoundedRect(new RectangleF(target.X + 2, target.Y + 4, target.Width, target.Height), radius);
            using var sb = new SolidBrush(Color.FromArgb(52, 0, 0, 0));
            g.FillPath(sb, sp);
        }

        using var clip = CreateRoundedRect(target, radius);
        var state = g.Save();
        g.SetClip(clip, CombineMode.Intersect);
        DrawCover(g, thumb, target);
        g.Restore(state);

        if (drawOpaqueBorder)
        {
            using var borderPen = new Pen(Color.FromArgb(140, 255, 255, 255), 1.4f);
            g.DrawPath(borderPen, clip);
        }
    }

    private static void DrawRotatedSmartThumbnail(Graphics g, Bitmap thumb, RectangleF target, float angleDeg, float radius, bool drawOpaqueBorder)
    {
        var state = g.Save();
        float cx = target.X + target.Width / 2f;
        float cy = target.Y + target.Height / 2f;
        g.TranslateTransform(cx, cy);
        g.RotateTransform(angleDeg);
        g.TranslateTransform(-cx, -cy);
        DrawSmartThumbnail(g, thumb, target, radius, drawOpaqueBorder, withDropShadow: true);
        g.Restore(state);
    }

    // ==================== Fluent 2 彩色角标 + 5 种底图 ====================
    private static void DrawStyledBadge(Graphics g, FolderStyleConfig style, Color folderPrimary, RectangleF box, bool isCorner)
    {
        // 1. 角标底图（默认 None = 纯悬浮无底图！）
        DrawBadgeBackdrop(g, style, folderPrimary, box);

        float inset = style.BadgeBackdrop == BadgeBackdropStyle.None ? 2f : box.Width * 0.14f;
        var iconBox = new RectangleF(box.X + inset, box.Y + inset, box.Width - inset * 2f, box.Height - inset * 2f);

        // 2. 自定义角标图片优先
        if (!string.IsNullOrWhiteSpace(style.CustomBadgeImagePath) && File.Exists(style.CustomBadgeImagePath))
        {
            try
            {
                using var img = new Bitmap(style.CustomBadgeImagePath);
                DrawContained(g, img, iconBox);
                return;
            }
            catch { }
        }

        // 3. 嵌入式 Fluent Design 2 彩色图标 PNG
        var badgeBytes = GetBuiltInBadgePng(style.BadgeKey);
        if (badgeBytes is not null)
        {
            try
            {
                using var ms = new MemoryStream(badgeBytes);
                using var img = new Bitmap(ms);
                DrawContained(g, img, iconBox);
                return;
            }
            catch { }
        }
    }

    private static void DrawBadgeBackdrop(Graphics g, FolderStyleConfig style, Color folderPrimary, RectangleF box)
    {
        if (style.BadgeBackdrop == BadgeBackdropStyle.None) return;

        var bgCol = ParseHex(style.BadgeBackdropColorHex, Color.FromArgb(30, 41, 59));

        if (style.BadgeBackdrop == BadgeBackdropStyle.CustomImage &&
            !string.IsNullOrWhiteSpace(style.CustomBadgeBackdropPath) &&
            File.Exists(style.CustomBadgeBackdropPath))
        {
            try
            {
                using var bgImg = new Bitmap(style.CustomBadgeBackdropPath);
                DrawContained(g, bgImg, box);
                return;
            }
            catch { }
        }

        if (style.BadgeBackdrop == BadgeBackdropStyle.FrostedCircle)
        {
            using var sh = new SolidBrush(Color.FromArgb(55, 0, 0, 0));
            g.FillEllipse(sh, box.X + 2, box.Y + 4, box.Width, box.Height);
            using var br = new LinearGradientBrush(box, Color.FromArgb(220, 255, 255, 255), Color.FromArgb(180, 226, 232, 240), LinearGradientMode.ForwardDiagonal);
            g.FillEllipse(br, box);
            using var pen = new Pen(Color.FromArgb(220, 255, 255, 255), 1.8f);
            g.DrawEllipse(pen, box);
        }
        else if (style.BadgeBackdrop == BadgeBackdropStyle.SolidRounded)
        {
            using var path = CreateRoundedRect(box, box.Width * 0.28f);
            using var sh = new SolidBrush(Color.FromArgb(65, 0, 0, 0));
            using var shPath = CreateRoundedRect(new RectangleF(box.X + 2, box.Y + 4, box.Width, box.Height), box.Width * 0.28f);
            g.FillPath(sh, shPath);
            using var br = new SolidBrush(Color.FromArgb(238, bgCol));
            g.FillPath(br, path);
            using var pen = new Pen(Color.FromArgb(100, 255, 255, 255), 1.5f);
            g.DrawPath(pen, path);
        }
        else if (style.BadgeBackdrop == BadgeBackdropStyle.GlossMedallion)
        {
            using var sh = new SolidBrush(Color.FromArgb(70, 0, 0, 0));
            g.FillEllipse(sh, box.X + 2, box.Y + 4, box.Width, box.Height);
            using var br = new LinearGradientBrush(box, Lighten(bgCol, 0.24f), Darken(bgCol, 0.20f), LinearGradientMode.ForwardDiagonal);
            g.FillEllipse(br, box);
            using var pen = new Pen(Color.FromArgb(190, folderPrimary), 2.2f);
            g.DrawEllipse(pen, box);
        }
    }

    private static void DrawContained(Graphics g, Bitmap img, RectangleF box)
    {
        float scale = Math.Min(box.Width / img.Width, box.Height / img.Height);
        float dw = img.Width * scale, dh = img.Height * scale;
        float dx = box.X + (box.Width - dw) / 2f;
        float dy = box.Y + (box.Height - dh) / 2f;
        g.DrawImage(img, new RectangleF(dx, dy, dw, dh));
    }

    private static void DrawCover(Graphics g, Bitmap img, RectangleF target)
    {
        float srcRatio = (float)img.Width / img.Height;
        float dstRatio = target.Width / target.Height;
        RectangleF srcRect = srcRatio > dstRatio
            ? new RectangleF((img.Width - img.Height * dstRatio) / 2f, 0, img.Height * dstRatio, img.Height)
            : new RectangleF(0, (img.Height - img.Width / dstRatio) / 2f, img.Width, img.Width / dstRatio);
        g.DrawImage(img, target, srcRect, GraphicsUnit.Pixel);
    }

    private static void DrawSoftShadow(Graphics g, RectangleF bounds)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(bounds);
        using var pgb = new PathGradientBrush(path)
        {
            CenterColor = Color.FromArgb(65, 0, 0, 0),
            SurroundColors = [Color.FromArgb(0, 0, 0, 0)]
        };
        g.FillPath(pgb, path);
    }

    private static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ==================== 8 张多样化内置示例素材 ====================
    private static List<HarvestedThumb> CreateDemoThumbnails()
    {
        (string Name, Color A, Color B, string Kind)[] specs =
        [
            ("示例 · 霓虹都市", Color.FromArgb(99, 102, 241),  Color.FromArgb(236, 72, 153),  "city"),
            ("示例 · 极光雪山", Color.FromArgb(14, 165, 233),  Color.FromArgb(16, 185, 129),  "mountain"),
            ("示例 · 落日海浪", Color.FromArgb(249, 115, 22),  Color.FromArgb(239, 68, 68),   "sunset"),
            ("示例 · 星空梦境", Color.FromArgb(139, 92, 246),  Color.FromArgb(30, 27, 75),    "galaxy"),
            ("示例 · 透明星徽", Color.FromArgb(251, 191, 36),  Color.FromArgb(245, 158, 11),  "transparent_star"),
            ("示例 · 赛博水晶", Color.FromArgb(6, 182, 212),   Color.FromArgb(59, 130, 246),  "crystal"),
            ("示例 · 透明音符", Color.FromArgb(244, 114, 182), Color.FromArgb(190, 24, 93),   "transparent_note"),
            ("示例 · 翡翠森林", Color.FromArgb(34, 197, 94),   Color.FromArgb(21, 128, 61),   "forest"),
        ];

        var list = new List<HarvestedThumb>(specs.Length);
        foreach (var (name, a, b, kind) in specs)
        {
            using var bmp = new Bitmap(128, 128, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                if (kind == "transparent_star")
                {
                    g.Clear(Color.Transparent);
                    var pts = new PointF[10];
                    for (int i = 0; i < 10; i++)
                    {
                        double ang = -Math.PI / 2 + i * Math.PI / 5;
                        float rad = (i % 2 == 0) ? 50f : 22f;
                        pts[i] = new PointF(64 + (float)(Math.Cos(ang) * rad), 64 + (float)(Math.Sin(ang) * rad));
                    }
                    using var sb = new LinearGradientBrush(new Rectangle(12, 12, 104, 104), a, b, LinearGradientMode.ForwardDiagonal);
                    g.FillPolygon(sb, pts);
                }
                else if (kind == "transparent_note")
                {
                    g.Clear(Color.Transparent);
                    using var nb = new LinearGradientBrush(new Rectangle(16, 16, 96, 96), a, b, LinearGradientMode.ForwardDiagonal);
                    g.FillEllipse(nb, 24, 72, 34, 28);
                    g.FillEllipse(nb, 68, 62, 34, 28);
                    using var np = new Pen(nb, 10f);
                    g.DrawLine(np, 54, 84, 54, 26);
                    g.DrawLine(np, 98, 74, 98, 18);
                    g.DrawLine(np, 50, 28, 102, 18);
                }
                else
                {
                    using var bg = new LinearGradientBrush(new Rectangle(0, 0, 128, 128), a, b, LinearGradientMode.ForwardDiagonal);
                    g.FillRectangle(bg, 0, 0, 128, 128);
                    using var accent = new SolidBrush(Color.FromArgb(95, 255, 255, 255));
                    g.FillEllipse(accent, 18, 16, 44, 44);
                    using var dark = new SolidBrush(Color.FromArgb(65, 15, 23, 42));
                    g.FillPolygon(dark, [new PointF(0, 128), new PointF(46, 62), new PointF(92, 128)]);
                    g.FillPolygon(dark, [new PointF(54, 128), new PointF(96, 48), new PointF(128, 128)]);
                }
            }
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            list.Add(new HarvestedThumb("", name, ms.ToArray()));
        }
        return list;
    }

    private static Color ParseHex(string hex, Color fallback)
    {
        try
        {
            var h = hex.Trim().TrimStart('#');
            if (h.Length == 6)
            {
                return Color.FromArgb(255,
                    Convert.ToInt32(h[..2], 16),
                    Convert.ToInt32(h[2..4], 16),
                    Convert.ToInt32(h[4..6], 16));
            }
        }
        catch { }
        return fallback;
    }

    private static Color Lighten(Color c, float amount) =>
        Color.FromArgb(c.A, (int)(c.R + (255 - c.R) * amount), (int)(c.G + (255 - c.G) * amount), (int)(c.B + (255 - c.B) * amount));

    private static Color Darken(Color c, float amount) =>
        Color.FromArgb(c.A, (int)(c.R * (1 - amount)), (int)(c.G * (1 - amount)), (int)(c.B * (1 - amount)));
}

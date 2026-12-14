using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Folico.Engine;

public enum FolderShellStyle
{
    FluentGlass,   // 0. Win11 磨砂云母
    ClassicSoft,   // 1. 经典立体柔光
    MacSleek,      // 2. Mac 极简流线
    DarkNeon,      // 3. 暗黑赛博霓虹
    VerticalCase,  // 4. 立式收藏盒
    CrystalFrame,  // 5. 通透玻璃画框
    DualToneTab,   // 6. 撞色索引标签夹
    FlatBorder     // 7. 极简扁平细描边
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
    None,          // 无底图（纯透明悬浮彩色图标）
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
/// 「文件夹样式工坊」高质感渲染引擎 v2：
/// - 8 种真正差异化的文件夹造型（磨砂云母 / 经典立体 / Mac 流线 / 暗黑霓虹 / 立式收藏盒 / 通透玻璃框 / 撞色标签夹 / 极简扁平）；
/// - 彩色渐变矢量角标 + 5 种角标底图（含「无底图」与「自定义底图 PNG」）；
/// - 智能透明图检测：透明图标绝不加矩形丑框、绝不硬裁切，干净浮空；
/// - 绝不重复填充缩略图：有几张画几张，自动按数量优雅排版；
/// - 内置 8 张多样化示例图供预览。
/// </summary>
public static class FolderStyleComposer
{
    public static IReadOnlyList<FolderCategoryPreset> BuiltInCategoryPresets { get; } =
    [
        new("cat-game",  "游戏库",   "幻影紫 · 彩色手柄", new(FolderShellStyle.FluentGlass,  FolderPeekLayout.CategoryOnly, "#A78BFA", "#5B21B6", "game",  BadgeBackdrop: BadgeBackdropStyle.FrostedCircle)),
        new("cat-video", "影视动画", "琥珀金 · 彩色胶片", new(FolderShellStyle.ClassicSoft,  FolderPeekLayout.CategoryOnly, "#FBBF24", "#C2410C", "video", BadgeBackdrop: BadgeBackdropStyle.FrostedCircle)),
        new("cat-photo", "图片相册", "翡翠绿 · 彩色画框", new(FolderShellStyle.MacSleek,     FolderPeekLayout.CategoryOnly, "#34D399", "#047857", "photo", BadgeBackdrop: BadgeBackdropStyle.FrostedCircle)),
        new("cat-music", "无损音乐", "绯樱红 · 彩色音符", new(FolderShellStyle.FluentGlass,  FolderPeekLayout.CategoryOnly, "#FB7185", "#BE123C", "music", BadgeBackdrop: BadgeBackdropStyle.FrostedCircle)),
        new("cat-tools", "装机工具", "宝石蓝 · 彩色齿轮", new(FolderShellStyle.DualToneTab,  FolderPeekLayout.CategoryOnly, "#60A5FA", "#1D4ED8", "tools", BadgeBackdrop: BadgeBackdropStyle.FrostedCircle)),
        new("cat-code",  "代码工程", "暗黑青 · 霓虹终端", new(FolderShellStyle.DarkNeon,     FolderPeekLayout.CategoryOnly, "#22D3EE", "#0E7490", "code",  BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-star",  "精选收藏", "立式盒 · 鎏金星标", new(FolderShellStyle.VerticalCase, FolderPeekLayout.CategoryOnly, "#FCD34D", "#B45309", "star",  BadgeBackdrop: BadgeBackdropStyle.GlossMedallion)),
        new("cat-docs",  "归档资料", "曜石灰 · 彩色文档", new(FolderShellStyle.FlatBorder,   FolderPeekLayout.CategoryOnly, "#94A3B8", "#334155", "docs",  BadgeBackdrop: BadgeBackdropStyle.None)),
    ];

    private static readonly Lazy<List<HarvestedThumb>> DemoThumbs = new(CreateDemoThumbnails);

    public static IReadOnlyList<HarvestedThumb> GetDemoThumbnails() => DemoThumbs.Value;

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

            // 0. 柔和底部投影
            bool isVertical = style.ShellStyle == FolderShellStyle.VerticalCase;
            DrawSoftShadow(g, isVertical ? new RectangleF(42, 232, 172, 16) : new RectangleF(18, 222, 220, 20));

            // 1. 按 8 种不同造型绘制文件夹背板
            DrawShellBack(g, style.ShellStyle, primary, secondary);

            // 2. 内容层（纯分类 or 透视缩略图，绝不重复凑数）
            bool hasCustomBadge = !string.IsNullOrWhiteSpace(style.CustomBadgeImagePath) && File.Exists(style.CustomBadgeImagePath);
            bool hasBadge = hasCustomBadge || !string.Equals(style.BadgeKey, "none", StringComparison.OrdinalIgnoreCase);

            if (style.Layout == FolderPeekLayout.CategoryOnly || loadedThumbs.Count == 0)
            {
                DrawShellFront(g, style.ShellStyle, primary, secondary, topY: isVertical ? 22 : 74, height: isVertical ? 212 : 158, alpha: 246);
                if (hasBadge)
                {
                    var box = isVertical ? new RectangleF(76, 84, 104, 104) : new RectangleF(78, 102, 100, 100);
                    DrawStyledBadge(g, style, primary, box, isCorner: false);
                }
            }
            else
            {
                DrawAdaptivePeekLayout(g, style, primary, secondary, loadedThumbs);
                if (hasBadge)
                {
                    DrawStyledBadge(g, style, primary, new RectangleF(172, 170, 72, 72), isCorner: true);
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

    private static void DrawAdaptivePeekLayout(Graphics g, FolderStyleConfig style, Color primary, Color secondary, List<Bitmap> thumbs)
    {
        int n = thumbs.Count;
        bool border = style.DrawOpaqueThumbBorder;
        bool isVertical = style.ShellStyle == FolderShellStyle.VerticalCase;
        bool isCrystal = style.ShellStyle == FolderShellStyle.CrystalFrame;

        if (isVertical)
        {
            // 立式收藏盒：正面大封面展示
            DrawShellFront(g, style.ShellStyle, primary, secondary, topY: 16, height: 222, alpha: 235);
            if (n == 1 || style.Layout == FolderPeekLayout.Hero1)
            {
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(54, 30, 148, 194), 14, border);
            }
            else
            {
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(54, 28, 148, 94), 12, border);
                DrawSmartThumbnail(g, thumbs[1], new RectangleF(54, 130, 148, 94), 12, border);
            }
            return;
        }

        if (isCrystal)
        {
            // 通透玻璃画框：极细边框、近满幅展示
            DrawShellFront(g, style.ShellStyle, primary, secondary, topY: 46, height: 188, alpha: 160);
            if (n == 1 || style.Layout == FolderPeekLayout.Hero1)
            {
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(24, 56, 208, 168), 16, border);
            }
            else if (n == 2)
            {
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(24, 62, 100, 156), 14, border);
                DrawSmartThumbnail(g, thumbs[1], new RectangleF(132, 62, 100, 156), 14, border);
            }
            else
            {
                DrawGridCells(g, thumbs, new RectangleF(22, 56, 212, 168), border);
            }
            return;
        }

        // 标准宽比例文件夹：根据布局与实际图片数量自适应，绝不重复填坑！
        if (style.Layout == FolderPeekLayout.Hero1 || n == 1)
        {
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(32, 14, 192, 184), 18, border, withDropShadow: true);
            DrawShellFront(g, style.ShellStyle, primary, secondary, topY: 152, height: 80, alpha: 215);
            return;
        }

        if (style.Layout == FolderPeekLayout.Fan2 || (style.Layout == FolderPeekLayout.Stack3 && n == 2))
        {
            DrawRotatedSmartThumbnail(g, thumbs[0], new RectangleF(22, 22, 140, 152), -9f, 16, border);
            DrawRotatedSmartThumbnail(g, thumbs[1], new RectangleF(94, 22, 140, 152), 9f, 16, border);
            DrawShellFront(g, style.ShellStyle, primary, secondary, topY: 150, height: 82, alpha: 218);
            return;
        }

        if (style.Layout == FolderPeekLayout.Stack3)
        {
            // 至少 3 张才画 3 层，绝不重复
            DrawSmartThumbnail(g, thumbs[2], new RectangleF(56, 10, 144, 138), 14, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[1], new RectangleF(40, 28, 176, 150), 16, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(26, 48, 204, 150), 18, border, withDropShadow: true);
            DrawShellFront(g, style.ShellStyle, primary, secondary, topY: 162, height: 70, alpha: 212);
            return;
        }

        // Grid4：按 2 / 3 / 4 张自适应排版，绝不留空黑块或重复图
        DrawShellFront(g, style.ShellStyle, primary, secondary, topY: 60, height: 172, alpha: 228);
        DrawGridCells(g, thumbs, new RectangleF(24, 72, 208, 148), border);
    }

    private static void DrawGridCells(Graphics g, List<Bitmap> thumbs, RectangleF area, bool border)
    {
        float gap = 8;
        int n = thumbs.Count;
        if (n == 2)
        {
            float w = (area.Width - gap) / 2f;
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(area.X, area.Y, w, area.Height), 12, border);
            DrawSmartThumbnail(g, thumbs[1], new RectangleF(area.X + w + gap, area.Y, w, area.Height), 12, border);
        }
        else if (n == 3)
        {
            float w = (area.Width - gap) / 2f;
            float h = (area.Height - gap) / 2f;
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(area.X, area.Y, w, area.Height), 12, border);
            DrawSmartThumbnail(g, thumbs[1], new RectangleF(area.X + w + gap, area.Y, w, h), 10, border);
            DrawSmartThumbnail(g, thumbs[2], new RectangleF(area.X + w + gap, area.Y + h + gap, w, h), 10, border);
        }
        else
        {
            float w = (area.Width - gap) / 2f;
            float h = (area.Height - gap) / 2f;
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(area.X, area.Y, w, h), 11, border);
            DrawSmartThumbnail(g, thumbs[1], new RectangleF(area.X + w + gap, area.Y, w, h), 11, border);
            DrawSmartThumbnail(g, thumbs[2], new RectangleF(area.X, area.Y + h + gap, w, h), 11, border);
            DrawSmartThumbnail(g, thumbs[3], new RectangleF(area.X + w + gap, area.Y + h + gap, w, h), 11, border);
        }
    }

    /// <summary>
    /// 智能检测透明图：含透明背景的图标/抠图绝不画矩形框、绝不硬裁切，保持原样浮空；
    /// 仅对不透明照片/视频画面圆角裁剪，彻底消灭「透明图套丑框」痛点！
    /// </summary>
    private static bool HasTransparentBackground(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        if (w < 4 || h < 4) return false;
        Point[] pts =
        [
            new(1, 1), new(w - 2, 1), new(1, h - 2), new(w - 2, h - 2),
            new(w / 2, 1), new(w / 2, h - 2), new(1, h / 2), new(w - 2, h / 2)
        ];
        int transparentCount = 0;
        foreach (var p in pts)
        {
            if (bmp.GetPixel(p.X, p.Y).A < 180) transparentCount++;
        }
        return transparentCount >= 3;
    }

    private static void DrawSmartThumbnail(Graphics g, Bitmap thumb, RectangleF rect, float radius, bool drawOpaqueBorder, bool withDropShadow = false)
    {
        bool isTransparent = HasTransparentBackground(thumb);

        if (isTransparent)
        {
            // 透明图标：完整等比 fit-inside，绝不裁切、绝不画矩形框！
            double scale = Math.Min(rect.Width / thumb.Width, rect.Height / thumb.Height);
            float w = (float)(thumb.Width * scale);
            float h = (float)(thumb.Height * scale);
            float dx = rect.X + (rect.Width - w) / 2f;
            float dy = rect.Y + (rect.Height - h) / 2f;
            g.DrawImage(thumb, dx, dy, w, h);
            return;
        }

        if (withDropShadow)
        {
            using var sp = RoundedRect(new RectangleF(rect.X, rect.Y + 6, rect.Width, rect.Height), radius);
            using var sb = new SolidBrush(Color.FromArgb(68, 0, 0, 0));
            g.FillPath(sb, sp);
        }

        using var path = RoundedRect(rect, radius);
        var state = g.Save();
        g.SetClip(path);
        double coverScale = Math.Max(rect.Width / thumb.Width, rect.Height / thumb.Height);
        float drawW = (float)(thumb.Width * coverScale);
        float drawH = (float)(thumb.Height * coverScale);
        g.DrawImage(thumb, rect.X + (rect.Width - drawW) / 2f, rect.Y + (rect.Height - drawH) / 2f, drawW, drawH);
        g.Restore(state);

        if (drawOpaqueBorder)
        {
            using var pen = new Pen(Color.FromArgb(120, 255, 255, 255), 1.4f);
            g.DrawPath(pen, path);
        }
    }

    private static void DrawRotatedSmartThumbnail(Graphics g, Bitmap thumb, RectangleF rect, float angleDeg, float radius, bool drawOpaqueBorder)
    {
        var state = g.Save();
        float cx = rect.X + rect.Width / 2f;
        float cy = rect.Y + rect.Height / 2f;
        g.TranslateTransform(cx, cy);
        g.RotateTransform(angleDeg);
        g.TranslateTransform(-cx, -cy);
        DrawSmartThumbnail(g, thumb, rect, radius, drawOpaqueBorder, withDropShadow: true);
        g.Restore(state);
    }

    private static void DrawShellBack(Graphics g, FolderShellStyle shell, Color primary, Color secondary)
    {
        if (shell == FolderShellStyle.VerticalCase)
        {
            // 立式收藏盒书脊背板
            using var spine = RoundedRect(new RectangleF(36, 16, 184, 222), 18);
            using var sb = new LinearGradientBrush(new PointF(36, 16), new PointF(220, 238), Blend(secondary, Color.Black, 0.25f), Blend(secondary, Color.Black, 0.55f));
            g.FillPath(sb, spine);
            // 左侧书脊高光条
            using var strip = RoundedRect(new RectangleF(36, 16, 18, 222), 8);
            using var stripB = new SolidBrush(Color.FromArgb(140, primary));
            g.FillPath(stripB, strip);
            return;
        }

        if (shell == FolderShellStyle.CrystalFrame)
        {
            using var tab = RoundedRect(new RectangleF(16, 26, 86, 30), 10);
            using var tb = new SolidBrush(Color.FromArgb(110, primary));
            g.FillPath(tb, tab);
            return;
        }

        using var path = new GraphicsPath();
        float x = 12, y = 34, w = 232, bottom = 232, r = 18;
        float tabW = shell == FolderShellStyle.MacSleek ? 82 : 94;
        float slopeW = shell == FolderShellStyle.MacSleek ? 18 : 24;
        float shoulderY = 58;

        path.AddArc(x, y, r * 2, r * 2, 180, 90);
        path.AddLine(x + r, y, x + tabW - 8, y);
        path.AddBezier(x + tabW - 8, y, x + tabW + 4, y, x + tabW + slopeW - 8, shoulderY, x + tabW + slopeW + 6, shoulderY);
        path.AddLine(x + tabW + slopeW + 6, shoulderY, x + w - r, shoulderY);
        path.AddArc(x + w - r * 2, shoulderY, r * 2, r * 2, 270, 90);
        path.AddLine(x + w, shoulderY + r, x + w, bottom - r);
        path.AddArc(x + w - r * 2, bottom - r * 2, r * 2, r * 2, 0, 90);
        path.AddLine(x + w - r, bottom, x + r, bottom);
        path.AddArc(x, bottom - r * 2, r * 2, r * 2, 90, 90);
        path.CloseFigure();

        Color topCol = shell switch
        {
            FolderShellStyle.DarkNeon    => Color.FromArgb(255, 24, 30, 44),
            FolderShellStyle.DualToneTab => Blend(primary, Color.White, 0.25f),
            _                            => Blend(secondary, primary, 0.28f)
        };
        Color botCol = shell == FolderShellStyle.DarkNeon
            ? Color.FromArgb(255, 10, 14, 24)
            : Blend(secondary, Color.Black, 0.40f);

        using (var brush = new LinearGradientBrush(new PointF(0, y), new PointF(0, bottom), topCol, botCol))
            g.FillPath(brush, path);

        using var rim = new Pen(shell == FolderShellStyle.DarkNeon ? Color.FromArgb(175, primary) : Color.FromArgb(85, 255, 255, 255), 1.8f);
        g.DrawPath(rim, path);
    }

    private static void DrawShellFront(Graphics g, FolderShellStyle shell, Color primary, Color secondary, float topY, float height, int alpha)
    {
        var rect = shell == FolderShellStyle.VerticalCase
            ? new RectangleF(46, topY, 174, height)
            : new RectangleF(12, topY, 232, height);
        float radius = shell == FolderShellStyle.MacSleek ? 16 : 20;
        using var path = RoundedRect(rect, radius);

        if (shell == FolderShellStyle.DarkNeon)
        {
            using var brush = new LinearGradientBrush(rect, Color.FromArgb(alpha, 28, 36, 52), Color.FromArgb(alpha, 12, 16, 28), 135f);
            g.FillPath(brush, path);
            using var neonPen = new Pen(Color.FromArgb(235, primary), 3.2f);
            g.DrawPath(neonPen, path);
            return;
        }

        if (shell == FolderShellStyle.CrystalFrame)
        {
            using var brush = new LinearGradientBrush(rect, Color.FromArgb(92, primary), Color.FromArgb(48, secondary), 145f);
            g.FillPath(brush, path);
            using var rim = new Pen(Color.FromArgb(215, 255, 255, 255), 2.4f);
            g.DrawPath(rim, path);
            return;
        }

        if (shell == FolderShellStyle.FlatBorder)
        {
            using var brush = new SolidBrush(Color.FromArgb(alpha, secondary));
            g.FillPath(brush, path);
            using var pen = new Pen(Color.FromArgb(225, primary), 3f);
            g.DrawPath(pen, path);
            return;
        }

        if (shell == FolderShellStyle.DualToneTab)
        {
            using var brush = new LinearGradientBrush(rect, Color.FromArgb(alpha, Blend(secondary, Color.Black, 0.12f)), Color.FromArgb(alpha, Blend(secondary, Color.Black, 0.35f)), 145f);
            g.FillPath(brush, path);
            using var topBar = new Pen(Color.FromArgb(230, primary), 3.5f);
            g.DrawLine(topBar, rect.X + 18, rect.Y + 2, rect.Right - 18, rect.Y + 2);
            return;
        }

        var lightTop = Blend(primary, Color.White, shell == FolderShellStyle.MacSleek ? 0.24f : 0.15f);
        using (var brush = new LinearGradientBrush(rect, Color.FromArgb(alpha, lightTop), Color.FromArgb(alpha, secondary), 145f))
            g.FillPath(brush, path);

        if (shell is FolderShellStyle.FluentGlass or FolderShellStyle.ClassicSoft or FolderShellStyle.VerticalCase)
        {
            var state = g.Save();
            g.SetClip(path);
            var glossH = rect.Height * 0.45f;
            using var gloss = new LinearGradientBrush(
                new PointF(rect.X, rect.Y), new PointF(rect.X, rect.Y + glossH),
                Color.FromArgb(shell == FolderShellStyle.FluentGlass ? 82 : 48, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255));
            g.FillRectangle(gloss, new RectangleF(rect.X, rect.Y, rect.Width, glossH));
            g.Restore(state);
        }

        using var hiPen = new Pen(Color.FromArgb(130, 255, 255, 255), 1.8f);
        g.DrawPath(hiPen, path);
    }

    private static void DrawStyledBadge(Graphics g, FolderStyleConfig style, Color accent, RectangleF box, bool isCorner)
    {
        var backdropColor = ParseHex(style.BadgeBackdropColorHex, Color.FromArgb(30, 41, 59));

        // 1. 绘制可选角标底图（支持「无底图」纯悬浮！）
        switch (style.BadgeBackdrop)
        {
            case BadgeBackdropStyle.FrostedCircle:
                using (var sp = new GraphicsPath())
                {
                    sp.AddEllipse(box.X, box.Y + 3, box.Width, box.Height);
                    using var sb = new SolidBrush(Color.FromArgb(65, 0, 0, 0));
                    g.FillPath(sb, sp);
                }
                using (var bg = new LinearGradientBrush(box, Color.FromArgb(115, 255, 255, 255), Color.FromArgb(35, 255, 255, 255), 135f))
                using (var pen = new Pen(Color.FromArgb(170, 255, 255, 255), 1.8f))
                {
                    g.FillEllipse(bg, box);
                    g.DrawEllipse(pen, box);
                }
                break;

            case BadgeBackdropStyle.SolidRounded:
                using (var p = RoundedRect(box, box.Width * 0.26f))
                using (var bg = new SolidBrush(Color.FromArgb(235, backdropColor)))
                using (var pen = new Pen(Color.FromArgb(165, accent), 2f))
                {
                    g.FillPath(bg, p);
                    g.DrawPath(pen, p);
                }
                break;

            case BadgeBackdropStyle.GlossMedallion:
                using (var p = RoundedRect(box, box.Width * 0.30f))
                using (var bg = new LinearGradientBrush(box, Color.FromArgb(230, Blend(backdropColor, accent, 0.35f)), Color.FromArgb(240, Blend(backdropColor, Color.Black, 0.35f)), 135f))
                using (var pen = new Pen(Color.FromArgb(210, 255, 255, 255), 2f))
                {
                    g.FillPath(bg, p);
                    g.DrawPath(pen, p);
                }
                break;

            case BadgeBackdropStyle.CustomImage:
                if (!string.IsNullOrWhiteSpace(style.CustomBadgeBackdropPath) && File.Exists(style.CustomBadgeBackdropPath))
                {
                    try
                    {
                        using var bImg = new Bitmap(style.CustomBadgeBackdropPath);
                        g.DrawImage(bImg, box);
                    }
                    catch { }
                }
                break;
        }

        // 2. 绘制角标前景（自定义图片优先，否则使用精致彩色渐变图标！）
        float inset = style.BadgeBackdrop == BadgeBackdropStyle.None ? 0f : box.Width * 0.16f;
        var inner = new RectangleF(box.X + inset, box.Y + inset, box.Width - inset * 2, box.Height - inset * 2);
        if (!TryDrawCustomBadgeImage(g, style.CustomBadgeImagePath, inner))
        {
            DrawColorfulBadgeGlyph(g, style.BadgeKey, inner, isCorner);
        }
    }

    private static void DrawColorfulBadgeGlyph(Graphics g, string badgeKey, RectangleF box, bool isCorner)
    {
        var (glyph, c1, c2) = badgeKey.ToLowerInvariant() switch
        {
            "game"  => ("\uE7FC", Color.FromArgb(255, 192, 132, 252), Color.FromArgb(255, 56, 189, 248)),
            "video" => ("\uE714", Color.FromArgb(255, 253, 186, 116), Color.FromArgb(255, 244, 63, 94)),
            "photo" => ("\uEB9F", Color.FromArgb(255, 110, 231, 183), Color.FromArgb(255, 14, 165, 233)),
            "music" => ("\uE8D6", Color.FromArgb(255, 249, 168, 212), Color.FromArgb(255, 168, 85, 247)),
            "tools" => ("\uE90F", Color.FromArgb(255, 147, 197, 253), Color.FromArgb(255, 34, 211, 238)),
            "code"  => ("\uE943", Color.FromArgb(255, 103, 232, 249), Color.FromArgb(255, 52, 211, 153)),
            "star"  => ("\uE735", Color.FromArgb(255, 254, 240, 138), Color.FromArgb(255, 245, 158, 11)),
            "heart" => ("\uEB52", Color.FromArgb(255, 253, 164, 175), Color.FromArgb(255, 225, 29, 72)),
            "docs"  => ("\uE8A5", Color.FromArgb(255, 226, 232, 240), Color.FromArgb(255, 96, 165, 250)),
            "box"   => ("\uE7B8", Color.FromArgb(255, 253, 230, 138), Color.FromArgb(255, 217, 119, 6)),
            _       => ("", Color.White, Color.White)
        };
        if (string.IsNullOrEmpty(glyph)) return;

        float fontSize = box.Width * (isCorner ? 0.78f : 0.76f);
        using var font = new Font("Segoe Fluent Icons", fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var shadow = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
        using var grad = new LinearGradientBrush(box, c1, c2, 135f);
        g.DrawString(glyph, font, shadow, new RectangleF(box.X, box.Y + 2.5f, box.Width, box.Height), fmt);
        g.DrawString(glyph, font, grad, box, fmt);
    }

    private static bool TryDrawCustomBadgeImage(Graphics g, string? path, RectangleF box)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            byte[] pngBytes = Path.GetExtension(path).Equals(".ico", StringComparison.OrdinalIgnoreCase)
                ? IcoCodec.ExtractBestPng(File.ReadAllBytes(path))
                : File.ReadAllBytes(path);
            using var ms = new MemoryStream(pngBytes);
            using var img = new Bitmap(ms);
            double scale = Math.Min(box.Width / img.Width, box.Height / img.Height);
            float w = (float)(img.Width * scale);
            float h = (float)(img.Height * scale);
            g.DrawImage(img, box.X + (box.Width - w) / 2f, box.Y + (box.Height - h) / 2f, w, h);
            return true;
        }
        catch { return false; }
    }

    private static void DrawSoftShadow(Graphics g, RectangleF ellipse)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(ellipse);
        using var pgb = new PathGradientBrush(path)
        {
            CenterColor = Color.FromArgb(92, 0, 0, 0),
            SurroundColors = [Color.FromArgb(0, 0, 0, 0)]
        };
        g.FillPath(pgb, path);
    }

    private static List<HarvestedThumb> CreateDemoThumbnails()
    {
        (string Label, Color C1, Color C2, string Glyph)[] specs =
        [
            ("示例 · 游戏", Color.FromArgb(59, 130, 246), Color.FromArgb(168, 85, 247), "\uE7FC"),
            ("示例 · 风景", Color.FromArgb(16, 185, 129), Color.FromArgb(6, 182, 212),  "\uEB9F"),
            ("示例 · 影视", Color.FromArgb(245, 158, 11), Color.FromArgb(239, 68, 68),  "\uE714"),
            ("示例 · 精选", Color.FromArgb(99, 102, 241), Color.FromArgb(14, 165, 233), "\uE735"),
            ("示例 · 音乐", Color.FromArgb(236, 72, 153), Color.FromArgb(139, 92, 246), "\uE8D6"),
            ("示例 · 代码", Color.FromArgb(20, 184, 166), Color.FromArgb(37, 99, 235),  "\uE943"),
            ("示例 · 漫画", Color.FromArgb(249, 115, 22), Color.FromArgb(217, 70, 239), "\uE736"),
            ("示例 · 珍藏", Color.FromArgb(234, 179, 8),  Color.FromArgb(220, 38, 38),  "\uEB52"),
        ];

        var list = new List<HarvestedThumb>(specs.Length);
        foreach (var (label, c1, c2, glyph) in specs)
        {
            using var bmp = new Bitmap(128, 128, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                using var bg = new LinearGradientBrush(new Rectangle(0, 0, 128, 128), c1, c2, 135f);
                g.FillRectangle(bg, 0, 0, 128, 128);
                using var font = new Font("Segoe Fluent Icons", 52f, FontStyle.Regular, GraphicsUnit.Pixel);
                using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(glyph, font, Brushes.White, new RectangleF(0, 0, 128, 128), fmt);
            }
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            list.Add(new HarvestedThumb("", label, ms.ToArray()));
        }
        return list;
    }

    private static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Color ParseHex(string hex, Color fallback)
    {
        try { return ColorTranslator.FromHtml(hex); }
        catch { return fallback; }
    }

    private static Color Blend(Color a, Color b, float t)
        => Color.FromArgb(
            255,
            (int)(a.R * (1 - t) + b.R * t),
            (int)(a.G * (1 - t) + b.G * t),
            (int)(a.B * (1 - t) + b.B * t));
}

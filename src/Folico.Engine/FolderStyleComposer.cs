using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Folico.Engine;

public enum FolderShellStyle
{
    FluentGlass,   // Win11 磨砂玻璃质感
    ClassicSoft,   // 经典立体圆润渐变
    FlatBorder,    // 极简扁平细描边
    DarkNeon       // 暗黑基底发光边框
}

public enum FolderPeekLayout
{
    CategoryOnly,  // 纯分类预设文件夹（无缩略图）
    Grid4,         // 四宫格视窗（2x2 大视野）
    Hero1,         // 单图大封面探出
    Fan2,          // 双卡扇形展开
    Stack3         // 三联卡片堆叠
}

public sealed record FolderStyleConfig(
    FolderShellStyle ShellStyle = FolderShellStyle.FluentGlass,
    FolderPeekLayout Layout = FolderPeekLayout.Grid4,
    string PrimaryColorHex = "#38BDF8",
    string SecondaryColorHex = "#1D4ED8",
    string BadgeKey = "none",         // none | game | video | photo | music | tools | code | star | docs
    string? CustomFramePngPath = null
);

public sealed record FolderCategoryPreset(
    string Id,
    string Name,
    string Description,
    FolderStyleConfig Style
);

/// <summary>
/// 「文件夹样式工坊」核心渲染合成引擎：
/// 支持 4 种外壳风格 × 4 种大视野透视缩略图布局 + 8 套分类预设 + 自定义颜色/外框 PNG，
/// 实时输出 256x256 透明 PNG 预览与 6 尺寸无损 PNG 压缩 ICO。
/// </summary>
public static class FolderStyleComposer
{
    public static IReadOnlyList<FolderCategoryPreset> BuiltInCategoryPresets { get; } =
    [
        new("cat-game",  "游戏库",   "蓝紫渐变 · 游戏手柄", new(FolderShellStyle.FluentGlass, FolderPeekLayout.CategoryOnly, "#A78BFA", "#5B21B6", "game")),
        new("cat-video", "影视动画", "琥珀暖橙 · 胶片场记", new(FolderShellStyle.FluentGlass, FolderPeekLayout.CategoryOnly, "#FBBF24", "#B45309", "video")),
        new("cat-photo", "图片相册", "翡翠青绿 · 风景画框", new(FolderShellStyle.FluentGlass, FolderPeekLayout.CategoryOnly, "#34D399", "#047857", "photo")),
        new("cat-music", "无损音乐", "绯樱玫红 · 音符徽标", new(FolderShellStyle.FluentGlass, FolderPeekLayout.CategoryOnly, "#FB7185", "#BE123C", "music")),
        new("cat-tools", "装机工具", "科技宝蓝 · 扳手齿轮", new(FolderShellStyle.FluentGlass, FolderPeekLayout.CategoryOnly, "#60A5FA", "#1D4ED8", "tools")),
        new("cat-code",  "代码工程", "极光深青 · 终端符号", new(FolderShellStyle.DarkNeon,    FolderPeekLayout.CategoryOnly, "#22D3EE", "#0E7490", "code")),
        new("cat-star",  "精选收藏", "鎏金质感 · 五角星标", new(FolderShellStyle.ClassicSoft, FolderPeekLayout.CategoryOnly, "#FCD34D", "#B45309", "star")),
        new("cat-docs",  "归档资料", "沉稳曜石 · 文档徽标", new(FolderShellStyle.FlatBorder,  FolderPeekLayout.CategoryOnly, "#94A3B8", "#334155", "docs")),
    ];

    public static byte[] ComposePreviewPng(FolderStyleConfig style, IReadOnlyList<byte[]>? thumbnails = null)
    {
        using var bmp = Render256(style, thumbnails ?? []);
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

            // 1. 绘制文件夹后背板与顶部凸耳
            DrawFolderBackPlate(g, style.ShellStyle, primary, secondary);

            // 2. 绘制内容区域（透视缩略图 or 纯分类外壳）
            if (style.Layout == FolderPeekLayout.CategoryOnly || loadedThumbs.Count == 0 && style.Layout != FolderPeekLayout.Grid4)
            {
                DrawFullFrontCover(g, style.ShellStyle, primary, secondary);
                DrawBadgeGlyph(g, style.BadgeKey, new RectangleF(78, 98, 100, 100), isCorner: false);
            }
            else
            {
                switch (style.Layout)
                {
                    case FolderPeekLayout.Grid4:
                        DrawGrid4Peek(g, style.ShellStyle, primary, secondary, loadedThumbs);
                        break;
                    case FolderPeekLayout.Hero1:
                        DrawHero1Peek(g, style.ShellStyle, primary, secondary, loadedThumbs);
                        break;
                    case FolderPeekLayout.Fan2:
                        DrawFan2Peek(g, style.ShellStyle, primary, secondary, loadedThumbs);
                        break;
                    case FolderPeekLayout.Stack3:
                        DrawStack3Peek(g, style.ShellStyle, primary, secondary, loadedThumbs);
                        break;
                }

                // 透视模式下，若设置了分类角标，优雅绘制在右下角徽章圆角卡里
                if (!string.Equals(style.BadgeKey, "none", StringComparison.OrdinalIgnoreCase))
                {
                    DrawCornerBadge(g, style.BadgeKey);
                }
            }

            // 3. 若用户指定了自定义外框 PNG，叠加在最顶层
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

    private static void DrawFolderBackPlate(Graphics g, FolderShellStyle shell, Color primary, Color secondary)
    {
        var darkBack = shell == FolderShellStyle.DarkNeon
            ? Color.FromArgb(255, 18, 22, 34)
            : Blend(secondary, Color.Black, 0.35f);

        // 顶部凸耳
        using (var tabPath = RoundedRect(new RectangleF(14, 24, 96, 44), 14))
        using (var tabBrush = new LinearGradientBrush(new PointF(14, 24), new PointF(14, 70), secondary, darkBack))
        {
            g.FillPath(tabBrush, tabPath);
        }

        // 后背主体
        using (var backPath = RoundedRect(new RectangleF(14, 46, 228, 192), 20))
        using (var backBrush = new LinearGradientBrush(new PointF(14, 46), new PointF(14, 238), secondary, darkBack))
        {
            g.FillPath(backBrush, backPath);
            if (shell == FolderShellStyle.DarkNeon)
            {
                using var pen = new Pen(Color.FromArgb(180, primary), 2.5f);
                g.DrawPath(pen, backPath);
            }
        }
    }

    private static void DrawFullFrontCover(Graphics g, FolderShellStyle shell, Color primary, Color secondary)
    {
        var rect = new RectangleF(14, 68, 228, 170);
        using var path = RoundedRect(rect, 20);
        FillShellSurface(g, path, rect, shell, primary, secondary, alpha: 242);
    }

    private static void DrawGrid4Peek(Graphics g, FolderShellStyle shell, Color primary, Color secondary, List<Bitmap> thumbs)
    {
        // 大视野磨砂面板（占整个文件夹面积 ~76%）
        var frameRect = new RectangleF(14, 54, 228, 184);
        using (var path = RoundedRect(frameRect, 20))
        {
            FillShellSurface(g, path, frameRect, shell, primary, secondary, alpha: 225);
        }

        // 2x2 超大圆角缩略图窗口
        float pad = 12, gap = 8;
        float x0 = frameRect.X + pad;
        float y0 = frameRect.Y + pad;
        float cellW = (frameRect.Width - pad * 2 - gap) / 2f;
        float cellH = (frameRect.Height - pad * 2 - gap) / 2f;

        RectangleF[] cells =
        [
            new(x0, y0, cellW, cellH),
            new(x0 + cellW + gap, y0, cellW, cellH),
            new(x0, y0 + cellH + gap, cellW, cellH),
            new(x0 + cellW + gap, y0 + cellH + gap, cellW, cellH),
        ];

        for (int i = 0; i < 4; i++)
        {
            if (i < thumbs.Count)
            {
                DrawRoundedThumbnail(g, thumbs[i], cells[i], 11);
            }
            else
            {
                using var emptyPath = RoundedRect(cells[i], 11);
                using var emptyBrush = new SolidBrush(Color.FromArgb(46, 255, 255, 255));
                g.FillPath(emptyBrush, emptyPath);
            }
        }
    }

    private static void DrawHero1Peek(Graphics g, FolderShellStyle shell, Color primary, Color secondary, List<Bitmap> thumbs)
    {
        var cardRect = new RectangleF(34, 14, 188, 188);
        DrawRoundedThumbnail(g, thumbs[0], cardRect, 18, borderWidth: 3f);

        // 底部低矮半透明磨砂前唇（保留 75% 封面视野）
        var lipRect = new RectangleF(14, 152, 228, 86);
        using var lipPath = RoundedRect(lipRect, 20);
        FillShellSurface(g, lipPath, lipRect, shell, primary, secondary, alpha: 215);
    }

    private static void DrawFan2Peek(Graphics g, FolderShellStyle shell, Color primary, Color secondary, List<Bitmap> thumbs)
    {
        var first = thumbs[0];
        var second = thumbs.Count > 1 ? thumbs[1] : thumbs[0];

        DrawRotatedThumbnail(g, first, new RectangleF(28, 22, 136, 150), -8f, 16);
        DrawRotatedThumbnail(g, second, new RectangleF(92, 22, 136, 150), 8f, 16);

        var lipRect = new RectangleF(14, 148, 228, 90);
        using var lipPath = RoundedRect(lipRect, 20);
        FillShellSurface(g, lipPath, lipRect, shell, primary, secondary, alpha: 218);
    }

    private static void DrawStack3Peek(Graphics g, FolderShellStyle shell, Color primary, Color secondary, List<Bitmap> thumbs)
    {
        var t0 = thumbs[0];
        var t1 = thumbs.Count > 1 ? thumbs[1] : t0;
        var t2 = thumbs.Count > 2 ? thumbs[2] : t1;

        DrawRoundedThumbnail(g, t2, new RectangleF(56, 10, 144, 144), 14, borderWidth: 2f);
        DrawRoundedThumbnail(g, t1, new RectangleF(42, 28, 172, 156), 16, borderWidth: 2.5f);
        DrawRoundedThumbnail(g, t0, new RectangleF(28, 48, 200, 156), 18, borderWidth: 3f);

        var lipRect = new RectangleF(14, 162, 228, 76);
        using var lipPath = RoundedRect(lipRect, 20);
        FillShellSurface(g, lipPath, lipRect, shell, primary, secondary, alpha: 210);
    }

    private static void FillShellSurface(Graphics g, GraphicsPath path, RectangleF rect, FolderShellStyle shell, Color primary, Color secondary, int alpha)
    {
        if (shell == FolderShellStyle.DarkNeon)
        {
            using var brush = new LinearGradientBrush(rect, Color.FromArgb(alpha, 28, 34, 48), Color.FromArgb(alpha, 15, 20, 32), 135f);
            g.FillPath(brush, path);
            using var neonPen = new Pen(Color.FromArgb(220, primary), 3.2f);
            g.DrawPath(neonPen, path);
            return;
        }

        if (shell == FolderShellStyle.FlatBorder)
        {
            using var brush = new SolidBrush(Color.FromArgb(alpha, secondary));
            g.FillPath(brush, path);
            using var pen = new Pen(Color.FromArgb(210, primary), 3f);
            g.DrawPath(pen, path);
            return;
        }

        var c1 = Color.FromArgb(alpha, primary);
        var c2 = Color.FromArgb(alpha, secondary);
        using (var brush = new LinearGradientBrush(rect, c1, c2, 140f))
        {
            g.FillPath(brush, path);
        }

        // Fluent 玻璃高光与描边
        int glossAlpha = shell == FolderShellStyle.FluentGlass ? 70 : 42;
        using var hiPen = new Pen(Color.FromArgb(glossAlpha + 60, 255, 255, 255), 2f);
        g.DrawPath(hiPen, path);
    }

    private static void DrawRoundedThumbnail(Graphics g, Bitmap thumb, RectangleF rect, float radius, float borderWidth = 1.6f)
    {
        using var path = RoundedRect(rect, radius);
        var state = g.Save();
        g.SetClip(path);

        // Cover-fill 裁剪，保证无黑边铺满卡片
        double scale = Math.Max(rect.Width / thumb.Width, rect.Height / thumb.Height);
        float drawW = (float)(thumb.Width * scale);
        float drawH = (float)(thumb.Height * scale);
        float dx = rect.X + (rect.Width - drawW) / 2f;
        float dy = rect.Y + (rect.Height - drawH) / 2f;
        g.DrawImage(thumb, dx, dy, drawW, drawH);

        g.Restore(state);
        using var pen = new Pen(Color.FromArgb(145, 255, 255, 255), borderWidth);
        g.DrawPath(pen, path);
    }

    private static void DrawRotatedThumbnail(Graphics g, Bitmap thumb, RectangleF rect, float angleDeg, float radius)
    {
        var state = g.Save();
        float cx = rect.X + rect.Width / 2f;
        float cy = rect.Y + rect.Height / 2f;
        g.TranslateTransform(cx, cy);
        g.RotateTransform(angleDeg);
        g.TranslateTransform(-cx, -cy);
        DrawRoundedThumbnail(g, thumb, rect, radius, borderWidth: 2.5f);
        g.Restore(state);
    }

    private static void DrawCornerBadge(Graphics g, string badgeKey)
    {
        var rect = new RectangleF(176, 176, 66, 66);
        using (var path = RoundedRect(rect, 18))
        using (var bg = new SolidBrush(Color.FromArgb(232, 22, 26, 36)))
        using (var border = new Pen(Color.FromArgb(160, 255, 255, 255), 2.2f))
        {
            g.FillPath(bg, path);
            g.DrawPath(border, path);
        }
        DrawBadgeGlyph(g, badgeKey, new RectangleF(186, 186, 46, 46), isCorner: true);
    }

    private static void DrawBadgeGlyph(Graphics g, string badgeKey, RectangleF box, bool isCorner)
    {
        string glyph = badgeKey.ToLowerInvariant() switch
        {
            "game"  => "\uE7FC",
            "video" => "\uE714",
            "photo" => "\uEB9F",
            "music" => "\uE8D6",
            "tools" => "\uE90F",
            "code"  => "\uE943",
            "star"  => "\uE734",
            "docs"  => "\uE8A5",
            _       => ""
        };
        if (string.IsNullOrEmpty(glyph)) return;

        float fontSize = isCorner ? box.Width * 0.62f : box.Width * 0.68f;
        using var font = new Font("Segoe Fluent Icons", fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var shadow = new SolidBrush(Color.FromArgb(80, 0, 0, 0));
        using var fg = new SolidBrush(Color.FromArgb(245, 255, 255, 255));
        var shadowBox = new RectangleF(box.X, box.Y + 2, box.Width, box.Height);
        g.DrawString(glyph, font, shadow, shadowBox, fmt);
        g.DrawString(glyph, font, fg, box, fmt);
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

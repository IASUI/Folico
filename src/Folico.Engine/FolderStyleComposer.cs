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
    string BadgeKey = "none",
    string? CustomFramePngPath = null,
    string? CustomBadgeImagePath = null
);

public sealed record FolderCategoryPreset(
    string Id,
    string Name,
    string Description,
    FolderStyleConfig Style
);

/// <summary>
/// 「文件夹样式工坊」高质感 Win11 Fluent 渲染合成引擎：
/// - 正统宽比例 Win11 斜耳文件夹轮廓 + 柔和底影 + 顶部玻璃高光边 + 质感徽章圆章；
/// - 4 种大视野透视布局（内容占比 65%~80%），带卡片立体投影与磨砂前唇；
/// - 内置精美示例缩略图生成（未选文件夹或目录无图时也能在工坊即时预览真实效果）。
/// </summary>
public static class FolderStyleComposer
{
    public static IReadOnlyList<FolderCategoryPreset> BuiltInCategoryPresets { get; } =
    [
        new("cat-game",  "游戏库",   "幻影紫 · 手柄", new(FolderShellStyle.FluentGlass, FolderPeekLayout.CategoryOnly, "#A78BFA", "#5B21B6", "game")),
        new("cat-video", "影视动画", "琥珀金 · 胶片", new(FolderShellStyle.FluentGlass, FolderPeekLayout.CategoryOnly, "#FBBF24", "#C2410C", "video")),
        new("cat-photo", "图片相册", "翡翠绿 · 风景", new(FolderShellStyle.FluentGlass, FolderPeekLayout.CategoryOnly, "#34D399", "#047857", "photo")),
        new("cat-music", "无损音乐", "绯樱红 · 音符", new(FolderShellStyle.FluentGlass, FolderPeekLayout.CategoryOnly, "#FB7185", "#BE123C", "music")),
        new("cat-tools", "装机工具", "宝石蓝 · 工具", new(FolderShellStyle.FluentGlass, FolderPeekLayout.CategoryOnly, "#60A5FA", "#1D4ED8", "tools")),
        new("cat-code",  "代码工程", "暗黑青 · 终端", new(FolderShellStyle.DarkNeon,    FolderPeekLayout.CategoryOnly, "#22D3EE", "#0E7490", "code")),
        new("cat-star",  "精选收藏", "鎏金橙 · 星标", new(FolderShellStyle.ClassicSoft, FolderPeekLayout.CategoryOnly, "#FCD34D", "#B45309", "star")),
        new("cat-docs",  "归档资料", "曜石灰 · 文档", new(FolderShellStyle.FlatBorder,  FolderPeekLayout.CategoryOnly, "#94A3B8", "#334155", "docs")),
    ];

    private static readonly Lazy<List<byte[]>> DemoThumbs = new(CreateDemoThumbnails);

    public static IReadOnlyList<byte[]> GetDemoThumbnails() => DemoThumbs.Value;

    public static byte[] ComposePreviewPng(FolderStyleConfig style, IReadOnlyList<byte[]>? thumbnails = null, bool useDemoIfEmpty = true)
    {
        var effective = (thumbnails is { Count: > 0 })
            ? thumbnails
            : (useDemoIfEmpty && style.Layout != FolderPeekLayout.CategoryOnly ? DemoThumbs.Value : []);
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

            // 0. 底部柔和投影（让文件夹真正浮在桌面上）
            DrawSoftShadow(g, new RectangleF(18, 220, 220, 22));

            // 1. 正统 Win11 斜耳文件夹背板
            DrawFluentBackPlate(g, style.ShellStyle, primary, secondary);

            // 2. 内容层
            bool hasCustomBadge = !string.IsNullOrWhiteSpace(style.CustomBadgeImagePath) && File.Exists(style.CustomBadgeImagePath);
            if (style.Layout == FolderPeekLayout.CategoryOnly || loadedThumbs.Count == 0)
            {
                DrawFluentFrontCover(g, style.ShellStyle, primary, secondary, topY: 74, height: 158);
                if (hasCustomBadge || !string.Equals(style.BadgeKey, "none", StringComparison.OrdinalIgnoreCase))
                {
                    DrawCenterEmblemMedallion(g, style.BadgeKey, style.CustomBadgeImagePath, primary, secondary);
                }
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

                if (hasCustomBadge || !string.Equals(style.BadgeKey, "none", StringComparison.OrdinalIgnoreCase))
                {
                    DrawCornerBadge(g, style.BadgeKey, style.CustomBadgeImagePath, primary);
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

    private static void DrawSoftShadow(Graphics g, RectangleF ellipse)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(ellipse);
        using var pgb = new PathGradientBrush(path)
        {
            CenterColor = Color.FromArgb(95, 0, 0, 0),
            SurroundColors = [Color.FromArgb(0, 0, 0, 0)]
        };
        g.FillPath(pgb, path);
    }

    private static void DrawFluentBackPlate(Graphics g, FolderShellStyle shell, Color primary, Color secondary)
    {
        // Win11 经典宽比例斜切凸耳轮廓
        using var path = new GraphicsPath();
        float x = 12, y = 34, w = 232, bottom = 232, r = 18;
        float tabW = 94, slopeW = 24, shoulderY = 58;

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

        var topCol = shell == FolderShellStyle.DarkNeon ? Color.FromArgb(255, 26, 32, 46) : Blend(secondary, primary, 0.25f);
        var botCol = shell == FolderShellStyle.DarkNeon ? Color.FromArgb(255, 12, 16, 26) : Blend(secondary, Color.Black, 0.42f);

        using (var brush = new LinearGradientBrush(new PointF(0, y), new PointF(0, bottom), topCol, botCol))
        {
            g.FillPath(brush, path);
        }

        // 顶部柔和亮边
        using var rim = new Pen(shell == FolderShellStyle.DarkNeon ? Color.FromArgb(165, primary) : Color.FromArgb(85, 255, 255, 255), 1.8f);
        g.DrawPath(rim, path);
    }

    private static void DrawFluentFrontCover(Graphics g, FolderShellStyle shell, Color primary, Color secondary, float topY, float height, int alpha = 246)
    {
        var rect = new RectangleF(12, topY, 232, height);
        using var path = RoundedRect(rect, 20);
        FillShellSurface(g, path, rect, shell, primary, secondary, alpha);

        // 顶部玻璃斜向高光扫光（让文件夹有真正立体层次）
        if (shell is FolderShellStyle.FluentGlass or FolderShellStyle.ClassicSoft)
        {
            var state = g.Save();
            g.SetClip(path);
            var glossRect = new RectangleF(rect.X, rect.Y, rect.Width, rect.Height * 0.48f);
            using var gloss = new LinearGradientBrush(
                new PointF(rect.X, rect.Y),
                new PointF(rect.X, rect.Y + glossRect.Height),
                Color.FromArgb(shell == FolderShellStyle.FluentGlass ? 82 : 52, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255));
            g.FillRectangle(gloss, glossRect);
            g.Restore(state);
        }
    }

    private static void DrawCenterEmblemMedallion(Graphics g, string badgeKey, string? customBadgePath, Color primary, Color secondary)
    {
        // 半透明磨砂圆角底座 + 发光矢量徽标或自定义图片徽章
        var medRect = new RectangleF(84, 108, 88, 88);
        using (var shadow = RoundedRect(new RectangleF(medRect.X, medRect.Y + 4, medRect.Width, medRect.Height), 24))
        using (var sb = new SolidBrush(Color.FromArgb(55, 0, 0, 0)))
            g.FillPath(sb, shadow);

        using (var path = RoundedRect(medRect, 24))
        using (var bg = new LinearGradientBrush(medRect, Color.FromArgb(72, 255, 255, 255), Color.FromArgb(24, 255, 255, 255), 135f))
        using (var border = new Pen(Color.FromArgb(140, 255, 255, 255), 1.8f))
        {
            g.FillPath(bg, path);
            g.DrawPath(border, path);
        }

        if (!TryDrawCustomBadgeImage(g, customBadgePath, new RectangleF(94, 118, 68, 68), radius: 16))
        {
            DrawBadgeGlyph(g, badgeKey, new RectangleF(98, 122, 60, 60), isCorner: false);
        }
    }

    private static void DrawGrid4Peek(Graphics g, FolderShellStyle shell, Color primary, Color secondary, List<Bitmap> thumbs)
    {
        DrawFluentFrontCover(g, shell, primary, secondary, topY: 62, height: 170, alpha: 230);

        float pad = 12, gap = 8;
        float x0 = 12 + pad, y0 = 62 + pad;
        float cellW = (232 - pad * 2 - gap) / 2f;
        float cellH = (170 - pad * 2 - gap) / 2f;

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
                DrawRoundedThumbnail(g, thumbs[i], cells[i], 12, borderWidth: 1.8f);
            }
            else
            {
                using var ep = RoundedRect(cells[i], 12);
                using var eb = new SolidBrush(Color.FromArgb(38, 255, 255, 255));
                g.FillPath(eb, ep);
            }
        }
    }

    private static void DrawHero1Peek(Graphics g, FolderShellStyle shell, Color primary, Color secondary, List<Bitmap> thumbs)
    {
        DrawRoundedThumbnail(g, thumbs[0], new RectangleF(32, 16, 192, 182), 18, borderWidth: 2.8f, withDropShadow: true);
        DrawFluentFrontCover(g, shell, primary, secondary, topY: 152, height: 80, alpha: 218);
    }

    private static void DrawFan2Peek(Graphics g, FolderShellStyle shell, Color primary, Color secondary, List<Bitmap> thumbs)
    {
        var t0 = thumbs[0];
        var t1 = thumbs.Count > 1 ? thumbs[1] : t0;
        DrawRotatedThumbnail(g, t0, new RectangleF(24, 22, 138, 152), -9f, 16);
        DrawRotatedThumbnail(g, t1, new RectangleF(94, 22, 138, 152), 9f, 16);
        DrawFluentFrontCover(g, shell, primary, secondary, topY: 148, height: 84, alpha: 222);
    }

    private static void DrawStack3Peek(Graphics g, FolderShellStyle shell, Color primary, Color secondary, List<Bitmap> thumbs)
    {
        var t0 = thumbs[0];
        var t1 = thumbs.Count > 1 ? thumbs[1] : t0;
        var t2 = thumbs.Count > 2 ? thumbs[2] : t1;
        DrawRoundedThumbnail(g, t2, new RectangleF(56, 10, 144, 140), 14, borderWidth: 2f, withDropShadow: true);
        DrawRoundedThumbnail(g, t1, new RectangleF(40, 28, 176, 152), 16, borderWidth: 2.4f, withDropShadow: true);
        DrawRoundedThumbnail(g, t0, new RectangleF(26, 48, 204, 152), 18, borderWidth: 2.8f, withDropShadow: true);
        DrawFluentFrontCover(g, shell, primary, secondary, topY: 162, height: 70, alpha: 214);
    }

    private static void FillShellSurface(Graphics g, GraphicsPath path, RectangleF rect, FolderShellStyle shell, Color primary, Color secondary, int alpha)
    {
        if (shell == FolderShellStyle.DarkNeon)
        {
            using var brush = new LinearGradientBrush(rect, Color.FromArgb(alpha, 30, 38, 54), Color.FromArgb(alpha, 14, 18, 30), 135f);
            g.FillPath(brush, path);
            using var neonPen = new Pen(Color.FromArgb(230, primary), 3.2f);
            g.DrawPath(neonPen, path);
            return;
        }

        if (shell == FolderShellStyle.FlatBorder)
        {
            using var brush = new SolidBrush(Color.FromArgb(alpha, secondary));
            g.FillPath(brush, path);
            using var pen = new Pen(Color.FromArgb(220, primary), 3f);
            g.DrawPath(pen, path);
            return;
        }

        var lightTop = Blend(primary, Color.White, 0.16f);
        using (var brush = new LinearGradientBrush(rect, Color.FromArgb(alpha, lightTop), Color.FromArgb(alpha, secondary), 145f))
        {
            g.FillPath(brush, path);
        }
        using var hiPen = new Pen(Color.FromArgb(shell == FolderShellStyle.FluentGlass ? 135 : 90, 255, 255, 255), 2f);
        g.DrawPath(hiPen, path);
    }

    private static void DrawRoundedThumbnail(Graphics g, Bitmap thumb, RectangleF rect, float radius, float borderWidth = 1.6f, bool withDropShadow = false)
    {
        if (withDropShadow)
        {
            using var sp = RoundedRect(new RectangleF(rect.X, rect.Y + 6, rect.Width, rect.Height), radius);
            using var sb = new SolidBrush(Color.FromArgb(72, 0, 0, 0));
            g.FillPath(sb, sp);
        }

        using var path = RoundedRect(rect, radius);
        var state = g.Save();
        g.SetClip(path);

        double scale = Math.Max(rect.Width / thumb.Width, rect.Height / thumb.Height);
        float drawW = (float)(thumb.Width * scale);
        float drawH = (float)(thumb.Height * scale);
        float dx = rect.X + (rect.Width - drawW) / 2f;
        float dy = rect.Y + (rect.Height - drawH) / 2f;
        g.DrawImage(thumb, dx, dy, drawW, drawH);

        g.Restore(state);
        using var pen = new Pen(Color.FromArgb(165, 255, 255, 255), borderWidth);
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
        DrawRoundedThumbnail(g, thumb, rect, radius, borderWidth: 2.5f, withDropShadow: true);
        g.Restore(state);
    }

    private static void DrawCornerBadge(Graphics g, string badgeKey, string? customBadgePath, Color accent)
    {
        var rect = new RectangleF(176, 174, 66, 66);
        using (var sp = RoundedRect(new RectangleF(rect.X, rect.Y + 4, rect.Width, rect.Height), 18))
        using (var sb = new SolidBrush(Color.FromArgb(80, 0, 0, 0)))
            g.FillPath(sb, sp);

        using (var path = RoundedRect(rect, 18))
        using (var bg = new SolidBrush(Color.FromArgb(238, 22, 26, 36)))
        using (var border = new Pen(Color.FromArgb(190, accent), 2.4f))
        {
            g.FillPath(bg, path);
            g.DrawPath(border, path);
        }
        if (!TryDrawCustomBadgeImage(g, customBadgePath, new RectangleF(183, 181, 52, 52), radius: 12))
        {
            DrawBadgeGlyph(g, badgeKey, new RectangleF(186, 184, 46, 46), isCorner: true);
        }
    }

    private static bool TryDrawCustomBadgeImage(Graphics g, string? path, RectangleF box, float radius)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            byte[] pngBytes = Path.GetExtension(path).Equals(".ico", StringComparison.OrdinalIgnoreCase)
                ? IcoCodec.ExtractBestPng(File.ReadAllBytes(path))
                : File.ReadAllBytes(path);
            using var ms = new MemoryStream(pngBytes);
            using var img = new Bitmap(ms);
            using var clip = RoundedRect(box, radius);
            var st = g.Save();
            g.SetClip(clip);
            double scale = Math.Min(box.Width / img.Width, box.Height / img.Height);
            float w = (float)(img.Width * scale);
            float h = (float)(img.Height * scale);
            g.DrawImage(img, box.X + (box.Width - w) / 2f, box.Y + (box.Height - h) / 2f, w, h);
            g.Restore(st);
            return true;
        }
        catch
        {
            return false;
        }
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

        float fontSize = isCorner ? box.Width * 0.64f : box.Width * 0.72f;
        using var font = new Font("Segoe Fluent Icons", fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var shadow = new SolidBrush(Color.FromArgb(95, 0, 0, 0));
        using var fg = new SolidBrush(Color.FromArgb(250, 255, 255, 255));
        g.DrawString(glyph, font, shadow, new RectangleF(box.X, box.Y + 2, box.Width, box.Height), fmt);
        g.DrawString(glyph, font, fg, box, fmt);
    }

    private static List<byte[]> CreateDemoThumbnails()
    {
        (Color C1, Color C2, string Glyph)[] specs =
        [
            (Color.FromArgb(59, 130, 246), Color.FromArgb(168, 85, 247), "\uE7FC"),
            (Color.FromArgb(16, 185, 129), Color.FromArgb(6, 182, 212),  "\uEB9F"),
            (Color.FromArgb(245, 158, 11), Color.FromArgb(239, 68, 68),  "\uE714"),
            (Color.FromArgb(99, 102, 241), Color.FromArgb(14, 165, 233), "\uE734"),
        ];

        var list = new List<byte[]>(4);
        foreach (var (c1, c2, glyph) in specs)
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
            list.Add(ms.ToArray());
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

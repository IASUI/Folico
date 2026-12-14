using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace Folico.Engine;

public enum FolderShellStyle
{
    FluentGlass,   // 0. Win11 官方云母玻璃
    ClassicSoft,   // 1. 半透明亚克力口袋
    MacSleek,      // 2. macOS 柔光流线
    DarkNeon,      // 3. 暗黑黑曜石极光
    VerticalCase,  // 4. 立式极简收藏盒
    CrystalFrame,  // 5. 通透悬浮玻璃框
    DualToneTab,   // 6. 双层撞色索引夹
    FlatBorder     // 7. 极简现代描边夹
}

public enum FolderPeekLayout
{
    CategoryOnly,  // 纯分类预设文件夹
    Grid4,         // 四宫格视窗（按实际数量自适应 1~4 张，绝不重复填坑）
    Hero1,         // 单图大封面探出
    Fan2,          // 双卡扇形展开（仅 1 张时自动退化为单图）
    Stack3,
    Feature3,
    Strip3,
    Polaroid1,
    FullBleed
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
/// 「文件夹样式工坊」现代 Fluent Design 2 2× 超采样精密分层渲染引擎 v4：
/// - 全程在 512×512 画布绘制后高质量 Bicubic 降采样至 256×256，边缘如原生 SVG 般零锯齿丝滑；
/// - 真正物理分层：独立后盖折耳矢量路径 → 夹层阴影与 1~4 张大视野缩略图 → 独立低位圆润前盖（露出 ~75% 缩略图视野，绝非死图一刀切）→ 10 枚现代 Fluent 2 彩色图标；
/// - 基于主/辅色直接推导纯净通透的明暗、顶边内发光与玻璃斜向高光，任何自定义颜色都清澈不发脏。
/// </summary>
public static class FolderStyleComposer
{
    private static readonly ConcurrentDictionary<string, byte[]?> EmbeddedAssetCache = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<FolderCategoryPreset> BuiltInCategoryPresets { get; } =
    [
        new("cat-game",  "游戏库",   "幻影紫 · 游戏手柄", new(FolderShellStyle.FluentGlass,  FolderPeekLayout.CategoryOnly, "#A78BFA", "#6D28D9", "game",  BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-video", "影视动画", "琥珀金 · 电影场记", new(FolderShellStyle.FluentGlass,     FolderPeekLayout.CategoryOnly, "#FBBF24", "#D97706", "video", BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-photo", "图片相册", "翡翠绿 · 风景画框", new(FolderShellStyle.ClassicSoft,  FolderPeekLayout.CategoryOnly, "#34D399", "#059669", "photo", BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-music", "无损音乐", "绯樱红 · 渐变音符", new(FolderShellStyle.FluentGlass,  FolderPeekLayout.CategoryOnly, "#FB7185", "#E11D48", "music", BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-tools", "装机工具", "宝石蓝 · 齿轮扳手", new(FolderShellStyle.ClassicSoft,  FolderPeekLayout.CategoryOnly, "#38BDF8", "#2563EB", "tools", BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-code",  "代码工程", "暗黑青 · 代码终端", new(FolderShellStyle.DarkNeon,     FolderPeekLayout.CategoryOnly, "#22D3EE", "#0891B2", "code",  BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-star",  "精选收藏", "鎏金星标", new(FolderShellStyle.FlatBorder, FolderPeekLayout.CategoryOnly, "#FCD34D", "#D97706", "star",  BadgeBackdrop: BadgeBackdropStyle.None)),
        new("cat-docs",  "归档资料", "极简蓝 · 书签文档", new(FolderShellStyle.FlatBorder,   FolderPeekLayout.CategoryOnly, "#60A5FA", "#3B82F6", "docs",  BadgeBackdrop: BadgeBackdropStyle.None)),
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

    private static Bitmap Render256(FolderStyleConfig style, IReadOnlyList<byte[]> thumbnails)
    {
        // 2× 超采样（512×512 精密绘制 -> 高质量降采样至 256×256），边缘极致丝滑零锯齿！
        using var hi = new Bitmap(512, 512, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(hi))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);
            g.ScaleTransform(2f, 2f); // 逻辑坐标继续用清晰的 256×256 空间，实际输出 512×512 超采样像素！

            RenderScene256(g, style, thumbnails);
        }

        var finalBmp = new Bitmap(256, 256, PixelFormat.Format32bppArgb);
        using (var fg = Graphics.FromImage(finalBmp))
        {
            fg.SmoothingMode = SmoothingMode.HighQuality;
            fg.InterpolationMode = InterpolationMode.HighQualityBicubic;
            fg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            fg.CompositingQuality = CompositingQuality.HighQuality;
            fg.Clear(Color.Transparent);
            fg.DrawImage(hi, new Rectangle(0, 0, 256, 256), new Rectangle(0, 0, 512, 512), GraphicsUnit.Pixel);
        }
        return finalBmp;
    }

    private static void RenderScene256(Graphics g, FolderStyleConfig style, IReadOnlyList<byte[]> thumbnails)
    {
        var primary = ParseHex(style.PrimaryColorHex, Color.FromArgb(56, 189, 248));
        var secondary = ParseHex(style.SecondaryColorHex, Color.FromArgb(29, 78, 216));

        var loadedThumbs = new List<Bitmap>();
        try
        {
            foreach (var raw in thumbnails.DistinctBy(t => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(t))).Take(4))
            {
                try
                {
                    using var ms = new MemoryStream(raw);
                    loadedThumbs.Add(new Bitmap(ms));
                }
                catch { }
            }

            bool isPeek = style.Layout != FolderPeekLayout.CategoryOnly && loadedThumbs.Count > 0;
            bool isVertical = style.ShellStyle == FolderShellStyle.VerticalCase;
            bool isCrystal = style.ShellStyle == FolderShellStyle.CrystalFrame;
            bool hasCustomBadge = !string.IsNullOrWhiteSpace(style.CustomBadgeImagePath) && File.Exists(style.CustomBadgeImagePath);
            bool hasBadge = hasCustomBadge || !string.Equals(style.BadgeKey, "none", StringComparison.OrdinalIgnoreCase);

            // 0. 柔和自然底部接触投影
            DrawSoftShadow(g, isVertical
                ? new RectangleF(46, 232, 164, 15)
                : isCrystal
                    ? new RectangleF(32, 224, 192, 16)
                    : new RectangleF(16, 222, 224, 18));

            // 1. 独立后盖层（带优雅顶耳、深色内腔与微弱高光）
            DrawBackPlate(g, style.ShellStyle, primary, secondary, isPeek);

            // 2. 夹层内容 + 独立前盖层
            if (!isPeek)
            {
                // 纯分类模式：标准 Fluent 2 优雅前盖 + 居中大号彩色 Fluent 2 图标
                DrawFrontCover(g, style.ShellStyle, primary, secondary, isLowLip: false, lipTopY: 0);
                if (hasBadge)
                {
                    var box = isVertical
                        ? new RectangleF(80, 78, 96, 96)
                        : isCrystal
                            ? new RectangleF(76, 76, 104, 104)
                            : new RectangleF(78, 92, 100, 100);
                    DrawStyledBadge(g, style, primary, box);
                }
            }
            else
            {
                // 透视缩略图模式：先画超大视野缩略图（露出 ~75% 区域），再覆盖真正独立设计的「低位圆润前盖」
                DrawAdaptivePeekThumbnails(g, style, loadedThumbs);

                if (!isVertical && !isCrystal)
                {
                    // 前盖真正压低到 y=174 (约底端 27% 高度)，带平滑圆角折耳/曲线与磨砂玻璃高光！
                    float lipY = style.Layout switch
                    {
                        FolderPeekLayout.FullBleed => 192f,
                        FolderPeekLayout.Feature3 or FolderPeekLayout.Grid4 => 178f,
                        _ => 168f
                    };
                    DrawFrontCover(g, style.ShellStyle, primary, secondary, isLowLip: true, lipTopY: lipY);
                }
                else if (isVertical)
                {
                    // 立式盒：盖一层清透斜向玻璃高光与左侧书脊光泽
                    DrawVerticalGlassOverlay(g, primary);
                }
                else if (isCrystal)
                {
                    // 透明水晶画框：最上层画通透高光内框与玻璃折光
                    DrawCrystalFrameForeground(g, primary, secondary);
                }

                if (hasBadge)
                {
                    DrawStyledBadge(g, style, primary, new RectangleF(172, 170, 74, 74));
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
    }

    // ==================== 第 1 层：8 款现代 Fluent 2 独立后盖 ====================
    private static void DrawBackPlate(Graphics g, FolderShellStyle shell, Color primary, Color secondary, bool isPeek)
    {
        if (shell == FolderShellStyle.VerticalCase)
        {
            // 立式现代收藏盒：主盒身 + 左侧磨砂书脊
            var body = new RectangleF(40, 16, 176, 224);
            using var path = CreateRoundedRect(body, 22);
            using var bg = new LinearGradientBrush(body, Lighten(primary, 0.06f), Darken(secondary, 0.14f), LinearGradientMode.ForwardDiagonal);
            g.FillPath(bg, path);

            // 左侧立体书脊
            var state = g.Save();
            g.SetClip(path);
            using var spine = new LinearGradientBrush(new RectangleF(40, 16, 28, 224), Darken(secondary, 0.25f), Darken(secondary, 0.08f), LinearGradientMode.Horizontal);
            g.FillRectangle(spine, 40, 16, 24, 224);
            using var spineHighlight = new Pen(Color.FromArgb(95, 255, 255, 255), 1.4f);
            g.DrawLine(spineHighlight, 64, 18, 64, 238);
            g.Restore(state);

            using var rim = new Pen(Color.FromArgb(120, 255, 255, 255), 1.5f);
            g.DrawPath(rim, path);
            return;
        }

        if (shell == FolderShellStyle.CrystalFrame)
        {
            // 通透悬浮玻璃画框（底托）
            var outer = new RectangleF(24, 24, 208, 208);
            using var outerPath = CreateRoundedRect(outer, 30);
            using var baseFill = new LinearGradientBrush(outer,
                Color.FromArgb(205, Lighten(primary, 0.28f)),
                Color.FromArgb(220, Darken(secondary, 0.05f)),
                LinearGradientMode.ForwardDiagonal);
            g.FillPath(baseFill, outerPath);

            var inner = new RectangleF(38, 38, 180, 180);
            using var innerPath = CreateRoundedRect(inner, 20);
            using var recess = new SolidBrush(Color.FromArgb(42, 15, 23, 42));
            g.FillPath(recess, innerPath);
            return;
        }

        // 标准现代宽比例文件夹后盖（优雅 Win11 曲线顶耳；透视模式下顶耳上移清晰可见！）
        using var backPath = CreateWin11BackFolderPath(
            left: 16, top: isPeek ? 22 : 38, right: 240, bottom: 232,
            tabWidth: shell == FolderShellStyle.MacSleek ? 82 : 88,
            tabHeight: shell == FolderShellStyle.MacSleek ? 20 : 24,
            cornerRadius: shell == FolderShellStyle.MacSleek ? 22 : 18);

        if (shell == FolderShellStyle.DarkNeon)
        {
            using var darkBg = new LinearGradientBrush(new RectangleF(16, 34, 224, 196),
                Color.FromArgb(255, 30, 35, 46), Color.FromArgb(255, 16, 20, 28), LinearGradientMode.Vertical);
            g.FillPath(darkBg, backPath);
            using var neonRim = new Pen(Color.FromArgb(165, primary), 1.8f);
            g.DrawPath(neonRim, backPath);
        }
        else if (shell == FolderShellStyle.FlatBorder)
        {
            using var airy = new LinearGradientBrush(new RectangleF(16, 34, 224, 196),
                Color.FromArgb(52, Lighten(primary, 0.22f)), Color.FromArgb(32, secondary), LinearGradientMode.ForwardDiagonal);
            g.FillPath(airy, backPath);
            using var stroke = new Pen(Color.FromArgb(225, primary), 3.0f);
            g.DrawPath(stroke, backPath);
        }
        else if (shell == FolderShellStyle.DualToneTab)
        {
            // 后盖耳标用鲜明高饱和主色，中间夹一层微探出的柔和乳白内页！
            using var tabBg = new LinearGradientBrush(new RectangleF(16, 34, 224, 196),
                Lighten(primary, 0.05f), secondary, LinearGradientMode.ForwardDiagonal);
            g.FillPath(tabBg, backPath);

            if (!isPeek)
            {
                using var sheetPath = CreateRoundedRect(new RectangleF(28, 66, 200, 148), 12);
                using var sheetBrush = new LinearGradientBrush(new RectangleF(28, 66, 200, 46),
                    Color.FromArgb(238, 255, 255, 255), Color.FromArgb(200, 238, 244, 252), LinearGradientMode.Vertical);
                g.FillPath(sheetBrush, sheetPath);
            }
        }
        else
        {
            // FluentGlass / ClassicSoft / MacSleek：后盖使用比前盖深一阶的纯净同色系渐变，营造天然立体纵深！
            var backTop = Darken(primary, 0.14f);
            var backBot = Darken(secondary, 0.20f);
            using var bg = new LinearGradientBrush(new RectangleF(16, 34, 224, 196), backTop, backBot, LinearGradientMode.Vertical);
            g.FillPath(bg, backPath);

            // 顶耳一缕极柔和的顶光边
            using var topEdge = new Pen(Color.FromArgb(95, 255, 255, 255), 1.3f);
            g.DrawPath(topEdge, backPath);

            // 非透视模式时，在后盖与前盖缝隙间加一片极薄的「洁白微光夹层页」（Win11 官方图标精髓！）
            if (!isPeek && (shell == FolderShellStyle.FluentGlass || shell == FolderShellStyle.ClassicSoft))
            {
                using var paperPath = CreateRoundedRect(new RectangleF(28, 70, 200, 60), 10);
                using var paperBrush = new LinearGradientBrush(new RectangleF(28, 70, 200, 32),
                    Color.FromArgb(215, 255, 255, 255), Color.FromArgb(145, 232, 240, 252), LinearGradientMode.Vertical);
                g.FillPath(paperBrush, paperPath);
            }
        }
    }

    // ==================== 第 3 层：8 款现代 Fluent 2 独立前盖（完整版 / 低位透视版） ====================
    private static void DrawFrontCover(Graphics g, FolderShellStyle shell, Color primary, Color secondary, bool isLowLip, float lipTopY)
    {
        if (shell == FolderShellStyle.VerticalCase || shell == FolderShellStyle.CrystalFrame) return;

        float left = shell == FolderShellStyle.ClassicSoft ? 12f : 16f;
        float right = shell == FolderShellStyle.ClassicSoft ? 244f : 240f;
        float bottom = 230f;
        float topY = isLowLip ? lipTopY : (shell == FolderShellStyle.FluentGlass ? 76f : 78f);
        float radius = shell == FolderShellStyle.MacSleek ? 20f : 17f;

        // 透视模式采用真正独立设计的「低位前盖几何路径」（绝非水平一刀切！）
        using var frontPath = shell == FolderShellStyle.ClassicSoft
            ? CreateFlaredPocketPath(left, topY, right, bottom, radius)
            : (!isLowLip && shell == FolderShellStyle.FluentGlass)
                ? CreateWin11SteppedFrontPath(left, topY, right, bottom, radius)
                : CreateRoundedRect(new RectangleF(left, topY, right - left, bottom - topY), radius);

        // 前盖落到后盖/缩略图上的极柔和顶部投影，让「夹层感」瞬间立起来
        using (var shPath = (GraphicsPath)frontPath.Clone())
        {
            using var m = new Matrix();
            m.Translate(0, -2.5f);
            shPath.Transform(m);
            using var shPen = new Pen(Color.FromArgb(isLowLip ? 52 : 34, 0, 0, 0), 4.5f);
            g.DrawPath(shPen, shPath);
        }

        var bounds = new RectangleF(left, topY, right - left, bottom - topY);

        if (shell == FolderShellStyle.DarkNeon)
        {
            int alpha = isLowLip ? 228 : 250;
            using var fill = new LinearGradientBrush(bounds,
                Color.FromArgb(alpha, 36, 42, 56),
                Color.FromArgb(alpha, 18, 22, 30),
                LinearGradientMode.ForwardDiagonal);
            g.FillPath(fill, frontPath);

            // 精致纤细的主色渐变高光描边（高级科技感）
            using var rimGrad = new LinearGradientBrush(bounds,
                Color.FromArgb(240, Lighten(primary, 0.25f)),
                Color.FromArgb(145, secondary),
                LinearGradientMode.ForwardDiagonal);
            using var neonPen = new Pen(rimGrad, 2.0f);
            g.DrawPath(neonPen, frontPath);

            // 顶部极淡氛围光带
            var st = g.Save();
            g.SetClip(frontPath);
            using var topGlow = new LinearGradientBrush(new RectangleF(left, topY, right - left, 22),
                Color.FromArgb(56, primary), Color.FromArgb(0, primary), LinearGradientMode.Vertical);
            g.FillRectangle(topGlow, left, topY, right - left, 22);
            g.Restore(st);
            return;
        }

        if (shell == FolderShellStyle.FlatBorder)
        {
            int alpha = isLowLip ? 198 : 215;
            using var fill = new LinearGradientBrush(bounds,
                Color.FromArgb(alpha, Blend(Color.White, primary, 0.16f)),
                Color.FromArgb(alpha, Blend(Color.White, secondary, 0.26f)),
                LinearGradientMode.ForwardDiagonal);
            g.FillPath(fill, frontPath);

            using var strokeGrad = new LinearGradientBrush(bounds, primary, secondary, LinearGradientMode.ForwardDiagonal);
            using var pen = new Pen(strokeGrad, 3.0f);
            g.DrawPath(pen, frontPath);
            return;
        }

        if (shell == FolderShellStyle.ClassicSoft)
        {
            // 亚克力半透明玻璃口袋：透视时故意保持 76% 磨砂透度，让缩略图下边缘若隐若现！
            int alpha = isLowLip ? 196 : 234;
            using var fill = new LinearGradientBrush(bounds,
                Color.FromArgb(alpha, Lighten(primary, 0.18f)),
                Color.FromArgb(Math.Min(255, alpha + 18), secondary),
                LinearGradientMode.ForwardDiagonal);
            g.FillPath(fill, frontPath);
            DrawGlassSheenAndRim(g, frontPath, bounds, topRimAlpha: 185, sheenAlpha: 56);
            return;
        }

        if (shell == FolderShellStyle.MacSleek)
        {
            // macOS 柔光流线：清透丝缎渐变 + 顶部精致柔光折痕
            int alpha = isLowLip ? 218 : 252;
            using var fill = new LinearGradientBrush(bounds,
                Color.FromArgb(alpha, Lighten(primary, 0.14f)),
                Color.FromArgb(alpha, Blend(primary, secondary, 0.65f)),
                LinearGradientMode.Vertical);
            g.FillPath(fill, frontPath);

            var st = g.Save();
            g.SetClip(frontPath);
            // 顶部两条苹果标志性的极细腻平行高光线
            using var p1 = new Pen(Color.FromArgb(140, 255, 255, 255), 1.6f);
            g.DrawLine(p1, left + 12, topY + 2, right - 12, topY + 2);
            using var p2 = new Pen(Color.FromArgb(45, 255, 255, 255), 1.2f);
            g.DrawLine(p2, left + 16, topY + 10, right - 16, topY + 10);
            // 左上柔和光斑
            using var glow = new LinearGradientBrush(bounds, Color.FromArgb(44, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.ForwardDiagonal);
            g.FillRectangle(glow, bounds);
            g.Restore(st);
            return;
        }

        if (shell == FolderShellStyle.DualToneTab)
        {
            // 撞色双层索引夹：前盖采用明快柔和渐变 + 底部一丝撞色装饰条
            int alpha = isLowLip ? 214 : 248;
            using var fill = new LinearGradientBrush(bounds,
                Color.FromArgb(alpha, Lighten(primary, 0.22f)),
                Color.FromArgb(alpha, Blend(primary, secondary, 0.55f)),
                LinearGradientMode.ForwardDiagonal);
            g.FillPath(fill, frontPath);
            DrawGlassSheenAndRim(g, frontPath, bounds, topRimAlpha: 165, sheenAlpha: 40);
            return;
        }

        // 默认：Win11 官方 Fluent Design 2 磨砂云母玻璃（最经典、最通透！）
        int fluentAlpha = isLowLip ? 212 : 248;
        using (var fill = new LinearGradientBrush(bounds,
            Color.FromArgb(fluentAlpha, Lighten(primary, 0.10f)),
            Color.FromArgb(fluentAlpha, secondary),
            LinearGradientMode.ForwardDiagonal))
        {
            g.FillPath(fill, frontPath);
        }
        DrawGlassSheenAndRim(g, frontPath, bounds, topRimAlpha: 175, sheenAlpha: 52);
    }

    private static void DrawGlassSheenAndRim(Graphics g, GraphicsPath clipPath, RectangleF bounds, int topRimAlpha, int sheenAlpha)
    {
        var st = g.Save();
        g.SetClip(clipPath);

        // 柔和的斜向磨砂玻璃扫光带（Fluent 2 标志性通透光泽）
        using var sheenPath = new GraphicsPath();
        float midX = bounds.X + bounds.Width * 0.56f;
        sheenPath.AddPolygon([
            new PointF(midX, bounds.Top - 4),
            new PointF(bounds.Right + 10, bounds.Top - 4),
            new PointF(bounds.Right + 10, bounds.Bottom + 4),
            new PointF(midX - bounds.Height * 0.42f, bounds.Bottom + 4)
        ]);
        using var sheenBrush = new LinearGradientBrush(
            new RectangleF(midX - 50, bounds.Top, bounds.Width * 0.65f, bounds.Height),
            Color.FromArgb(sheenAlpha, 255, 255, 255),
            Color.FromArgb(0, 255, 255, 255),
            LinearGradientMode.ForwardDiagonal);
        g.FillPath(sheenBrush, sheenPath);

        // 顶部柔和微光过渡带
        using var topFade = new LinearGradientBrush(
            new RectangleF(bounds.X, bounds.Top, bounds.Width, Math.Min(28f, bounds.Height)),
            Color.FromArgb(52, 255, 255, 255),
            Color.FromArgb(0, 255, 255, 255),
            LinearGradientMode.Vertical);
        g.FillRectangle(topFade, bounds.X, bounds.Top, bounds.Width, Math.Min(28f, bounds.Height));

        // 底部微暗收口增强立体厚度
        using var botFade = new LinearGradientBrush(
            new RectangleF(bounds.X, bounds.Bottom - 16, bounds.Width, 16),
            Color.FromArgb(0, 0, 0, 0),
            Color.FromArgb(36, 0, 0, 0),
            LinearGradientMode.Vertical);
        g.FillRectangle(botFade, bounds.X, bounds.Bottom - 16, bounds.Width, 16);

        g.Restore(st);

        // 细腻玻璃高光外描边
        using var rimGrad = new LinearGradientBrush(bounds,
            Color.FromArgb(topRimAlpha, 255, 255, 255),
            Color.FromArgb(24, 255, 255, 255),
            LinearGradientMode.Vertical);
        using var rimPen = new Pen(rimGrad, 1.5f);
        g.DrawPath(rimPen, clipPath);
    }

    private static void DrawVerticalGlassOverlay(Graphics g, Color primary)
    {
        var cover = new RectangleF(64, 16, 152, 224);
        using var path = CreateRoundedRect(cover, 20);
        var st = g.Save();
        g.SetClip(path);
        using var sheen = new GraphicsPath();
        sheen.AddPolygon([new PointF(140, 16), new PointF(216, 16), new PointF(216, 240), new PointF(92, 240)]);
        using var br = new LinearGradientBrush(cover, Color.FromArgb(42, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.ForwardDiagonal);
        g.FillPath(br, sheen);
        g.Restore(st);

        using var rim = new Pen(Color.FromArgb(115, 255, 255, 255), 1.4f);
        using var full = CreateRoundedRect(new RectangleF(40, 16, 176, 224), 22);
        g.DrawPath(rim, full);
    }

    private static void DrawCrystalFrameForeground(Graphics g, Color primary, Color secondary)
    {
        var outer = new RectangleF(24, 24, 208, 208);
        var inner = new RectangleF(38, 38, 180, 180);
        using var outerPath = CreateRoundedRect(outer, 30);
        using var innerPath = CreateRoundedRect(inner, 20);

        using var frameRim = new LinearGradientBrush(outer, Color.FromArgb(200, 255, 255, 255), Color.FromArgb(80, primary), LinearGradientMode.ForwardDiagonal);
        using var pOut = new Pen(frameRim, 2.2f);
        g.DrawPath(pOut, outerPath);

        using var pIn = new Pen(Color.FromArgb(145, 255, 255, 255), 1.5f);
        g.DrawPath(pIn, innerPath);
    }

    // ==================== 精密几何路径 ====================
    private static GraphicsPath CreateWin11BackFolderPath(float left, float top, float right, float bottom, float tabWidth, float tabHeight, float cornerRadius)
    {
        float r = cornerRadius;
        float d = r * 2f;
        float slopeStart = left + tabWidth;
        float slopeEnd = slopeStart + 24f;
        float bodyTop = top + tabHeight;

        var p = new GraphicsPath();
        p.AddArc(left, top, d, d, 180, 90);
        p.AddLine(left + r, top, slopeStart - 6, top);
        p.AddBezier(
            slopeStart - 6, top,
            slopeStart + 8, top,
            slopeEnd - 10, bodyTop,
            slopeEnd + 4, bodyTop);
        p.AddLine(slopeEnd + 4, bodyTop, right - r, bodyTop);
        p.AddArc(right - d, bodyTop, d, d, 270, 90);
        p.AddLine(right, bodyTop + r, right, bottom - r);
        p.AddArc(right - d, bottom - d, d, d, 0, 90);
        p.AddLine(right - r, bottom, left + r, bottom);
        p.AddArc(left, bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static GraphicsPath CreateWin11SteppedFrontPath(float left, float top, float right, float bottom, float cornerRadius)
    {
        // Win11 官方图标前盖标志性微阶梯曲线：左侧稍低、右侧优雅平滑上扬 8px！
        float r = cornerRadius;
        float d = r * 2f;
        float leftTop = top + 9f;
        float rightTop = top;
        float stepStart = left + 76f;
        float stepEnd = stepStart + 24f;

        var p = new GraphicsPath();
        p.AddArc(left, leftTop, d, d, 180, 90);
        p.AddLine(left + r, leftTop, stepStart - 4, leftTop);
        p.AddBezier(
            stepStart - 4, leftTop,
            stepStart + 10, leftTop,
            stepEnd - 10, rightTop,
            stepEnd + 4, rightTop);
        p.AddLine(stepEnd + 4, rightTop, right - r, rightTop);
        p.AddArc(right - d, rightTop, d, d, 270, 90);
        p.AddLine(right, rightTop + r, right, bottom - r);
        p.AddArc(right - d, bottom - d, d, d, 0, 90);
        p.AddLine(right - r, bottom, left + r, bottom);
        p.AddArc(left, bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static GraphicsPath CreateFlaredPocketPath(float left, float top, float right, float bottom, float cornerRadius)
    {
        // 微微向外张开的现代亚克力口袋造型（上宽下微收，极富立体包覆感！）
        float r = cornerRadius;
        float inset = 5f;
        var p = new GraphicsPath();
        p.AddArc(left, top, r * 2, r * 2, 180, 90);
        p.AddLine(left + r, top, right - r, top);
        p.AddArc(right - r * 2, top, r * 2, r * 2, 270, 90);
        p.AddLine(right, top + r, right - inset, bottom - r);
        p.AddArc(right - inset - r * 2, bottom - r * 2, r * 2, r * 2, 0, 90);
        p.AddLine(right - inset - r, bottom, left + inset + r, bottom);
        p.AddArc(left + inset, bottom - r * 2, r * 2, r * 2, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ==================== 第 2 层：75% 大视野自适应缩略图夹层 ====================
    private static void DrawAdaptivePeekThumbnails(Graphics g, FolderStyleConfig style, List<Bitmap> thumbs)
    {
        int n = thumbs.Count;
        bool border = style.DrawOpaqueThumbBorder;
        bool isVertical = style.ShellStyle == FolderShellStyle.VerticalCase;
        bool isCrystal = style.ShellStyle == FolderShellStyle.CrystalFrame;

        if (isVertical)
        {
            if (n == 1 || style.Layout == FolderPeekLayout.Hero1)
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(70, 26, 136, 204), 12, border);
            else
            {
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(70, 26, 136, 98), 10, border);
                DrawSmartThumbnail(g, thumbs[1], new RectangleF(70, 132, 136, 98), 10, border);
            }
            return;
        }

        if (isCrystal)
        {
            if (n == 1 || style.Layout == FolderPeekLayout.Hero1)
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(42, 42, 172, 172), 16, border);
            else if (n == 2)
            {
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(42, 46, 82, 164), 12, border);
                DrawSmartThumbnail(g, thumbs[1], new RectangleF(132, 46, 82, 164), 12, border);
            }
            else
            {
                DrawGridCells(g, thumbs, new RectangleF(42, 42, 172, 172), border);
            }
            return;
        }

        // 标准宽比例文件夹：大视野探出（顶部直达 y=14..24，底部自然伸入低位前盖之下，露出约 75% 视野！）
        switch (style.Layout)
        {
            case FolderPeekLayout.FullBleed:
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(19, 17, 218, 198), 14, border, true);
                return;
            case FolderPeekLayout.Polaroid1:
                var saved = g.Save();
                g.TranslateTransform(128, 107);
                g.RotateTransform(-7);
                g.TranslateTransform(-128, -107);
                if (!HasTransparentBackground(thumbs[0]))
                {
                    using var paper = new SolidBrush(Color.FromArgb(255, 255, 253, 248));
                    using var frame = CreateRoundedRect(new RectangleF(41, 12, 174, 191), 6);
                    g.FillPath(paper, frame);
                }
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(50, 21, 156, 139), 3, false);
                g.Restore(saved);
                return;
            case FolderPeekLayout.Feature3 when n >= 2:
                DrawSmartThumbnail(g, thumbs[0], new RectangleF(22, 25, 130, 166), 10, border, true);
                DrawSmartThumbnail(g, thumbs[1], new RectangleF(158, 25, 76, n == 2 ? 166 : 74), 8, border, true);
                if (n > 2) DrawSmartThumbnail(g, thumbs[2], new RectangleF(158, 105, 76, 86), 8, border, true);
                return;
            case FolderPeekLayout.Strip3 when n >= 2:
                int count = Math.Min(n, 3);
                float width = (212f - (count - 1) * 5f) / count;
                for (int i = 0; i < count; i++)
                    DrawSmartThumbnail(g, thumbs[i], new RectangleF(22 + i * (width + 5), 22, width, 172), 9, border, true);
                return;
        }
        if (style.Layout == FolderPeekLayout.Hero1 || n == 1)
        {
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(32, 14, 192, 192), 16, border, withDropShadow: true);
            return;
        }

        if (style.Layout == FolderPeekLayout.Fan2 || (style.Layout == FolderPeekLayout.Stack3 && n == 2))
        {
            DrawRotatedSmartThumbnail(g, thumbs[0], new RectangleF(24, 18, 136, 172), -8.5f, 14, border);
            DrawRotatedSmartThumbnail(g, thumbs[1], new RectangleF(96, 18, 136, 172), 8.5f, 14, border);
            return;
        }

        if (style.Layout == FolderPeekLayout.Stack3)
        {
            DrawSmartThumbnail(g, thumbs[2], new RectangleF(56, 10, 144, 148), 14, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[1], new RectangleF(40, 26, 176, 160), 16, border, withDropShadow: true);
            DrawSmartThumbnail(g, thumbs[0], new RectangleF(26, 44, 204, 162), 16, border, withDropShadow: true);
            return;
        }

        // Grid4：按 2 / 3 / 4 张大视野自适应排版，保留清晰文件夹顶耳轮廓，绝不留空或重复填坑
        DrawGridCells(g, thumbs, new RectangleF(26, 42, 204, 172), border);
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
        if (HasTransparentBackground(thumb))
        {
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
            using var sp = CreateRoundedRect(new RectangleF(target.X + 1.5f, target.Y + 3.5f, target.Width, target.Height), radius);
            using var sb = new SolidBrush(Color.FromArgb(46, 0, 0, 0));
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

    // ==================== 第 4 层：Fluent 2 彩色图标角标 + 5 种底图 ====================
    private static void DrawStyledBadge(Graphics g, FolderStyleConfig style, Color folderPrimary, RectangleF box)
    {
        DrawBadgeBackdrop(g, style, folderPrimary, box);

        float inset = style.BadgeBackdrop == BadgeBackdropStyle.None ? 2f : box.Width * 0.14f;
        var iconBox = new RectangleF(box.X + inset, box.Y + inset, box.Width - inset * 2f, box.Height - inset * 2f);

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

        var badgeBytes = GetBuiltInBadgePng(style.BadgeKey);
        if (badgeBytes is not null)
        {
            try
            {
                using var ms = new MemoryStream(badgeBytes);
                using var img = new Bitmap(ms);
                DrawContained(g, img, iconBox);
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
            using var sh = new SolidBrush(Color.FromArgb(52, 0, 0, 0));
            g.FillEllipse(sh, box.X + 2, box.Y + 4, box.Width, box.Height);
            using var br = new LinearGradientBrush(box, Color.FromArgb(228, 255, 255, 255), Color.FromArgb(185, 226, 232, 240), LinearGradientMode.ForwardDiagonal);
            g.FillEllipse(br, box);
            using var pen = new Pen(Color.FromArgb(230, 255, 255, 255), 1.6f);
            g.DrawEllipse(pen, box);
        }
        else if (style.BadgeBackdrop == BadgeBackdropStyle.SolidRounded)
        {
            using var path = CreateRoundedRect(box, box.Width * 0.28f);
            using var sh = new SolidBrush(Color.FromArgb(62, 0, 0, 0));
            using var shPath = CreateRoundedRect(new RectangleF(box.X + 2, box.Y + 4, box.Width, box.Height), box.Width * 0.28f);
            g.FillPath(sh, shPath);
            using var br = new SolidBrush(Color.FromArgb(238, bgCol));
            g.FillPath(br, path);
            using var pen = new Pen(Color.FromArgb(100, 255, 255, 255), 1.4f);
            g.DrawPath(pen, path);
        }
        else if (style.BadgeBackdrop == BadgeBackdropStyle.GlossMedallion)
        {
            using var sh = new SolidBrush(Color.FromArgb(68, 0, 0, 0));
            g.FillEllipse(sh, box.X + 2, box.Y + 4, box.Width, box.Height);
            using var br = new LinearGradientBrush(box, Lighten(bgCol, 0.24f), Darken(bgCol, 0.20f), LinearGradientMode.ForwardDiagonal);
            g.FillEllipse(br, box);
            using var pen = new Pen(Color.FromArgb(200, folderPrimary), 2.0f);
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
            CenterColor = Color.FromArgb(62, 0, 0, 0),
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

    private static Color Blend(Color a, Color b, float t) =>
        Color.FromArgb(255,
            (int)Math.Clamp(a.R + (b.R - a.R) * t, 0, 255),
            (int)Math.Clamp(a.G + (b.G - a.G) * t, 0, 255),
            (int)Math.Clamp(a.B + (b.B - a.B) * t, 0, 255));

    private static Color Lighten(Color c, float amount) =>
        Color.FromArgb(c.A, (int)(c.R + (255 - c.R) * amount), (int)(c.G + (255 - c.G) * amount), (int)(c.B + (255 - c.B) * amount));

    private static Color Darken(Color c, float amount) =>
        Color.FromArgb(c.A, (int)(c.R * (1 - amount)), (int)(c.G * (1 - amount)), (int)(c.B * (1 - amount)));
}

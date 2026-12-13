using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;

namespace Folico.Engine;

/// <summary>
/// 多特征视觉图像识别指纹（取代原版死板的 32x32 逐像素相减）：
/// 1. 透明边距自动裁剪归一化（免疫 1~6px 留白/边距偏移）
/// 2. 64-bit DCT 感知哈希 (pHash) — 抗缩放、抗锯齿、抗轻微亮度色偏
/// 3. 64-bit 梯度差分哈希 (dHash) — 捕捉边缘与结构特征
/// 4. HSV 色彩直方图余弦相似度 — 防止「形状像但颜色完全不同」误判
/// 5. 32x32 Alpha 透明轮廓 IoU — 区分异形图标与满框图
/// </summary>
public sealed record VisualSignature(
    ulong PHash,
    ulong DHash,
    float[] HsvHistogram,
    byte[] AlphaMask32
);

public static class VisualMatcher
{
    private const int HsvBins = 8 * 4 * 4; // 128 bins (H:8, S:4, V:4)

    public static VisualSignature ComputeFromPng(byte[] pngBytes)
    {
        using var ms = new MemoryStream(pngBytes);
        using var raw = new Bitmap(ms);
        return ComputeFromBitmap(raw);
    }

    public static VisualSignature ComputeFromIco(byte[] icoBytes)
    {
        var png = IcoCodec.ExtractBestPng(icoBytes);
        return ComputeFromPng(png);
    }

    public static VisualSignature ComputeFromBitmap(Bitmap raw)
    {
        using var trimmed = TrimTransparentBounds(raw);
        using var img32 = ResizeToSquare(trimmed, 32);

        ulong pHash = ComputeDctPHash(img32);
        ulong dHash = ComputeDHash(trimmed);
        var hsv = ComputeHsvHistogram(img32);
        var mask = ExtractAlphaMask32(img32);

        return new VisualSignature(pHash, dHash, hsv, mask);
    }

    /// <summary>
    /// 计算两个图标指纹的综合视觉相似度（0.0 ~ 1.0）。
    /// </summary>
    public static double ComputeSimilarity(VisualSignature a, VisualSignature b)
    {
        double pSim = 1.0 - BitOperations.PopCount(a.PHash ^ b.PHash) / 64.0;
        double dSim = 1.0 - BitOperations.PopCount(a.DHash ^ b.DHash) / 64.0;
        double colorSim = CosineSimilarity(a.HsvHistogram, b.HsvHistogram);
        double shapeSim = AlphaIoU(a.AlphaMask32, b.AlphaMask32);

        // 综合加权：结构感知(0.50) + 色彩分布(0.32) + 轮廓形态(0.18)
        double score = (pSim * 0.28) + (dSim * 0.22) + (colorSim * 0.32) + (shapeSim * 0.18);
        // 保护规则：如果色彩极度不符（<0.45），大幅惩罚，防止不同配色的同形图标误杀
        if (colorSim < 0.45) score *= 0.72;
        return Math.Clamp(score, 0.0, 1.0);
    }

    private static Bitmap TrimTransparentBounds(Bitmap src)
    {
        int w = src.Width, h = src.Height;
        int minX = w, minY = h, maxX = -1, maxY = -1;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (src.GetPixel(x, y).A > 18)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX || maxY < minY)
        {
            return new Bitmap(src);
        }

        int cw = maxX - minX + 1;
        int ch = maxY - minY + 1;
        var cropped = new Bitmap(cw, ch, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(cropped);
        g.Clear(Color.Transparent);
        g.DrawImage(src, new Rectangle(0, 0, cw, ch), new Rectangle(minX, minY, cw, ch), GraphicsUnit.Pixel);
        return cropped;
    }

    private static Bitmap ResizeToSquare(Bitmap src, int size)
    {
        var dst = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(dst);
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(Color.Transparent);
        g.DrawImage(src, 0, 0, size, size);
        return dst;
    }

    private static ulong ComputeDctPHash(Bitmap img32)
    {
        var gray = new double[32, 32];
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                var c = img32.GetPixel(x, y);
                double a = c.A / 255.0;
                double luma = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) * a;
                gray[y, x] = luma;
            }
        }

        // 计算左上 8x8 低频 DCT 系数
        var dct = new double[64];
        double sum = 0;
        int idx = 0;
        for (int u = 0; u < 8; u++)
        {
            for (int v = 0; v < 8; v++)
            {
                double val = 0;
                for (int y = 0; y < 32; y++)
                {
                    double cy = Math.Cos((2 * y + 1) * u * Math.PI / 64.0);
                    for (int x = 0; x < 32; x++)
                    {
                        val += gray[y, x] * cy * Math.Cos((2 * x + 1) * v * Math.PI / 64.0);
                    }
                }
                dct[idx] = val;
                if (idx > 0) sum += val;
                idx++;
            }
        }

        double avg = sum / 63.0;
        ulong hash = 0;
        for (int i = 0; i < 64; i++)
        {
            if (dct[i] > avg) hash |= (1UL << i);
        }
        return hash;
    }

    private static ulong ComputeDHash(Bitmap trimmed)
    {
        using var small = new Bitmap(9, 8, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);
            g.DrawImage(trimmed, 0, 0, 9, 8);
        }

        ulong hash = 0;
        int bit = 0;
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                var c1 = small.GetPixel(x, y);
                var c2 = small.GetPixel(x + 1, y);
                double l1 = (0.299 * c1.R + 0.587 * c1.G + 0.114 * c1.B) * (c1.A / 255.0);
                double l2 = (0.299 * c2.R + 0.587 * c2.G + 0.114 * c2.B) * (c2.A / 255.0);
                if (l1 > l2) hash |= (1UL << bit);
                bit++;
            }
        }
        return hash;
    }

    private static float[] ComputeHsvHistogram(Bitmap img32)
    {
        var hist = new float[HsvBins];
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                var c = img32.GetPixel(x, y);
                if (c.A < 24) continue;
                RgbToHsv(c.R, c.G, c.B, out double h, out double s, out double v);
                int hb = Math.Clamp((int)(h / 360.0 * 8.0), 0, 7);
                int sb = Math.Clamp((int)(s * 4.0), 0, 3);
                int vb = Math.Clamp((int)(v * 4.0), 0, 3);
                hist[hb * 16 + sb * 4 + vb] += c.A / 255f;
            }
        }
        return hist;
    }

    private static byte[] ExtractAlphaMask32(Bitmap img32)
    {
        var mask = new byte[32 * 32];
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                mask[y * 32 + x] = img32.GetPixel(x, y).A > 32 ? (byte)1 : (byte)0;
            }
        }
        return mask;
    }

    private static double CosineSimilarity(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        if (na == 0 && nb == 0) return 1.0;
        if (na == 0 || nb == 0) return 0.0;
        return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }

    private static double AlphaIoU(byte[] a, byte[] b)
    {
        int inter = 0, uni = 0;
        for (int i = 0; i < a.Length; i++)
        {
            bool ba = a[i] != 0;
            bool bb = b[i] != 0;
            if (ba && bb) inter++;
            if (ba || bb) uni++;
        }
        return uni == 0 ? 1.0 : (double)inter / uni;
    }

    private static void RgbToHsv(byte r, byte g, byte b, out double h, out double s, out double v)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf));
        double min = Math.Min(rf, Math.Min(gf, bf));
        double d = max - min;
        v = max;
        s = max == 0 ? 0 : d / max;
        if (d == 0) { h = 0; return; }
        if (max == rf) h = 60.0 * (((gf - bf) / d) % 6.0);
        else if (max == gf) h = 60.0 * (((bf - rf) / d) + 2.0);
        else h = 60.0 * (((rf - gf) / d) + 4.0);
        if (h < 0) h += 360.0;
    }
}

using System.Drawing;
using System.Drawing.Imaging;
using Folico.Engine;
using Xunit;

namespace Folico.Engine.Tests;

public class EngineTests
{
    [Fact]
    public void IcoCodec_OptimizeToPngIco_ProducesAllStandardPngFrames()
    {
        using var bmp = new Bitmap(256, 256, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            using var b = new SolidBrush(Color.FromArgb(255, 56, 189, 248));
            g.FillEllipse(b, 20, 20, 216, 216);
        }

        var ico = IcoCodec.ConvertBitmapToPngIco(bmp);
        var frames = IcoCodec.InspectFrames(ico);

        Assert.Equal(6, frames.Count);
        Assert.All(frames, f => Assert.True(f.IsPng));
        Assert.Equal(IcoCodec.StandardSizes, IcoCodec.ReadSizes(ico));
    }

    [Fact]
    public void DesktopIni_LosslessMerge_AndEmptyBrokenDetection()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "folico_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var iniPath = Path.Combine(tmp, "desktop.ini");
            File.WriteAllText(iniPath, "[.ShellClassInfo]\r\nInfoTip=CustomNote\r\n");

            var doc = DesktopIniDocument.Read(iniPath);
            Assert.False(doc.HasIconSettings);
            Assert.False(doc.IsEffectivelyEmpty);

            var updated = doc.WithIcon(FolderIconWriter.StableIconFileName, 0);
            File.WriteAllBytes(iniPath, updated);

            var doc2 = DesktopIniDocument.Read(iniPath);
            Assert.True(doc2.HasIconSettings);
            Assert.Equal(FolderIconWriter.StableIconFileName, doc2.IconReference);

            // Empty broken desktop.ini detection
            File.WriteAllText(iniPath, "[.ShellClassInfo]\r\n");
            var emptyDoc = DesktopIniDocument.Read(iniPath);
            Assert.False(emptyDoc.HasIconSettings);
            Assert.True(emptyDoc.IsEffectivelyEmpty);
            Assert.True(FolderIconWriter.TryCleanEmptyBrokenIni(tmp));
            Assert.False(File.Exists(iniPath));
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    [Fact]
    public void VisualMatcher_HandlesPaddingShift_AndDistinguishesDifferentColors()
    {
        byte[] MakeCirclePng(Color color, int pad)
        {
            using var bmp = new Bitmap(128, 128, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                using var b = new SolidBrush(color);
                g.FillEllipse(b, pad, pad, 128 - pad * 2, 128 - pad * 2);
            }
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }

        var blueTight = VisualMatcher.ComputeFromPng(MakeCirclePng(Color.DeepSkyBlue, 8));
        var bluePadded = VisualMatcher.ComputeFromPng(MakeCirclePng(Color.DeepSkyBlue, 22));
        var redTight = VisualMatcher.ComputeFromPng(MakeCirclePng(Color.Crimson, 8));

        double simSameWithPadding = VisualMatcher.ComputeSimilarity(blueTight, bluePadded);
        double simDiffColor = VisualMatcher.ComputeSimilarity(blueTight, redTight);

        Assert.True(simSameWithPadding >= 0.88, $"Expected >=0.88 for padded same icon, got {simSameWithPadding:F3}");
        Assert.True(simDiffColor < 0.70, $"Expected <0.70 for different color icon, got {simDiffColor:F3}");
    }

    [Fact]
    public void FolderStyleComposer_GeneratesValidPngIcoForAllLayouts()
    {
        using var bmp = new Bitmap(128, 128, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.MediumPurple);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        var sampleThumb = ms.ToArray();

        foreach (FolderPeekLayout layout in Enum.GetValues<FolderPeekLayout>())
        {
            var cfg = new FolderStyleConfig(FolderShellStyle.FluentGlass, layout, "#38BDF8", "#1D4ED8", "game");
            var ico = FolderStyleComposer.ComposeIco(cfg, [sampleThumb, sampleThumb, sampleThumb, sampleThumb]);
            var frames = IcoCodec.InspectFrames(ico);
            Assert.Equal(6, frames.Count);
            Assert.All(frames, f => Assert.True(f.IsPng));
        }

        // Verify all 8 shell styles & 8 demo thumbnails
        Assert.Equal(8, FolderStyleComposer.GetDemoThumbnails().Count);
        foreach (FolderShellStyle shell in Enum.GetValues<FolderShellStyle>())
        {
            var cfg = new FolderStyleConfig(shell, FolderPeekLayout.Grid4, "#A78BFA", "#5B21B6", "heart", BadgeBackdrop: BadgeBackdropStyle.GlossMedallion);
            var ico = FolderStyleComposer.ComposeIco(cfg, [sampleThumb]); // Single thumb should not fail or duplicate
            Assert.Equal(6, IcoCodec.InspectFrames(ico).Count);
        }
    }

    [Fact]
    public void ExclusionLibrary_StoresStandalonePngFiles_AndPersistsAcrossReload()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "folico_excl_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            using var bmp = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                using var b = new SolidBrush(Color.OrangeRed);
                g.FillRectangle(b, 8, 8, 48, 48);
            }
            var ico = IcoCodec.ConvertBitmapToPngIco(bmp);

            var lib1 = new ExclusionLibrary(tmp);
            var added = lib1.AddFromIco(null, ico);
            Assert.StartsWith("排除参考 #", added.Name);
            Assert.True(Directory.GetFiles(Path.Combine(tmp, "exclusions"), "custom-*.png").Length == 1);

            var lib2 = new ExclusionLibrary(tmp);
            var match = lib2.FindBestMatch(ico);
            Assert.NotNull(match);
            Assert.Equal(added.Id, match!.Entry.Id);
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }
}

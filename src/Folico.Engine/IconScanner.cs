using System.Drawing;

namespace Folico.Engine;

public sealed record IconCandidate(
    string SourcePath,
    string SourceLabel,
    byte[] OptimizedIcoBytes,
    int MaxPixelSize,
    bool IsExcluded,
    string? ExclusionName,
    double ExclusionSimilarity,
    int PriorityScore
);

public sealed record HarvestedThumb(
    string SourcePath,
    string Label,
    byte[] PngBytes
);

/// <summary>
/// 智能图标扫描器与「透视缩略图」内容抓取器：
/// - 支持 Windows 原生视频（mp4/mkv/webm/avi/mov/wmv）、图片（png/jpg/webp/avif/bmp）、子目录图标、非排除 EXE 图标；
/// - 内置反垃圾过滤（跳过游戏 _Data/纹理/UI 碎图/小图/极端长条图 + 视觉相似去重），只抓取最具代表性的高清内容。
/// </summary>
public sealed class IconScanner
{
    private static readonly string[] IgnoredExeKeywords =
    [
        "unins", "uninst", "setup", "install", "crashhandler", "unitycrashhandler",
        "redist", "vcredist", "dxsetup", "updater", "patcher", "helper", "ueprereq"
    ];

    private static readonly string[] IgnoredDirKeywords =
    [
        "bepinex", "monobleedingedge", "node_modules", ".git", "cache", "temp", "tmp",
        "logs", "backup", "redist", "shaders", "shader", "fonts", "font", "cursors",
        "tiles", "tileset", "sprites", "ui", "gui", "audio", "sound", "bgm", "se", "voice", "plugin"
    ];

    private static readonly string[] IgnoredFileKeywords =
    [
        "cursor", "font", "mask", "normal", "bump", "specular", "roughness", "metallic",
        "shadow", "glow", "particle", "tile", "btn_", "ui_", "icon_16", "icon_32", "splash_blank", "unins"
    ];

    private static readonly string[] PriorityCoverKeywords =
    [
        "cover", "poster", "folder", "keyart", "title", "thumb", "preview", "package", "box", "front"
    ];

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".avif"];
    private static readonly string[] VideoExtensions = [".mp4", ".mkv", ".webm", ".avi", ".mov", ".wmv", ".m4v"];

    public List<IconCandidate> ScanCandidates(string folderPath, ExclusionLibrary exclusions, CancellationToken ct = default)
    {
        var candidates = new List<IconCandidate>();
        if (!Directory.Exists(folderPath)) return candidates;

        var folderName = Path.GetFileName(folderPath.TrimEnd('\\', '/'));

        foreach (var icoPath in SafeEnumerateFiles(folderPath, "*.ico", maxDepth: 2))
        {
            ct.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(icoPath);
            if (FolderIconWriter.IsManagedIconFileName(fileName)) continue;
            try
            {
                var raw = File.ReadAllBytes(icoPath);
                var opt = IcoCodec.OptimizeToPngIco(raw);
                var maxSz = IcoCodec.ReadSizes(opt).DefaultIfEmpty(0).Max();
                var match = exclusions.FindBestMatch(opt);
                int score = 70 + (maxSz >= 256 ? 25 : maxSz >= 128 ? 15 : 0)
                            + (fileName.Contains(folderName, StringComparison.OrdinalIgnoreCase) ? 15 : 0);
                candidates.Add(new IconCandidate(
                    icoPath, fileName, opt, maxSz,
                    match is not null, match?.Entry.Name, match?.Similarity ?? 0, score));
            }
            catch { }
        }

        foreach (var exePath in SafeEnumerateFiles(folderPath, "*.exe", maxDepth: 2))
        {
            ct.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(exePath);
            var lower = fileName.ToLowerInvariant();
            if (IgnoredExeKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal))) continue;

            var extracted = IcoCodec.ExtractIconsFromExecutable(exePath, maxGroups: 3);
            foreach (var (gid, opt) in extracted)
            {
                ct.ThrowIfCancellationRequested();
                var maxSz = IcoCodec.ReadSizes(opt).DefaultIfEmpty(0).Max();
                var match = exclusions.FindBestMatch(opt);
                bool inRoot = string.Equals(Path.GetDirectoryName(exePath), folderPath, StringComparison.OrdinalIgnoreCase);
                int score = (inRoot ? 85 : 60)
                            + (maxSz >= 256 ? 25 : maxSz >= 128 ? 15 : 0)
                            + (Path.GetFileNameWithoutExtension(fileName).Equals(folderName, StringComparison.OrdinalIgnoreCase) ? 20 : 0);

                candidates.Add(new IconCandidate(
                    exePath, $"{fileName} ({gid})", opt, maxSz,
                    match is not null, match?.Entry.Name, match?.Similarity ?? 0, score));
            }
        }

        return candidates
            .OrderBy(c => c.IsExcluded ? 1 : 0)
            .ThenByDescending(c => c.PriorityScore)
            .ThenByDescending(c => c.MaxPixelSize)
            .ToList();
    }

    public IconCandidate? FindBestNonExcluded(string folderPath, ExclusionLibrary exclusions, CancellationToken ct = default)
        => ScanCandidates(folderPath, exclusions, ct).FirstOrDefault(c => !c.IsExcluded);

    public List<byte[]> HarvestInnerThumbnails(string folderPath, ExclusionLibrary exclusions, FolderIconWriter writer, int maxCount = 4)
        => HarvestInnerThumbnailsDetailed(folderPath, exclusions, writer, maxCount).Select(t => t.PngBytes).ToList();

    /// <summary>
    /// 智能抓取目标目录最具代表性的 1~4 张高清缩略图（支持视频、图片、子目录图标与 EXE 图标，自动过滤碎图与视觉去重）。
    /// </summary>
    public List<HarvestedThumb> HarvestInnerThumbnailsDetailed(string folderPath, ExclusionLibrary exclusions, FolderIconWriter writer, int maxCount = 4)
    {
        var chosen = new List<HarvestedThumb>();
        var chosenSigs = new List<VisualSignature>();
        if (!Directory.Exists(folderPath)) return chosen;

        bool TryAddUnique(string path, string label, byte[] pngBytes)
        {
            try
            {
                var sig = VisualMatcher.ComputeFromPng(pngBytes);
                // 视觉去重：避免同系列几乎一样的图占满 4 格
                if (chosenSigs.Any(s => VisualMatcher.ComputeSimilarity(s, sig) > 0.92))
                    return false;
                chosenSigs.Add(sig);
                chosen.Add(new HarvestedThumb(path, label, pngBytes));
                return true;
            }
            catch { return false; }
        }

        // 1. 优先收集直接子目录已设置的自定义图标（分类总目录/游戏库最佳来源）
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(folderPath).OrderByDescending(Directory.GetLastWriteTime))
            {
                if (chosen.Count >= maxCount) return chosen;
                if (IsJunkDirectory(Path.GetFileName(sub))) continue;
                var insp = writer.Inspect(sub);
                if (insp.HasIcon && !string.IsNullOrEmpty(insp.ResolvedIconPath) && File.Exists(insp.ResolvedIconPath))
                {
                    try
                    {
                        var png = IcoCodec.ExtractBestPng(File.ReadAllBytes(insp.ResolvedIconPath));
                        TryAddUnique(insp.ResolvedIconPath, Path.GetFileName(sub), png);
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 2. 收集目录内的有效高清图片与视频缩略图（按“封面关键词 > 视频 > 顶层大图 > 子层大图”排序）
        var mediaCandidates = new List<(string Path, int Score, bool IsVideo)>();
        foreach (var file in SafeEnumerateFiles(folderPath, "*.*", maxDepth: 2))
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            bool isImg = ImageExtensions.Contains(ext);
            bool isVid = VideoExtensions.Contains(ext);
            if (!isImg && !isVid) continue;

            var nameLower = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            if (IgnoredFileKeywords.Any(k => nameLower.Contains(k, StringComparison.Ordinal))) continue;

            try
            {
                var fi = new FileInfo(file);
                if (isImg && fi.Length is < 8 * 1024 or > 30 * 1024 * 1024) continue;
                if (isVid && fi.Length < 64 * 1024) continue;

                bool inRoot = string.Equals(Path.GetDirectoryName(file), folderPath, StringComparison.OrdinalIgnoreCase);
                int score = (inRoot ? 60 : 30)
                            + (PriorityCoverKeywords.Any(k => nameLower.Contains(k, StringComparison.Ordinal)) ? 50 : 0)
                            + (isVid ? 25 : 15)
                            + (int)Math.Min(20, fi.Length / (100 * 1024));
                mediaCandidates.Add((file, score, isVid));
            }
            catch { }
        }

        foreach (var item in mediaCandidates.OrderByDescending(m => m.Score))
        {
            if (chosen.Count >= maxCount) return chosen;
            byte[]? png = null;
            if (item.IsVideo || item.Path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) || item.Path.EndsWith(".avif", StringComparison.OrdinalIgnoreCase))
            {
                png = ShellThumbnailExtractor.TryExtractThumbnailPng(item.Path, 256);
            }
            else
            {
                png = TryLoadCleanImagePng(item.Path) ?? ShellThumbnailExtractor.TryExtractThumbnailPng(item.Path, 256);
            }

            if (png is not null)
            {
                TryAddUnique(item.Path, Path.GetFileName(item.Path), png);
            }
        }

        // 3. 若仍不足，补充非排除的 EXE/ICO 图标（包括直接子文件夹里的主程序图标）
        if (chosen.Count < maxCount)
        {
            foreach (var cand in ScanCandidates(folderPath, exclusions).Where(c => !c.IsExcluded))
            {
                if (chosen.Count >= maxCount) break;
                try
                {
                    var png = IcoCodec.ExtractBestPng(cand.OptimizedIcoBytes);
                    TryAddUnique(cand.SourcePath, cand.SourceLabel, png);
                }
                catch { }
            }
        }

        return chosen;
    }

    private static byte[]? TryLoadCleanImagePng(string path)
    {
        try
        {
            using var img = new Bitmap(path);
            // 过滤过小 UI 图标与极端长条图
            if (img.Width < 96 || img.Height < 96) return null;
            double ratio = (double)Math.Max(img.Width, img.Height) / Math.Min(img.Width, img.Height);
            if (ratio > 3.0) return null;

            using var sq = IcoCodec.RenderCenteredSquare(img, 256);
            using var ms = new MemoryStream();
            sq.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static bool IsJunkDirectory(string dirName)
    {
        if (string.IsNullOrEmpty(dirName) || dirName.StartsWith('.')) return true;
        var lower = dirName.ToLowerInvariant();
        if (lower.EndsWith("_data", StringComparison.Ordinal)) return true;
        return IgnoredDirKeywords.Any(k => lower.Equals(k, StringComparison.Ordinal) || lower.Contains(k, StringComparison.Ordinal));
    }

    private static IEnumerable<string> SafeEnumerateFiles(string root, string pattern, int maxDepth)
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            var (dir, depth) = stack.Pop();
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly); }
            catch { continue; }

            foreach (var f in files) yield return f;

            if (depth + 1 < maxDepth)
            {
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        if (IsJunkDirectory(Path.GetFileName(sub))) continue;
                        stack.Push((sub, depth + 1));
                    }
                }
                catch { }
            }
        }
    }
}

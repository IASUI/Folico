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

/// <summary>
/// 游戏/目标文件夹图标智能扫描器与内部缩略图抓取器。
/// </summary>
public sealed class IconScanner
{
    private static readonly string[] IgnoredExeKeywords =
    [
        "unins", "uninst", "setup", "install", "crashhandler", "unitycrashhandler",
        "redist", "vcredist", "dxsetup", "updater", "patcher", "helper", "ueprereq"
    ];

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    public List<IconCandidate> ScanCandidates(string folderPath, ExclusionLibrary exclusions, CancellationToken ct = default)
    {
        var candidates = new List<IconCandidate>();
        if (!Directory.Exists(folderPath)) return candidates;

        var folderName = Path.GetFileName(folderPath.TrimEnd('\\', '/'));

        // 1. 先扫描顶层及一级子目录中的独立 .ico（排除隐藏的托管图标）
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

        // 2. 扫描顶层及一级子目录中的 .exe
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

    /// <summary>
    /// 为「透视缩略图文件夹」自动抓取文件夹内最具代表性的 1~4 张 PNG 图像（优先子目录图标、目录图片、非排除 EXE 图标）。
    /// </summary>
    public List<byte[]> HarvestInnerThumbnails(string folderPath, ExclusionLibrary exclusions, FolderIconWriter writer, int maxCount = 4)
    {
        var results = new List<byte[]>();
        if (!Directory.Exists(folderPath)) return results;

        // 1. 优先读取直接子文件夹已设置的清晰图标（非常适合总分类目录，如“游戏库”“相册合集”）
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(folderPath).OrderByDescending(Directory.GetLastWriteTime))
            {
                if (results.Count >= maxCount) return results;
                var insp = writer.Inspect(sub);
                if (insp.HasIcon && !string.IsNullOrEmpty(insp.ResolvedIconPath) && File.Exists(insp.ResolvedIconPath))
                {
                    try
                    {
                        var bytes = File.ReadAllBytes(insp.ResolvedIconPath);
                        results.Add(IcoCodec.ExtractBestPng(bytes));
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 2. 扫描目录内图片文件（PNG/JPG/WebP/BMP）
        foreach (var file in SafeEnumerateFiles(folderPath, "*.*", maxDepth: 2))
        {
            if (results.Count >= maxCount) return results;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (!ImageExtensions.Contains(ext)) continue;
            try
            {
                var fi = new FileInfo(file);
                if (fi.Length is < 2048 or > 20 * 1024 * 1024) continue;
                results.Add(File.ReadAllBytes(file));
            }
            catch { }
        }

        // 3. 若仍不足，补充目录内非排除 EXE/ICO 图标
        if (results.Count < maxCount)
        {
            foreach (var cand in ScanCandidates(folderPath, exclusions).Where(c => !c.IsExcluded))
            {
                if (results.Count >= maxCount) break;
                try { results.Add(IcoCodec.ExtractBestPng(cand.OptimizedIcoBytes)); } catch { }
            }
        }

        return results;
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
                        var name = Path.GetFileName(sub);
                        if (name.StartsWith('.') || name.Equals("BepInEx", StringComparison.OrdinalIgnoreCase)) continue;
                        stack.Push((sub, depth + 1));
                    }
                }
                catch { }
            }
        }
    }
}

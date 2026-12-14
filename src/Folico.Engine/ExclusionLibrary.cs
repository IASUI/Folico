using System.Security.Cryptography;
using System.Text.Json;

namespace Folico.Engine;

public sealed record IconExclusionEntry(string Id, string Name, bool IsBuiltIn, bool IsEnabled, byte[] PreviewPng);

public sealed record ExclusionMatchResult(IconExclusionEntry Entry, double Similarity);

/// <summary>
/// 智能视觉排除库（重构为独立 PNG 文件 + 极简元数据 JSON）：
/// - 自定义参考图以独立文件保存在 <DataDir>\exclusions\<hash>.png，不依赖原路径、不绑定原文件名；
/// - exclusions.json 仅保存轻量元数据与 Strictness，自动无损迁移旧版 Base64 icon-exclusions.json。
/// </summary>
public sealed class ExclusionLibrary
{
    private sealed record CustomMeta(string Id, string Name, bool IsEnabled, string FileName);
    private sealed record ModernState(string[]? DisabledBuiltIns, CustomMeta[]? CustomItems, double? Strictness);
    private sealed record LegacyState(string[]? DisabledBuiltIns, IconExclusionEntry[]? CustomEntries, double? Strictness);

    private readonly string? _dataDir;
    private readonly string? _imagesDir;
    private readonly string? _modernPath;
    private readonly string? _legacyPath;
    private readonly object _gate = new();
    private List<IconExclusionEntry> _entries = [];
    private List<(IconExclusionEntry Entry, VisualSignature Sig)> _compiled = [];
    private double _strictness = 0.85;

    public double Strictness
    {
        get { lock (_gate) return _strictness; }
        set
        {
            lock (_gate)
            {
                _strictness = Math.Clamp(value, 0.70, 0.96);
                SaveLocked();
            }
        }
    }

    public ExclusionLibrary(string? dataDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(dataDirectory))
        {
            _dataDir = Path.GetFullPath(dataDirectory);
            _imagesDir = Path.Combine(_dataDir, "exclusions");
            _modernPath = Path.Combine(_dataDir, "exclusions.json");
            _legacyPath = Path.Combine(_dataDir, "icon-exclusions.json");
        }

        _entries = LoadBuiltInEntries();
        LoadFromDisk();
        RebuildIndex();
    }

    public IReadOnlyList<IconExclusionEntry> GetEntries()
    {
        lock (_gate) return _entries.ToList();
    }

    public ExclusionMatchResult? FindBestMatch(byte[] icoBytes, bool enabledOnly = true)
    {
        VisualSignature sig;
        try { sig = VisualMatcher.ComputeFromIco(icoBytes); }
        catch { return null; }

        return FindBestMatchBySignature(sig, enabledOnly);
    }

    public ExclusionMatchResult? FindBestMatchFromPng(byte[] pngBytes, bool enabledOnly = true)
    {
        VisualSignature sig;
        try { sig = VisualMatcher.ComputeFromPng(pngBytes); }
        catch { return null; }

        return FindBestMatchBySignature(sig, enabledOnly);
    }

    private ExclusionMatchResult? FindBestMatchBySignature(VisualSignature sig, bool enabledOnly)
    {
        double threshold;
        List<(IconExclusionEntry Entry, VisualSignature Sig)> snapshot;
        lock (_gate)
        {
            threshold = _strictness;
            snapshot = _compiled.ToList();
        }

        ExclusionMatchResult? best = null;
        foreach (var (entry, refSig) in snapshot)
        {
            if (enabledOnly && !entry.IsEnabled) continue;
            double sim = VisualMatcher.ComputeSimilarity(sig, refSig);
            if (sim >= threshold && (best is null || sim > best.Similarity))
            {
                best = new ExclusionMatchResult(entry, sim);
            }
        }
        return best;
    }

    public IconExclusionEntry AddFromIco(string? name, byte[] icoBytes)
    {
        var png = IcoCodec.ExtractBestPng(icoBytes);
        return AddFromPng(name, png);
    }

    public IconExclusionEntry AddFromPng(string? name, byte[] pngBytes)
    {
        _ = VisualMatcher.ComputeFromPng(pngBytes);
        var hash = Convert.ToHexString(SHA256.HashData(pngBytes))[..16].ToLowerInvariant();
        var id = "custom-" + hash;

        lock (_gate)
        {
            var existingIdx = _entries.FindIndex(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            var cleanName = string.IsNullOrWhiteSpace(name)
                ? $"排除参考 #{_entries.Count(e => !e.IsBuiltIn) + 1}"
                : name.Trim();

            if (existingIdx >= 0)
            {
                var updated = _entries[existingIdx] with { IsEnabled = true };
                _entries[existingIdx] = updated;
                RebuildIndex();
                SaveLocked();
                return updated;
            }

            if (_imagesDir is not null)
            {
                Directory.CreateDirectory(_imagesDir);
                File.WriteAllBytes(Path.Combine(_imagesDir, $"{id}.png"), pngBytes);
            }

            var added = new IconExclusionEntry(id, cleanName, IsBuiltIn: false, IsEnabled: true, PreviewPng: pngBytes);
            _entries.Add(added);
            RebuildIndex();
            SaveLocked();
            return added;
        }
    }

    public void SetEnabled(string id, bool enabled)
    {
        lock (_gate)
        {
            int idx = _entries.FindIndex(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return;
            _entries[idx] = _entries[idx] with { IsEnabled = enabled };
            RebuildIndex();
            SaveLocked();
        }
    }

    public bool RemoveCustom(string id)
    {
        lock (_gate)
        {
            int removed = _entries.RemoveAll(e => !e.IsBuiltIn && e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                if (_imagesDir is not null)
                {
                    var imgPath = Path.Combine(_imagesDir, $"{id}.png");
                    try { if (File.Exists(imgPath)) File.Delete(imgPath); } catch { }
                }
                RebuildIndex();
                SaveLocked();
                return true;
            }
            return false;
        }
    }

    private static List<IconExclusionEntry> LoadBuiltInEntries()
    {
        var asm = typeof(ExclusionLibrary).Assembly;
        var list = new List<IconExclusionEntry>();
        foreach (var resName in asm.GetManifestResourceNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (!resName.Contains(".DefaultIcons.", StringComparison.Ordinal) || !resName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                continue;

            using var stream = asm.GetManifestResourceStream(resName);
            if (stream is null) continue;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var png = ms.ToArray();

            string kind = resName.Contains("Unity", StringComparison.OrdinalIgnoreCase) ? "Unity 默认图标"
                : resName.Contains("Unreal", StringComparison.OrdinalIgnoreCase) ? "Unreal 默认图标"
                : "Flash / 通用引擎图标";
            int marker = resName.IndexOf(".DefaultIcons.", StringComparison.Ordinal) + 14;
            string id = "builtin-" + resName[marker..^4].ToLowerInvariant();
            list.Add(new IconExclusionEntry(id, kind, IsBuiltIn: true, IsEnabled: true, PreviewPng: png));
        }
        return list;
    }

    private void LoadFromDisk()
    {
        if (_modernPath is not null && File.Exists(_modernPath))
        {
            try
            {
                var state = JsonSerializer.Deserialize<ModernState>(File.ReadAllText(_modernPath));
                if (state is not null)
                {
                    if (state.Strictness is >= 0.70 and <= 0.96) _strictness = state.Strictness.Value;
                    ApplyDisabledBuiltIns(state.DisabledBuiltIns);
                    foreach (var meta in state.CustomItems ?? [])
                    {
                        if (_imagesDir is null) continue;
                        var imgPath = Path.Combine(_imagesDir, meta.FileName);
                        if (!File.Exists(imgPath)) continue;
                        var png = File.ReadAllBytes(imgPath);
                        if (_entries.Any(e => e.Id.Equals(meta.Id, StringComparison.OrdinalIgnoreCase))) continue;
                        _entries.Add(new IconExclusionEntry(meta.Id, meta.Name, false, meta.IsEnabled, png));
                    }
                    return;
                }
            }
            catch { }
        }

        // 自动无损迁移旧版 Base64 icon-exclusions.json -> 独立 PNG 文件 + 轻量 exclusions.json
        if (_legacyPath is not null && File.Exists(_legacyPath))
        {
            try
            {
                var legacy = JsonSerializer.Deserialize<LegacyState>(File.ReadAllText(_legacyPath));
                if (legacy is null) return;
                if (legacy.Strictness is >= 0.70 and <= 0.96) _strictness = legacy.Strictness.Value;
                ApplyDisabledBuiltIns(legacy.DisabledBuiltIns);

                if (_imagesDir is not null) Directory.CreateDirectory(_imagesDir);
                int idx = 1;
                foreach (var c in legacy.CustomEntries ?? [])
                {
                    if (c.PreviewPng is null || c.PreviewPng.Length == 0) continue;
                    var hash = Convert.ToHexString(SHA256.HashData(c.PreviewPng))[..16].ToLowerInvariant();
                    var id = "custom-" + hash;
                    if (_entries.Any(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
                    if (_imagesDir is not null)
                    {
                        File.WriteAllBytes(Path.Combine(_imagesDir, $"{id}.png"), c.PreviewPng);
                    }
                    var name = string.IsNullOrWhiteSpace(c.Name) ? $"排除参考 #{idx++}" : c.Name.Trim();
                    _entries.Add(new IconExclusionEntry(id, name, false, c.IsEnabled, c.PreviewPng));
                }
                SaveLocked();
            }
            catch { }
        }
    }

    private void ApplyDisabledBuiltIns(string[]? disabledIds)
    {
        var disabled = (disabledIds ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].IsBuiltIn && disabled.Contains(_entries[i].Id))
            {
                _entries[i] = _entries[i] with { IsEnabled = false };
            }
        }
    }

    private void RebuildIndex()
    {
        var list = new List<(IconExclusionEntry, VisualSignature)>(_entries.Count);
        foreach (var e in _entries)
        {
            try { list.Add((e, VisualMatcher.ComputeFromPng(e.PreviewPng))); } catch { }
        }
        _compiled = list;
    }

    private void SaveLocked()
    {
        if (_modernPath is null || _imagesDir is null) return;
        try
        {
            Directory.CreateDirectory(_imagesDir);
            var disabled = _entries.Where(e => e.IsBuiltIn && !e.IsEnabled).Select(e => e.Id).ToArray();
            var customMetas = new List<CustomMeta>();
            foreach (var e in _entries.Where(x => !x.IsBuiltIn))
            {
                var fn = $"{e.Id}.png";
                var imgPath = Path.Combine(_imagesDir, fn);
                if (!File.Exists(imgPath)) File.WriteAllBytes(imgPath, e.PreviewPng);
                customMetas.Add(new CustomMeta(e.Id, e.Name, e.IsEnabled, fn));
            }
            var json = JsonSerializer.Serialize(new ModernState(disabled, customMetas.ToArray(), _strictness),
                new JsonSerializerOptions { WriteIndented = true });
            var tmp = _modernPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _modernPath, overwrite: true);
        }
        catch { }
    }
}

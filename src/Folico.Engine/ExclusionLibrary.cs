using System.Security.Cryptography;
using System.Text.Json;

namespace Folico.Engine;

public sealed record IconExclusionEntry(string Id, string Name, bool IsBuiltIn, bool IsEnabled, byte[] PreviewPng);

public sealed record ExclusionMatchResult(IconExclusionEntry Entry, double Similarity);

/// <summary>
/// 智能视觉排除库（100% 兼容旧版 data\icon-exclusions.json 格式，升级为多特征视觉感知匹配 + 可调严格度）。
/// </summary>
public sealed class ExclusionLibrary
{
    private sealed record PersistedState(string[]? DisabledBuiltIns, IconExclusionEntry[]? CustomEntries, double? Strictness);

    private readonly string? _filePath;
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
        _filePath = string.IsNullOrWhiteSpace(dataDirectory)
            ? null
            : Path.Combine(Path.GetFullPath(dataDirectory), "icon-exclusions.json");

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

    public IconExclusionEntry AddFromIco(string name, byte[] icoBytes)
    {
        var png = IcoCodec.ExtractBestPng(icoBytes);
        return AddFromPng(name, png);
    }

    public IconExclusionEntry AddFromPng(string name, byte[] pngBytes)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请输入参考图名称。");
        _ = VisualMatcher.ComputeFromPng(pngBytes);
        var id = "custom-" + Convert.ToHexString(SHA256.HashData(pngBytes))[..16].ToLowerInvariant();

        lock (_gate)
        {
            var existingIdx = _entries.FindIndex(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
            {
                var updated = _entries[existingIdx] with { IsEnabled = true, Name = name.Trim() };
                _entries[existingIdx] = updated;
                RebuildIndex();
                SaveLocked();
                return updated;
            }

            var added = new IconExclusionEntry(id, name.Trim(), IsBuiltIn: false, IsEnabled: true, PreviewPng: pngBytes);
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
        if (_filePath is null || !File.Exists(_filePath)) return;
        try
        {
            var state = JsonSerializer.Deserialize<PersistedState>(File.ReadAllText(_filePath));
            if (state is null) return;
            if (state.Strictness is >= 0.70 and <= 0.96) _strictness = state.Strictness.Value;

            var disabled = (state.DisabledBuiltIns ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].IsBuiltIn && disabled.Contains(_entries[i].Id))
                {
                    _entries[i] = _entries[i] with { IsEnabled = false };
                }
            }

            foreach (var c in state.CustomEntries ?? [])
            {
                if (c.PreviewPng is null || c.PreviewPng.Length == 0 || string.IsNullOrWhiteSpace(c.Name)) continue;
                if (_entries.Any(e => e.Id.Equals(c.Id, StringComparison.OrdinalIgnoreCase))) continue;
                _entries.Add(c with { IsBuiltIn = false });
            }
        }
        catch { }
    }

    private void RebuildIndex()
    {
        var list = new List<(IconExclusionEntry, VisualSignature)>(_entries.Count);
        foreach (var e in _entries)
        {
            try
            {
                list.Add((e, VisualMatcher.ComputeFromPng(e.PreviewPng)));
            }
            catch { }
        }
        _compiled = list;
    }

    private void SaveLocked()
    {
        if (_filePath is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var disabled = _entries.Where(e => e.IsBuiltIn && !e.IsEnabled).Select(e => e.Id).ToArray();
            var custom = _entries.Where(e => !e.IsBuiltIn).ToArray();
            var json = JsonSerializer.Serialize(new PersistedState(disabled, custom, _strictness),
                new JsonSerializerOptions { WriteIndented = true });
            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch { }
    }
}

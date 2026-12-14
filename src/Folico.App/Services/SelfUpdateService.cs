using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Folico.App;

/// <summary>
/// 双通道（Stable / Beta）零 GitHub API 限流安全自更新服务：
/// - Stable 通道走 github.com/.../releases/latest 302 重定向；
/// - Beta 通道走 github.com/.../releases.atom 订阅源（绝不触碰 api.github.com 60次/小时限流）；
/// - 尊重 Windows 系统代理，自动识别 Portable / Standalone 安装形态；
/// - 更新脚本显式使用独立临时工作目录，杜绝占用锁死 app\，启动时自动清理残留。
/// </summary>
public static class SelfUpdateService
{
    public const string RepoOwner = "IASUI";
    public const string RepoName = "Folico";

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        UseProxy = true,
        AllowAutoRedirect = true
    })
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    static SelfUpdateService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Folico/1.0");
    }

    public static void CleanupResidualUpdateTemp(string cacheDir)
    {
        try
        {
            if (!Directory.Exists(cacheDir)) return;
            foreach (var d in Directory.EnumerateDirectories(cacheDir, "update_*"))
            {
                try { Directory.Delete(d, true); } catch { }
            }
        }
        catch { }
    }

    /// <summary>
    /// 启动时同步刷新 Windows「已安装的应用」列表中的 DisplayName 与 DisplayVersion，避免应用内自更新后仍显示首次安装时的旧版本号。
    /// </summary>
    public static void SyncUninstallRegistryVersion(string currentVersion)
    {
        try
        {
            const string uninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{8D6B2A1E-9C4F-4E7A-B102-F011C0000001}_is1";
            using var key = Registry.CurrentUser.OpenSubKey(uninstallSubKey, writable: true);
            if (key is null) return;
            key.SetValue("DisplayName", "Folico", RegistryValueKind.String);
            key.SetValue("DisplayVersion", currentVersion.TrimStart('v', 'V'), RegistryValueKind.String);
        }
        catch { }
    }

    public static async Task<AppUpdateInfo> CheckUpdateAsync(string currentVersion, string channel, string installRoot)
    {
        bool allowBeta = string.Equals(channel, "Beta", StringComparison.OrdinalIgnoreCase);
        bool isStandalone = File.Exists(Path.Combine(installRoot, "app", "coreclr.dll"));
        string preferredAsset = isStandalone ? "Folico-Standalone-win-x64.zip" : "Folico-Portable-win-x64.zip";

        string? latestStableTag = await ResolveLatestStableTagAsync();
        string? latestBetaTag = allowBeta ? await ResolveLatestTagFromAtomAsync(includePrerelease: true) : null;

        // Stable 通道硬拦截：绝不接受任何预发布或带 '-' 的标签
        if (!allowBeta)
        {
            if (string.IsNullOrWhiteSpace(latestStableTag) || latestStableTag.Contains('-'))
            {
                return new AppUpdateInfo(false, currentVersion, $"https://github.com/{RepoOwner}/{RepoName}/releases", "", preferredAsset, false, null, "当前正式版通道暂无可用更新。");
            }
            string stableVer = latestStableTag.TrimStart('v', 'V');
            bool newer = CompareSemVer(stableVer, currentVersion) > 0;
            return new AppUpdateInfo(
                newer,
                stableVer,
                $"https://github.com/{RepoOwner}/{RepoName}/releases/tag/{latestStableTag}",
                $"https://github.com/{RepoOwner}/{RepoName}/releases/download/{latestStableTag}/{preferredAsset}",
                preferredAsset,
                false,
                stableVer,
                newer ? null : $"当前已是最新正式版 v{currentVersion}。"
            );
        }

        // Beta 通道：优先匹配更高版本（含预发布），若无更新的预发布则给出清晰提示
        string? bestTag = latestBetaTag;
        if (!string.IsNullOrWhiteSpace(latestStableTag)
            && (string.IsNullOrWhiteSpace(bestTag) || CompareSemVer(latestStableTag.TrimStart('v', 'V'), bestTag.TrimStart('v', 'V')) > 0))
        {
            bestTag = latestStableTag;
        }

        string? stableDisplay = string.IsNullOrWhiteSpace(latestStableTag) ? null : latestStableTag.TrimStart('v', 'V');
        if (string.IsNullOrWhiteSpace(bestTag))
        {
            return new AppUpdateInfo(false, currentVersion, $"https://github.com/{RepoOwner}/{RepoName}/releases", "", preferredAsset, true, stableDisplay, "当前 Beta 通道暂无可用版本。");
        }

        string ver = bestTag.TrimStart('v', 'V');
        bool isPre = ver.Contains('-');
        bool hasNew = CompareSemVer(ver, currentVersion) > 0;
        string? note = null;
        if (!hasNew)
        {
            note = !string.IsNullOrWhiteSpace(stableDisplay)
                ? $"当前暂无更新的 Beta 预发布，远端最新正式版为 v{stableDisplay}。"
                : $"当前已是最新 Beta 预发布版 v{currentVersion}。";
        }

        return new AppUpdateInfo(
            hasNew,
            ver,
            $"https://github.com/{RepoOwner}/{RepoName}/releases/tag/{bestTag}",
            $"https://github.com/{RepoOwner}/{RepoName}/releases/download/{bestTag}/{preferredAsset}",
            preferredAsset,
            isPre,
            stableDisplay,
            note
        );
    }

    private static async Task<string?> ResolveLatestStableTagAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://github.com/{RepoOwner}/{RepoName}/releases/latest");
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        var finalUri = resp.RequestMessage?.RequestUri?.ToString() ?? "";
        var m = Regex.Match(finalUri, @"/releases/tag/([^/?#]+)$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var tag = Uri.UnescapeDataString(m.Groups[1].Value);
            // 硬拦截带 '-' 的预发布标签
            if (!tag.Contains('-')) return tag;
        }
        return await ResolveLatestTagFromAtomAsync(includePrerelease: false);
    }

    private static async Task<string?> ResolveLatestTagFromAtomAsync(bool includePrerelease)
    {
        var xml = await Http.GetStringAsync($"https://github.com/{RepoOwner}/{RepoName}/releases.atom");
        var doc = XDocument.Parse(xml);
        XNamespace atom = "http://www.w3.org/2005/Atom";

        string? bestTag = null;
        foreach (var entry in doc.Descendants(atom + "entry"))
        {
            var href = entry.Element(atom + "link")?.Attribute("href")?.Value ?? "";
            var m = Regex.Match(href, @"/releases/tag/([^/?#]+)$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;

            var tag = Uri.UnescapeDataString(m.Groups[1].Value);
            var ver = tag.TrimStart('v', 'V');
            bool isPre = ver.Contains('-');
            if (isPre && !includePrerelease) continue;

            if (bestTag is null || CompareSemVer(ver, bestTag.TrimStart('v', 'V')) > 0)
            {
                bestTag = tag;
            }
        }
        return bestTag;
    }

    public static async Task<string> DownloadAssetAsync(string url, string destPath, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        long? total = resp.Content.Headers.ContentLength;
        await using var input = await resp.Content.ReadAsStreamAsync(ct);
        await using var output = File.Create(destPath);
        var buf = new byte[81920];
        long readTotal = 0;
        int n;
        while ((n = await input.ReadAsync(buf, ct)) > 0)
        {
            await output.WriteAsync(buf.AsMemory(0, n), ct);
            readTotal += n;
            if (total is > 0) progress?.Report(Math.Clamp(readTotal * 100.0 / total.Value, 0, 100));
        }
        return destPath;
    }

    public static void LaunchSelfUpdateScript(string installRoot, string cacheDir, string updateTempRoot, string zipPath)
    {
        var scriptPath = Path.Combine(updateTempRoot, "apply-update.ps1");
        var logPath = Path.Combine(cacheDir, "update.log");
        var pid = Environment.ProcessId;

        var ps = new StringBuilder();
        ps.AppendLine("$ErrorActionPreference = 'Stop'");
        ps.AppendLine($"$tempRoot = '{updateTempRoot.Replace("'", "''")}'");
        ps.AppendLine($"$installRoot = '{installRoot.Replace("'", "''")}'");
        ps.AppendLine($"$zipPath = '{zipPath.Replace("'", "''")}'");
        ps.AppendLine($"$logPath = '{logPath.Replace("'", "''")}'");
        ps.AppendLine("Set-Location -LiteralPath $tempRoot");
        ps.AppendLine($"try {{ Wait-Process -Id {pid} -Timeout 12 -ErrorAction SilentlyContinue }} catch {{}}");
        ps.AppendLine("Start-Sleep -Milliseconds 600");
        ps.AppendLine("try {");
        ps.AppendLine("  $stage = Join-Path $tempRoot 'stage'");
        ps.AppendLine("  Expand-Archive -LiteralPath $zipPath -DestinationPath $stage -Force");
        ps.AppendLine("  $srcRoot = $stage");
        ps.AppendLine("  if (-not (Test-Path (Join-Path $srcRoot 'Folico.exe'))) {");
        ps.AppendLine("    $sub = Get-ChildItem -LiteralPath $stage -Directory | Select-Object -First 1");
        ps.AppendLine("    if ($sub) { $srcRoot = $sub.FullName }");
        ps.AppendLine("  }");
        ps.AppendLine("  $portableMarker = Join-Path $srcRoot '.portable'");
        ps.AppendLine("  if (Test-Path $portableMarker) { Remove-Item -LiteralPath $portableMarker -Force -ErrorAction SilentlyContinue }");
        ps.AppendLine("  $dstApp = Join-Path $installRoot 'app'");
        ps.AppendLine("  if (Test-Path $dstApp) { Remove-Item -LiteralPath $dstApp -Recurse -Force -ErrorAction SilentlyContinue }");
        ps.AppendLine("  Copy-Item -Path (Join-Path $srcRoot 'app') -Destination $installRoot -Recurse -Force");
        ps.AppendLine("  if (Test-Path (Join-Path $srcRoot 'Folico.exe')) { Copy-Item -LiteralPath (Join-Path $srcRoot 'Folico.exe') -Destination (Join-Path $installRoot 'Folico.exe') -Force }");
        ps.AppendLine("  Start-Process -FilePath (Join-Path $installRoot 'Folico.exe') -WorkingDirectory $installRoot");
        ps.AppendLine("} catch { $_ | Out-File -FilePath $logPath -Encoding UTF8 }");

        File.WriteAllText(scriptPath, ps.ToString(), new UTF8Encoding(false));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            WorkingDirectory = updateTempRoot,
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    public static int CompareSemVer(string a, string b)
    {
        static (int[] Core, string Pre) Parse(string v)
        {
            var clean = v.Trim().TrimStart('v', 'V').Split('+')[0];
            var dash = clean.IndexOf('-');
            var coreStr = dash >= 0 ? clean[..dash] : clean;
            var pre = dash >= 0 ? clean[(dash + 1)..] : "";
            var parts = coreStr.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
            return (parts, pre);
        }

        var pa = Parse(a);
        var pb = Parse(b);
        int len = Math.Max(pa.Core.Length, pb.Core.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < pa.Core.Length ? pa.Core[i] : 0;
            int vb = i < pb.Core.Length ? pb.Core[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        if (string.IsNullOrEmpty(pa.Pre) && !string.IsNullOrEmpty(pb.Pre)) return 1;
        if (!string.IsNullOrEmpty(pa.Pre) && string.IsNullOrEmpty(pb.Pre)) return -1;
        if (string.IsNullOrEmpty(pa.Pre) && string.IsNullOrEmpty(pb.Pre)) return 0;

        // SemVer 2.0.0 逐段比较预发布标识（数值段按数字比较，确保 beta.10 > beta.9）
        var preA = pa.Pre.Split('.');
        var preB = pb.Pre.Split('.');
        int preLen = Math.Max(preA.Length, preB.Length);
        for (int i = 0; i < preLen; i++)
        {
            if (i >= preA.Length) return -1;
            if (i >= preB.Length) return 1;
            bool numA = int.TryParse(preA[i], out int ia);
            bool numB = int.TryParse(preB[i], out int ib);
            if (numA && numB)
            {
                if (ia != ib) return ia.CompareTo(ib);
            }
            else if (numA != numB)
            {
                return numA ? -1 : 1;
            }
            else
            {
                int cmp = string.Compare(preA[i], preB[i], StringComparison.OrdinalIgnoreCase);
                if (cmp != 0) return cmp;
            }
        }
        return 0;
    }
}

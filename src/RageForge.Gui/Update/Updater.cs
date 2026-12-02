/* RAGEFORGE - Updater (Git & GitHub Releases) */

using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RageForge.Gui.Update;

public sealed record UpdateInfo(Version Version, string Tag, string PageUrl, string? AssetUrl, string? GitRepoRoot);

public sealed record StagedUpdate(UpdateInfo Info, string ScriptPath);

public static class Updater
{
    private const string Repository = "SKBwastaken/CrabForge";
    private const string ReleasesPage = "https://github.com/" + Repository + "/releases";
    private static readonly string AssetName = OperatingSystem.IsWindows()
        ? "RageForge-gui-win-x64.zip"
        : "CrabForge-gui-linux-x64.zip";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("CrabForge-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static Version CurrentVersion
    {
        get
        {
            var assembly = Assembly.GetEntryAssembly();
            var info = assembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var text = info?.Split('+')[0];
            var v = Version.TryParse(text, out var parsed) ? parsed : assembly?.GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        }
    }

    public static string? FindGitRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")))
                return dir.FullName;
        }
        return null;
    }

    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        var gitRoot = FindGitRepoRoot();

        try
        {
            // The list, not releases/latest: "latest" may be a Goose release.
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases?per_page=30");
            req.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            using var resp = await Http.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (PickRelease(doc.RootElement) is { } pick)
                {
                    var (root, latest) = pick;
                    var tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
                    if (latest > CurrentVersion)
                    {
                        string? asset = null;
                        if (root.TryGetProperty("assets", out var assets))
                        {
                            foreach (var a in assets.EnumerateArray())
                                if (a.GetProperty("name").GetString() == AssetName)
                                    asset = a.GetProperty("browser_download_url").GetString();
                        }
                        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() : null;
                        return new UpdateInfo(latest, tag, IsReleasePage(page) ? page! : ReleasesPage, asset, gitRoot);
                    }
                }
            }
        }
        catch { }

        if (gitRoot is not null)
        {
            var behind = await CheckGitBehindCountAsync(gitRoot, ct);
            if (behind > 0)
                return new UpdateInfo(CurrentVersion, $"git (+{behind} commit{(behind == 1 ? "" : "s")})", ReleasesPage, null, gitRoot);
        }

        return null;
    }

    // The newest published release of this edition. Goose releases (tags
    // "goose-v...") do not parse as a version and are skipped, as are drafts
    // and prereleases, which releases/latest never returned either.
    public static (JsonElement Release, Version Version)? PickRelease(JsonElement releases)
    {
        (JsonElement Release, Version Version)? best = null;
        if (releases.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var r in releases.EnumerateArray())
        {
            if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) continue;
            if (r.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) continue;
            var tag = r.TryGetProperty("tag_name", out var t) ? t.GetString() ?? string.Empty : string.Empty;
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) continue;
            v = new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
            if (best is null || v > best.Value.Version)
                best = (r, v);
        }
        return best;
    }

    private static async Task<int> CheckGitBehindCountAsync(string repoRoot, CancellationToken ct)
    {
        try
        {
            await RunHiddenAsync("git", $"-C \"{repoRoot}\" fetch origin --quiet", ct);
            var (code, stdout) = await RunHiddenAsync("git", $"-C \"{repoRoot}\" rev-list --count HEAD..@{{u}}", ct);
            return code == 0 && int.TryParse(stdout.Trim(), out var count) ? count : 0;
        }
        catch
        {
            return 0;
        }
    }

    public static async Task<StagedUpdate?> PrepareAsync(UpdateInfo info, IProgress<string> progress, CancellationToken ct = default)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown executable path.");
        var work = Path.Combine(Path.GetTempPath(), "RageForge-update");
        Directory.CreateDirectory(work);
        var log = Path.Combine(work, "update.log");

        if (info.GitRepoRoot is { } repoRoot)
        {
            progress.Report("Fetching latest changes from Git...");
            await RunHiddenAsync("git", $"-C \"{repoRoot}\" fetch origin --quiet", ct);

            if (!OperatingSystem.IsWindows())
            {
                var sh = Path.Combine(work, "update-git.sh");
                await File.WriteAllTextAsync(sh,
                    "#!/bin/sh\n" +
                    $"echo \"[$(date)] Starting git update\" >{Q(log)}\n" +
                    $"while kill -0 {Environment.ProcessId} 2>/dev/null; do sleep 1; done\n" +
                    $"if ! git -C {Q(repoRoot)} pull --ff-only >>{Q(log)} 2>&1; then echo '[!] Git pull failed.' >>{Q(log)}; rm -f \"$0\"; exit 1; fi\n" +
                    $"if ! dotnet build {Q(Path.Combine(repoRoot, "RageForge.slnx"))} -c Release >>{Q(log)} 2>&1; then echo '[!] Build failed.' >>{Q(log)}; rm -f \"$0\"; exit 1; fi\n" +
                    $"echo \"[$(date)] Restarting CrabForge...\" >>{Q(log)}\n" +
                    $"nohup {Q(exe)} >/dev/null 2>&1 &\n" +
                    "rm -f \"$0\"\n", ct);
                return new StagedUpdate(info, sh);
            }

            var script = Path.Combine(work, "update-git.cmd");
            await File.WriteAllTextAsync(script,
                "@echo off\r\n" +
                $"echo [%date% %time%] Starting git update >\"{log}\"\r\n" +
                ":wait\r\n" +
                $"tasklist /FI \"PID eq {Environment.ProcessId}\" | find \"{Environment.ProcessId}\" >nul && (ping -n 2 127.0.0.1 >nul & goto wait)\r\n" +
                $"git -C \"{repoRoot}\" pull --ff-only >>\"{log}\" 2>&1\r\n" +
                $"if errorlevel 1 (echo [!] Git pull failed. >>\"{log}\" & goto cleanup)\r\n" +
                $"dotnet build \"{repoRoot}\\RageForge.slnx\" -c Release >>\"{log}\" 2>&1\r\n" +
                $"if errorlevel 1 (echo [!] Build failed. >>\"{log}\" & goto cleanup)\r\n" +
                $"echo [%date% %time%] Restarting CrabForge... >>\"{log}\"\r\n" +
                $"start \"\" \"{exe}\"\r\n" +
                ":cleanup\r\n" +
                "del \"%~f0\" >nul 2>&1\r\n", ct);

            return new StagedUpdate(info, script);
        }

        if (string.IsNullOrEmpty(info.AssetUrl))
        {
            OpenReleasePage(info);
            return null;
        }

        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var zipWork = Path.Combine(work, info.Tag);
        var zip = Path.Combine(zipWork, AssetName);
        var unpacked = Path.Combine(zipWork, "files");
        if (Directory.Exists(zipWork))
            Directory.Delete(zipWork, recursive: true);
        Directory.CreateDirectory(zipWork);

        using (var resp = await Http.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? 0;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(zip);
            var buf = new byte[1 << 16];
            long done = 0;
            int n, lastPct = -1;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                int pct = total > 0 ? (int)(done * 100 / total) : -1;
                if (pct != lastPct)
                {
                    lastPct = pct;
                    progress.Report(pct >= 0 ? $"Downloading {info.Tag}... {pct}%" : $"Downloading {info.Tag}... {done / (1 << 20)} MB");
                }
            }
        }

        progress.Report($"Extracting {info.Tag}...");
        ZipFile.ExtractToDirectory(zip, unpacked, overwriteFiles: true);

        if (!OperatingSystem.IsWindows())
        {
            var applySh = Path.Combine(zipWork, "apply.sh");
            await File.WriteAllTextAsync(applySh,
                "#!/bin/sh\n" +
                $"echo \"[$(date)] Applying update {info.Tag}\" >{Q(log)}\n" +
                $"while kill -0 {Environment.ProcessId} 2>/dev/null; do sleep 1; done\n" +
                $"if ! cp -a {Q(unpacked + "/.")} {Q(appDir)} >>{Q(log)} 2>&1; then echo '[!] File copy failed.' >>{Q(log)}; rm -rf {Q(unpacked)}; rm -f \"$0\"; exit 1; fi\n" +
                $"chmod +x {Q(exe)}\n" +
                $"echo \"[$(date)] Restarting CrabForge...\" >>{Q(log)}\n" +
                $"nohup {Q(exe)} >/dev/null 2>&1 &\n" +
                $"rm -rf {Q(unpacked)}\n" +
                "rm -f \"$0\"\n", ct);
            return new StagedUpdate(info, applySh);
        }

        var apply = Path.Combine(zipWork, "apply.cmd");
        await File.WriteAllTextAsync(apply,
            "@echo off\r\n" +
            $"echo [%date% %time%] Applying update {info.Tag} >\"{log}\"\r\n" +
            ":wait\r\n" +
            $"tasklist /FI \"PID eq {Environment.ProcessId}\" | find \"{Environment.ProcessId}\" >nul && (ping -n 2 127.0.0.1 >nul & goto wait)\r\n" +
            $"robocopy \"{unpacked}\" \"{appDir}\" /E /R:5 /W:1 /NFL /NDL /NJH /NJS >>\"{log}\" 2>&1\r\n" +
            $"if errorlevel 8 (echo [!] File copy failed. >>\"{log}\" & goto cleanup)\r\n" +
            $"echo [%date% %time%] Restarting CrabForge... >>\"{log}\"\r\n" +
            $"start \"\" \"{exe}\"\r\n" +
            ":cleanup\r\n" +
            $"rmdir /S /Q \"{unpacked}\" >nul 2>&1\r\n" +
            "del \"%~f0\" >nul 2>&1\r\n", ct);

        return new StagedUpdate(info, apply);
    }

    // Single-quoted for /bin/sh.
    private static string Q(string value) => "'" + value.Replace("'", "'\\''") + "'";

    public static void LaunchStaged(StagedUpdate staged)
    {
        if (!OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            psi.ArgumentList.Add(staged.ScriptPath);
            Process.Start(psi)?.Dispose();
            return;
        }
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{staged.ScriptPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        })?.Dispose();
    }

    public static bool IsReleasePage(string? url) =>
        url is not null && url.StartsWith(ReleasesPage + "/", StringComparison.Ordinal) && Uri.IsWellFormedUriString(url, UriKind.Absolute);

    public static void OpenReleasePage(UpdateInfo info) =>
        Process.Start(new ProcessStartInfo(IsReleasePage(info.PageUrl) ? info.PageUrl : ReleasesPage) { UseShellExecute = true })?.Dispose();

    private static async Task<(int ExitCode, string Stdout)> RunHiddenAsync(string exe, string args, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo(exe, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }
        };
        proc.Start();
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        return (proc.ExitCode, await outTask);
    }
}

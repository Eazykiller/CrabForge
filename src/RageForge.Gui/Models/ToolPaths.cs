/* RAGEFORGE - External Tool Paths */

using System.Diagnostics;
using System.IO;
using System.Linq;

namespace RageForge.Gui.Models;

public static class ToolPaths
{
    public const string RadVideoDownloadUrl = "https://www.radgametools.com/bnkdown.htm";

    private static readonly string RadVideoConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RageForge",
        "radvideo.txt");

    private static readonly string RadVideoPromptDismissedPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RageForge",
        "radvideo-prompt-dismissed.txt");

    public static event Action? Changed;

    public static bool IsRadVideoPromptDismissed()
    {
        try
        {
            return File.Exists(RadVideoPromptDismissedPath);
        }
        catch
        {
            return false;
        }
    }

    public static void SetRadVideoPromptDismissed(bool dismissed)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RadVideoPromptDismissedPath)!);
            if (dismissed)
                File.WriteAllText(RadVideoPromptDismissedPath, "1");
            else if (File.Exists(RadVideoPromptDismissedPath))
                File.Delete(RadVideoPromptDismissedPath);
        }
        catch { }
    }

    public static string? GetSavedRadVideoPath()
    {
        try
        {
            if (File.Exists(RadVideoConfigPath))
            {
                var p = File.ReadAllText(RadVideoConfigPath).Trim();
                if (!string.IsNullOrEmpty(p) && File.Exists(p))
                    return p;
            }
        }
        catch { }
        return null;
    }

    public static void SetRadVideoPath(string? path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RadVideoConfigPath)!);
            if (string.IsNullOrWhiteSpace(path))
            {
                if (File.Exists(RadVideoConfigPath))
                    File.Delete(RadVideoConfigPath);
            }
            else
            {
                File.WriteAllText(RadVideoConfigPath, path.Trim());
            }
        }
        catch { }
        Changed?.Invoke();
    }

    public static string? FindRadVideo()
    {
        if (GetSavedRadVideoPath() is { } saved)
            return saved;
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "radvideo64.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "RADVideo", "radvideo64.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RADVideo", "radvideo64.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RADVideo", "radvideo64.exe"),
        ];
        if (candidates.FirstOrDefault(File.Exists) is { } direct)
            return direct;
        if (!OperatingSystem.IsWindows() && WinePrefixCandidates("RADVideo", "radvideo64.exe").FirstOrDefault(File.Exists) is { } wine)
            return wine;

        var envPath = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            foreach (var dir in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir, "radvideo64.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch { }
            }
        }
        return null;
    }

    // ---- Linux / Wine support -------------------------------------------------

    /// <summary>Program Files locations inside the default and $WINEPREFIX prefixes.</summary>
    private static IEnumerable<string> WinePrefixCandidates(string folder, string exe)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var prefixes = new List<string>();
        if (Environment.GetEnvironmentVariable("WINEPREFIX") is { Length: > 0 } wp) prefixes.Add(wp);
        prefixes.Add(Path.Combine(home, ".wine"));
        foreach (var prefix in prefixes)
        {
            yield return Path.Combine(prefix, "drive_c", "Program Files (x86)", folder, exe);
            yield return Path.Combine(prefix, "drive_c", "Program Files", folder, exe);
        }
    }

    private static string? _wine;
    private static bool _wineSearched;

    /// <summary>The wine launcher on PATH, or null.</summary>
    public static string? FindWine()
    {
        if (_wineSearched) return _wine;
        _wineSearched = true;
        foreach (var name in new[] { "wine", "wine64" })
            if (FindOnPath(name) is { } p) return _wine = p;
        return null;
    }

    /// <summary>Whether a Windows tool must be started through Wine on this OS.</summary>
    public static bool NeedsWine(string exe) =>
        !OperatingSystem.IsWindows() && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A path as the tool sees it: unchanged natively, or mapped to Wine's Z: drive
    /// (which exposes /). RAD tools treat a leading '/' as a switch, so Unix paths
    /// must not be passed through as-is.
    /// </summary>
    public static string ToolArgPath(string tool, string path) =>
        NeedsWine(tool) ? "Z:" + Path.GetFullPath(path).Replace('/', '\\') : path;

    /// <summary>A start info for <paramref name="exe"/>, routed through Wine when needed.</summary>
    public static ProcessStartInfo CreateStartInfo(string exe, string args)
    {
        if (!NeedsWine(exe))
            return new ProcessStartInfo(exe, args);
        var wine = FindWine() ?? throw new FileNotFoundException("Wine is required to run " + Path.GetFileName(exe) + " on Linux. Install wine and try again.");
        var psi = new ProcessStartInfo(wine, $"\"{exe}\" {args}");
        psi.Environment["WINEDEBUG"] = "-all";
        return psi;
    }

    /// <summary>No console window, no shell; optionally captures stderr.</summary>
    public static ProcessStartInfo Hidden(ProcessStartInfo psi, bool redirectStderr = false)
    {
        psi.CreateNoWindow = true;
        psi.UseShellExecute = false;
        psi.WindowStyle = ProcessWindowStyle.Hidden;
        psi.RedirectStandardError = redirectStderr;
        return psi;
    }

    /// <summary>ffmpeg next to the app or on PATH (ffmpeg.exe on Windows).</summary>
    public static string? FindFfmpeg()
    {
        string name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var local = Path.Combine(AppContext.BaseDirectory, name);
        return File.Exists(local) ? local : FindOnPath(name);
    }

    private static string? FindOnPath(string name)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), name);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }
}

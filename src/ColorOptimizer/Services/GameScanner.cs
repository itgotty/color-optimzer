using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ColorOptimizer.Services;

/// <summary>A game that appears to be installed on this machine.</summary>
public sealed class InstalledGame
{
    public string Name { get; set; } = "Unknown game";

    /// <summary>Process file name, e.g. "cs2.exe". This is what the watcher binds to.</summary>
    public string ExecutableName { get; set; } = string.Empty;

    /// <summary>Full path to the executable, used to show the game's own icon.</summary>
    public string? ExecutablePath { get; set; }

    public string? InstallPath { get; set; }

    /// <summary>"Steam", "Epic", "GOG", "Added by you" — shown so the list is not magic.</summary>
    public string Source { get; set; } = "Unknown";

    public override string ToString() => Name;
}

/// <summary>
/// Finds installed games so the Library can list them instead of asking the user
/// to type process names.
///
/// Sources, in order of reliability:
///   • Steam — <c>libraryfolders.vdf</c> plus every <c>appmanifest_*.acf</c>;
///   • Epic — the launcher's <c>*.item</c> manifests;
///   • GOG — the <c>GOG.com\Games</c> registry keys.
///
/// The generic "Programs and Features" registry list is deliberately NOT used:
/// on the machine this was developed on it reported Photoshop, Brave, a plug-in
/// licensing tool and an ASUS service as games. A list that is half wrong is
/// worse than a shorter list that is right, and the UI offers "Add game" for
/// anything the scan misses.
///
/// Everything here is local and read-only. No game is launched, no executable is
/// run, and nothing leaves the machine.
/// </summary>
public static class GameScanner
{
    /// <summary>Executables that are never the game itself.</summary>
    private static readonly string[] ExeNoise =
    {
        "vcredist", "vc_redist", "dxsetup", "dxwebsetup", "directx", "setup", "install",
        "unins", "crashreport", "crashpad", "crashhandler", "unitycrashhandler",
        "prereq", "redist", "dotnet", "oalinst", "physx", "easyanticheat", "eac",
        "battleye", "beservice", "vconsole", "console", "updater", "update", "patcher",
        "dedicated", "server", "editor", "tool", "benchmark", "report", "helper",
        "hlds", "srcds", "hl2", "playgta", "ndp[0-9]"
    };

    /// <summary>Steam apps that are runtimes or tools, not games.</summary>
    private static readonly string[] NameNoise =
    {
        "redistributable", "steamworks", "proton", "steam linux runtime", "sdk",
        "dedicated server", "soundtrack", "artbook", "beta",
        // Utilities that are sold through Steam but are not games.
        "wallpaper engine", "wallpaper_engine"
    };

    public static List<InstalledGame> Scan(int maxGames = 200)
    {
        var games = new Dictionary<string, InstalledGame>(StringComparer.OrdinalIgnoreCase);

        foreach (var source in new Func<IEnumerable<InstalledGame>>[] { ScanSteam, ScanEpic, ScanGog })
        {
            try
            {
                foreach (var game in source())
                {
                    if (string.IsNullOrWhiteSpace(game.ExecutableName))
                        continue;

                    var lower = game.Name.ToLowerInvariant();
                    if (NameNoise.Any(noise => lower.Contains(noise)))
                        continue;

                    // First source wins: Steam beats Epic beats GOG for the same exe.
                    if (!games.ContainsKey(game.ExecutableName))
                        games[game.ExecutableName] = game;
                }
            }
            catch
            {
                // A broken launcher must not stop the others.
            }
        }

        return games.Values
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .Take(maxGames)
            .ToList();
    }

    // ------------------------------------------------------------------ Steam --

    private static IEnumerable<InstalledGame> ScanSteam()
    {
        var roots = new List<string>();

        var steamPath = ReadSteamPath();
        if (!string.IsNullOrWhiteSpace(steamPath))
            roots.Add(steamPath!);

        foreach (var library in ReadSteamLibraryFolders(steamPath))
        {
            if (!roots.Contains(library, StringComparer.OrdinalIgnoreCase))
                roots.Add(library);
        }

        foreach (var root in roots)
        {
            var apps = Path.Combine(root, "steamapps");
            if (!Directory.Exists(apps))
                continue;

            foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                string text;

                try
                {
                    text = File.ReadAllText(manifest);
                }
                catch
                {
                    continue;
                }

                var app = ParseAppManifest(text);
                if (app == null)
                    continue;

                var installDirectory = Path.Combine(apps, "common", app.Value.InstallDir);
                var executable = FindExecutable(installDirectory, app.Value.InstallDir, app.Value.Name);

                if (executable == null)
                    continue;

                yield return new InstalledGame
                {
                    Name = DisplayName(app.Value.Name, app.Value.InstallDir),
                    ExecutableName = Path.GetFileName(executable),
                    ExecutablePath = executable,
                    InstallPath = installDirectory,
                    Source = "Steam"
                };
            }
        }
    }

    private static string? ReadSteamPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var path = key?.GetValue("SteamPath") as string;
            return string.IsNullOrWhiteSpace(path) ? null : path!.Replace('/', '\\');
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> ReadSteamLibraryFolders(string? steamPath)
    {
        if (string.IsNullOrWhiteSpace(steamPath))
            yield break;

        var vdf = Path.Combine(steamPath!, "steamapps", "libraryfolders.vdf");
        string text;

        try
        {
            if (!File.Exists(vdf))
                yield break;

            text = File.ReadAllText(vdf);
        }
        catch
        {
            yield break;
        }

        foreach (var path in ParseLibraryFolders(text))
            yield return path;
    }

    /// <summary>
    /// Pulls the library paths out of libraryfolders.vdf. Both the modern
    /// (<c>"path" "D:\\SteamLibrary"</c>) and the old (<c>"1" "D:\\SteamLibrary"</c>)
    /// layouts are handled by looking for quoted absolute paths rather than by
    /// parsing the nesting.
    /// </summary>
    public static List<string> ParseLibraryFolders(string vdf)
    {
        var result = new List<string>();

        foreach (Match match in Regex.Matches(vdf, "\"([A-Za-z]:\\\\\\\\[^\"]*)\""))
        {
            var path = Unescape(match.Groups[1].Value);

            if (!string.IsNullOrWhiteSpace(path) && !result.Contains(path, StringComparer.OrdinalIgnoreCase))
                result.Add(path);
        }

        return result;
    }

    /// <summary>Returns the app name and install directory from an appmanifest.</summary>
    public static (string Name, string InstallDir)? ParseAppManifest(string acf)
    {
        var name = FirstValue(acf, "name");
        var dir = FirstValue(acf, "installdir");

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dir))
            return null;

        return (Unescape(name!), Unescape(dir!));
    }

    private static string? FirstValue(string text, string key)
    {
        var match = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string Unescape(string value) => value.Replace("\\\\", "\\");

    /// <summary>
    /// Some Steam installs store the manifest name as "appid_730" rather than the
    /// title. Falling back to the install directory gives a readable name instead
    /// of a placeholder.
    /// </summary>
    public static string DisplayName(string manifestName, string installDir)
    {
        if (!string.IsNullOrWhiteSpace(manifestName) && !Regex.IsMatch(manifestName, @"^appid_\d+$", RegexOptions.IgnoreCase))
            return Clean(manifestName);

        return Clean(installDir.Replace('_', ' '));
    }

    private static string Clean(string value)
    {
        var text = Regex.Replace(value, @"\s*\((TM|R)\)", string.Empty, RegexOptions.IgnoreCase).Trim();

        // "wallpaper engine" -> "Wallpaper Engine", but leave existing capitals.
        if (text == text.ToLowerInvariant() || text == text.ToUpperInvariant())
        {
            var info = CultureInfo.InvariantCulture.TextInfo;
            text = info.ToTitleCase(text.ToLowerInvariant());
        }

        return Regex.Replace(text, @"\s{2,}", " ");
    }

    // ------------------------------------------------------------------- Epic --

    private static IEnumerable<InstalledGame> ScanEpic()
    {
        var manifests = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");

        if (!Directory.Exists(manifests))
            yield break;

        foreach (var file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            InstalledGame? game = null;

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                var root = document.RootElement;

                var name = root.TryGetProperty("DisplayName", out var n) ? n.GetString() : null;
                var location = root.TryGetProperty("InstallLocation", out var l) ? l.GetString() : null;
                var launch = root.TryGetProperty("LaunchExecutable", out var e) ? e.GetString() : null;

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(location))
                    continue;

                var executable = !string.IsNullOrWhiteSpace(launch)
                    ? Path.Combine(location!, launch!.Replace('/', '\\'))
                    : FindExecutable(location!, null, name);

                if (executable == null || !File.Exists(executable))
                    executable = FindExecutable(location!, null, name);

                if (executable == null)
                    continue;

                game = new InstalledGame
                {
                    Name = name!.Trim(),
                    ExecutableName = Path.GetFileName(executable),
                    ExecutablePath = executable,
                    InstallPath = location,
                    Source = "Epic"
                };
            }
            catch
            {
                // One unreadable manifest must not stop the scan.
            }

            if (game != null)
                yield return game;
        }
    }

    // -------------------------------------------------------------------- GOG --

    private static IEnumerable<InstalledGame> ScanGog()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");

        if (key == null)
            yield break;

        foreach (var subName in key.GetSubKeyNames())
        {
            InstalledGame? game = null;

            try
            {
                using var sub = key.OpenSubKey(subName);
                if (sub == null)
                    continue;

                var name = sub.GetValue("gameName") as string;
                var path = sub.GetValue("path") as string;
                var exe = sub.GetValue("exe") as string;

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path))
                    continue;

                var executable = !string.IsNullOrWhiteSpace(exe)
                    ? Path.Combine(path!, exe!.Replace('/', '\\'))
                    : FindExecutable(path!, null, name);

                if (executable != null && !File.Exists(executable))
                    executable = FindExecutable(path!, null, name);

                if (executable == null)
                    continue;

                game = new InstalledGame
                {
                    Name = name!.Trim(),
                    ExecutableName = Path.GetFileName(executable),
                    ExecutablePath = executable,
                    InstallPath = path,
                    Source = "GOG"
                };
            }
            catch
            {
                // Ignore malformed entries.
            }

            if (game != null)
                yield return game;
        }
    }

    // ------------------------------------------------------------ executable ---

    /// <summary>
    /// Picks the most plausible game executable.
    ///
    /// Ranking, in order: a file whose name echoes the game title or install
    /// folder, then a file at the install root (deep binaries are usually tools),
    /// then the largest remaining file. Installers, crash handlers, consoles and
    /// dedicated servers are excluded outright.
    /// </summary>
    public static string? FindExecutable(string directory, string? installDirName, string? gameName = null)
    {
        try
        {
            if (!Directory.Exists(directory))
                return null;

            var candidates = new List<(string Path, long Size, int Depth)>();

            foreach (var path in Directory.EnumerateFiles(directory, "*.exe", SearchOption.AllDirectories))
            {
                if (IsNoiseExe(path))
                    continue;

                long size = 0;

                try
                {
                    size = new FileInfo(path).Length;
                }
                catch
                {
                    // Keep it with an unknown size.
                }

                var relative = Path.GetRelativePath(directory, path);
                int depth = relative.Count(c => c == Path.DirectorySeparatorChar);

                candidates.Add((path, size, depth));
            }

            if (candidates.Count == 0)
                return null;

            var hints = new[] { gameName, installDirName }
                .Where(h => !string.IsNullOrWhiteSpace(h))
                .Select(h => Normalise(h!))
                .Where(h => h.Length >= 3)
                .ToList();

            foreach (var hint in hints)
            {
                var match = candidates
                    .Where(c => Normalise(Path.GetFileNameWithoutExtension(c.Path)).Contains(hint)
                                || hint.Contains(Normalise(Path.GetFileNameWithoutExtension(c.Path))))
                    .OrderBy(c => c.Depth)
                    .ThenByDescending(c => c.Size)
                    .FirstOrDefault();

                if (match.Path != null)
                    return match.Path;
            }

            return candidates
                .OrderBy(c => c.Depth)
                .ThenByDescending(c => c.Size)
                .First()
                .Path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Short names that are only noise when they match exactly. Substring rules
    /// would be far too broad for these ("hl" would swallow half the alphabet).
    /// These are the tools from a Half-Life dedicated-server install, which
    /// otherwise shows up as a "Counter-Strike" game.
    /// </summary>
    private static readonly HashSet<string> ExactNoise = new(StringComparer.OrdinalIgnoreCase)
    {
        "hl", "hl2", "hlds", "hltv", "srcds", "cs", "cstrike"
    };

    private static bool IsNoiseExe(string path)
    {
        var file = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();

        if (ExactNoise.Contains(file))
            return true;

        return ExeNoise.Any(noise => file.Contains(noise));
    }

    private static string Normalise(string value) =>
        new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
}

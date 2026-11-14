using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace Whiter.Services;

/// <summary>
/// Trust & transparency helpers: the SHA-256 hash of the current executable
/// and the canonical links shown in the About dialog and on the website.
/// </summary>
public static class TrustService
{
    public const string GitHubUrl = "https://github.com/whiter-app/whiter";
    public const string VirusTotalUrl = "https://www.virustotal.com/gui/home/upload";
    public const string DiscordUrl = "https://discord.gg/whiter";

    /// <summary>
    /// The file whose hash identifies this build.
    ///
    /// Not the .exe: in a framework-dependent publish that file is only the
    /// apphost stub, identical across every version — hashing it would produce
    /// the same value for two completely different builds, which is worse than
    /// useless for someone trying to verify a download. The code lives in the
    /// assembly, so that is what gets hashed.
    /// </summary>
    public static string BuildHashFileName => Path.GetFileName(BuildHashTarget()) ?? "ColorOptimizer.dll";

    private static string BuildHashTarget()
    {
        try
        {
            var assembly = typeof(TrustService).Assembly.Location;

            if (!string.IsNullOrEmpty(assembly) && File.Exists(assembly))
                return assembly;
        }
        catch
        {
            // Fall through to the process image.
        }

        return Environment.ProcessPath
               ?? Process.GetCurrentProcess().MainModule?.FileName
               ?? string.Empty;
    }

    /// <summary>Computes the SHA-256 hash of the file that contains this build's code.</summary>
    public static string ComputeExecutableSha256()
    {
        try
        {
            var target = BuildHashTarget();

            if (string.IsNullOrEmpty(target) || !File.Exists(target))
                return "unavailable";

            using var stream = File.OpenRead(target);
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch
        {
            return "unavailable";
        }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Best effort; never crash.
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using ColorOptimizer.Native;

namespace ColorOptimizer.Services;

/// <summary>What is known about the fullscreen situation right now.</summary>
public sealed record FullscreenDiagnosis(
    bool ExclusiveFullscreen,
    string? ProcessName,
    bool FullscreenOptimisationsDisabled)
{
    /// <summary>
    /// True when the colour layer provably cannot arrive: the game is in true
    /// exclusive fullscreen and has fullscreen optimisations disabled.
    /// </summary>
    public bool MatrixCannotArrive => ExclusiveFullscreen && FullscreenOptimisationsDisabled;
}

/// <summary>
/// Explains *why* the effect is missing in fullscreen instead of only saying that
/// it is.
///
/// Windows composits a game unless its executable explicitly opts out. The opt-out
/// is a registry value under AppCompatFlags\Layers with the token
/// <c>DISABLEDXMAXIMIZEDWINDOWEDMODE</c>; with it set, the game takes the display
/// exclusively and no external layer can be drawn. Reading that value lets the app
/// name the exact game and the exact setting instead of giving generic advice.
///
/// This mirrors what the commercial reference implementation does — it too only
/// *detects* the case (its method is even called MatrixCannotArrive) rather than
/// solving it, which is a good sign that it cannot be solved from outside the
/// game process.
/// </summary>
public static class FullscreenReach
{
    private const string LayersKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    private const string DisabledToken = "DISABLEDXMAXIMIZEDWINDOWEDMODE";

    public static FullscreenDiagnosis Detect()
    {
        bool exclusive;

        try
        {
            exclusive = FullscreenDetector.IsExclusiveFullscreenActive();
        }
        catch
        {
            exclusive = false;
        }

        string? processName = ForegroundProcessName();
        bool disabled = processName != null && FullscreenOptimisationsDisabled(processName);

        return new FullscreenDiagnosis(exclusive, processName, disabled);
    }

    public static string? ForegroundProcessName()
    {
        try
        {
            IntPtr window = NativeMethods.GetForegroundWindow();
            if (window == IntPtr.Zero)
                return null;

            NativeMethods.GetWindowThreadProcessId(window, out uint pid);
            if (pid == 0)
                return null;

            using var process = Process.GetProcessById((int)pid);
            var name = process.ProcessName;

            if (string.IsNullOrWhiteSpace(name))
                return null;

            return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Reads the compatibility layers for the executable from both hives and looks
    /// for the opt-out token.
    /// </summary>
    public static bool FullscreenOptimisationsDisabled(string executableName)
    {
        if (string.IsNullOrWhiteSpace(executableName))
            return false;

        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(LayersKey);
                if (key == null)
                    continue;

                foreach (var valueName in key.GetValueNames())
                {
                    if (string.IsNullOrWhiteSpace(valueName))
                        continue;

                    if (!string.Equals(Path.GetFileName(valueName), executableName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (key.GetValue(valueName) is string layers && NamesTheToken(layers))
                        return true;
                }
            }
            catch
            {
                // A restricted hive is not worth failing over.
            }
        }

        return false;
    }

    private static bool NamesTheToken(string layers)
    {
        foreach (var token in layers.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(token, DisabledToken, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>Writes the current situation as one sentence the UI can show.</summary>
    public static string Describe(FullscreenDiagnosis diagnosis, bool effectApplied)
    {
        if (!diagnosis.ExclusiveFullscreen)
        {
            return effectApplied
                ? "Works in Windowed, Borderless and Windowed Fullscreen."
                : "The layer is not reaching the screen — run the self-test in About for the measured reason.";
        }

        if (diagnosis.MatrixCannotArrive)
        {
            return $"{diagnosis.ProcessName} runs in true exclusive fullscreen: \"Disable fullscreen optimizations\" " +
                   "is set for it, so Windows bypasses the desktop compositor and no overlay can be drawn. " +
                   "Right-click the game's .exe → Properties → Compatibility → clear that option, then use " +
                   "Borderless / Windowed Fullscreen.";
        }

        return "Exclusive fullscreen detected. Windows does not composite there, so no external layer can be " +
               "drawn — switch the game to Borderless or Windowed Fullscreen.";
    }
}

using System;
using ColorOptimizer.Native;

namespace ColorOptimizer.Services;

/// <summary>
/// Answers "is something fullscreen in front right now?".
///
/// Two independent signals, because neither is reliable alone:
///   • <c>SHQueryUserNotificationState</c> reports QUNS_RUNNING_D3D_FULL_SCREEN
///     for exclusive D3D apps and QUNS_PRESENTATION_MODE for slideshows, and
///     also goes quiet during "quiet time" — but it says nothing about
///     borderless windows that cover the screen.
///   • A foreground-window rect comparison catches borderless fullscreen and
///     full-screen video players, which the shell reports as PRESENTATION_MODE
///     but which earlier Windows builds miss.
/// </summary>
public static class FullscreenDetector
{
    private const int QUNS_BUSY = 2;
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const int QUNS_PRESENTATION_MODE = 4;

    /// <summary>True for exclusive D3D fullscreen or a presentation/picture mode.</summary>
    public static bool IsExclusiveFullscreenActive()
    {
        try
        {
            if (NativeMethods.SHQueryUserNotificationState(out int state) == 0)
            {
                return state is QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE;
            }
        }
        catch
        {
            // Fall through to false.
        }

        return false;
    }

    /// <summary>
    /// True when the foreground window covers a whole monitor. This also
    /// matches borderless fullscreen, which the Magnification layer *can* draw
    /// over — so callers must not use this to disable the effect.
    /// </summary>
    public static bool IsForegroundCoveringMonitor()
    {
        try
        {
            IntPtr hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
                return false;

            if (!NativeMethods.GetWindowRect(hwnd, out RECT window) || window.Width <= 0 || window.Height <= 0)
                return false;

            IntPtr monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero)
                return false;

            var info = MONITORINFO.Create();
            if (!NativeMethods.GetMonitorInfo(monitor, ref info))
                return false;

            var screen = info.rcMonitor;
            return window.Left <= screen.Left
                   && window.Top <= screen.Top
                   && window.Right >= screen.Right
                   && window.Bottom >= screen.Bottom;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Convenience predicate for "the user is in a game or film right now".
    /// Used by the update gate and to decide whether a toast is appropriate —
    /// never to switch the colour layer off.
    /// </summary>
    public static bool ShouldStayQuiet()
    {
        try
        {
            if (NativeMethods.SHQueryUserNotificationState(out int state) == 0 && state == QUNS_BUSY)
                return true;
        }
        catch
        {
            // Ignore.
        }

        return IsExclusiveFullscreenActive() || IsForegroundCoveringMonitor();
    }
}

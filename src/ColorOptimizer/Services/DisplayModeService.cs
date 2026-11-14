using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using ColorOptimizer.Native;

namespace ColorOptimizer.Services;

public sealed record DisplayMode(int Width, int Height, int RefreshRate)
{
    public override string ToString() => RefreshRate > 0
        ? $"{Width} x {Height} @ {RefreshRate} Hz"
        : $"{Width} x {Height}";
}

/// <summary>
/// Enumerates supported display modes and applies resolution / refresh /
/// stretched 4:3 scaling changes via ChangeDisplaySettingsEx.
///
/// Every change is validated with a CDS_TEST pass first, and is built on top of
/// the *current* DEVMODE rather than a blank one — drivers reject a bare
/// width/height request that omits bits-per-pixel, and several refuse modes
/// they would happily accept in a test. See <see cref="Apply"/>.
/// </summary>
public sealed class DisplayModeService
{
    public DisplayMode GetCurrent()
    {
        var dm = DEVMODE.Create();
        if (DisplaySettingsApi.EnumDisplaySettings(null, DisplaySettingsApi.ENUM_CURRENT_SETTINGS, ref dm))
            return new DisplayMode(dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency);

        return new DisplayMode(0, 0, 60);
    }

    /// <summary>The current mode, used to roll back when an apply fails.</summary>
    public DisplayMode Capture() => GetCurrent();

    public List<DisplayMode> GetResolutions()
    {
        var set = new HashSet<(int w, int h)>();
        int i = 0;
        while (true)
        {
            var dm = DEVMODE.Create();
            if (!DisplaySettingsApi.EnumDisplaySettings(null, i, ref dm))
                break;

            i++;
            if (dm.dmPelsWidth > 0 && dm.dmPelsHeight > 0)
                set.Add((dm.dmPelsWidth, dm.dmPelsHeight));

            if (i > 4096)
                break; // Defensive: a misbehaving driver must not spin forever.
        }

        return set
            .OrderByDescending(r => r.w)
            .ThenByDescending(r => r.h)
            .Select(r => new DisplayMode(r.w, r.h, 0))
            .ToList();
    }

    public List<int> GetRefreshRates(int width, int height)
    {
        var rates = new HashSet<int>();
        int i = 0;
        while (true)
        {
            var dm = DEVMODE.Create();
            if (!DisplaySettingsApi.EnumDisplaySettings(null, i, ref dm))
                break;

            i++;
            if (dm.dmPelsWidth == width && dm.dmPelsHeight == height && dm.dmDisplayFrequency > 0)
                rates.Add(dm.dmDisplayFrequency);

            if (i > 4096)
                break;
        }

        return rates.OrderByDescending(r => r).ToList();
    }

    /// <summary>True when the given mode is supported, checked without switching to it.</summary>
    public bool IsSupported(int width, int height, int refreshRate, bool stretched)
    {
        var built = BuildDevMode(width, height, refreshRate, stretched);
        if (built is null)
            return false;

        var mode = built.Value;
        int test = DisplaySettingsApi.ChangeDisplaySettingsEx(
            null, ref mode, IntPtr.Zero, DisplaySettingsApi.CDS_TEST, IntPtr.Zero);

        return test == DisplaySettingsApi.DISP_CHANGE_SUCCESSFUL;
    }

    /// <summary>
    /// Applies a resolution change and persists it to the registry.
    /// Tests the mode first, so an unsupported request is rejected without the
    /// screen ever flickering.
    /// </summary>
    public DisplayChangeResult Apply(int width, int height, int refreshRate, bool stretched)
    {
        var dm = BuildDevMode(width, height, refreshRate, stretched);
        if (dm is null)
            return DisplayChangeResult.Fail("The current display mode could not be read.");

        var mode = dm.Value;

        int test = DisplaySettingsApi.ChangeDisplaySettingsEx(
            null, ref mode, IntPtr.Zero, DisplaySettingsApi.CDS_TEST, IntPtr.Zero);

        if (test != DisplaySettingsApi.DISP_CHANGE_SUCCESSFUL)
            return Interpret(test);

        int result = DisplaySettingsApi.ChangeDisplaySettingsEx(
            null, ref mode, IntPtr.Zero, DisplaySettingsApi.CDS_UPDATEREGISTRY, IntPtr.Zero);

        return Interpret(result);
    }

    /// <summary>Restores the display settings stored in the registry.</summary>
    public DisplayChangeResult ResetToDefault()
    {
        int result = DisplaySettingsApi.ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        return Interpret(result);
    }

    /// <summary>
    /// Builds a DEVMODE from the live mode, overriding only the fields the user
    /// asked for. Returns null when the current mode cannot be read.
    /// </summary>
    private static DEVMODE? BuildDevMode(int width, int height, int refreshRate, bool stretched)
    {
        var dm = DEVMODE.Create();
        if (!DisplaySettingsApi.EnumDisplaySettings(null, DisplaySettingsApi.ENUM_CURRENT_SETTINGS, ref dm))
            return null;

        dm.dmPelsWidth = width;
        dm.dmPelsHeight = height;
        dm.dmFields = DisplaySettingsApi.DM_PELSWIDTH | DisplaySettingsApi.DM_PELSHEIGHT;

        // 0 means "keep the current refresh rate" rather than "ask for 0 Hz",
        // which every driver rejects.
        if (refreshRate > 0)
        {
            dm.dmDisplayFrequency = refreshRate;
            dm.dmFields |= DisplaySettingsApi.DM_DISPLAYFREQUENCY;
        }

        if (stretched)
        {
            dm.dmDisplayFixedOutput = DisplaySettingsApi.DMDFO_STRETCH;
            dm.dmFields |= DisplaySettingsApi.DM_DISPLAYFIXEDOUTPUT;
        }

        // When not stretching, the field is left alone entirely. Setting it to
        // DMDFO_DEFAULT (0) looks harmless but is rejected by the driver for a
        // mode that is otherwise perfectly valid — including the current one —
        // which made even a CDS_TEST of the live mode fail.

        return dm;
    }

    private static DisplayChangeResult Interpret(int result) => result switch
    {
        DisplaySettingsApi.DISP_CHANGE_SUCCESSFUL => DisplayChangeResult.Ok(),
        DisplaySettingsApi.DISP_CHANGE_RESTART => DisplayChangeResult.Ok("Applied. A restart may be required for it to fully take effect."),
        DisplaySettingsApi.DISP_CHANGE_BADMODE => DisplayChangeResult.Fail("The graphics mode is not supported by your display."),
        DisplaySettingsApi.DISP_CHANGE_FAILED => DisplayChangeResult.Fail("The display driver failed the requested graphics mode."),
        DisplaySettingsApi.DISP_CHANGE_BADFLAGS => DisplayChangeResult.Fail("Invalid flags were passed to the display API."),
        DisplaySettingsApi.DISP_CHANGE_BADPARAM => DisplayChangeResult.Fail("The requested display parameters are invalid."),
        DisplaySettingsApi.DISP_CHANGE_NOTUPDATED => DisplayChangeResult.Fail("The settings could not be written to the registry."),
        _ => DisplayChangeResult.Fail($"The display change failed (code 0x{result:X8}).")
    };
}

public readonly record struct DisplayChangeResult(bool Success, string? Message)
{
    public static DisplayChangeResult Ok(string? message = null) => new(true, message);
    public static DisplayChangeResult Fail(string message) => new(false, message);
}

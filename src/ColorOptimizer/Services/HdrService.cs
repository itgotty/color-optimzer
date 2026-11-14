using System;
using System.Runtime.InteropServices;
using ColorOptimizer.Native;

namespace ColorOptimizer.Services;

public sealed record HdrState(bool Supported, bool Enabled);

/// <summary>
/// Queries and toggles HDR (advanced color) for the active display paths
/// using the Windows Display Config API. Best-effort: unsupported monitors
/// simply report Supported = false.
/// </summary>
public static class HdrService
{
    public static HdrState GetState()
    {
        if (!TryGetActivePaths(out var paths))
            return new HdrState(false, false);

        bool supported = false;
        bool enabled = false;

        foreach (var path in paths)
        {
            var info = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
            info.header.type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
            info.header.size = Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>();
            info.header.adapterId = path.targetInfo.adapterId;
            info.header.id = path.targetInfo.id;

            if (DisplayConfigApi.DisplayConfigGetDeviceInfo(ref info) == DisplayConfigApi.ERROR_SUCCESS)
            {
                supported |= info.AdvancedColorSupported;
                enabled |= info.AdvancedColorEnabled;
            }
        }

        return new HdrState(supported, enabled);
    }

    /// <summary>Enables or disables HDR. Returns null on success, otherwise a message.</summary>
    public static string? SetEnabled(bool enable)
    {
        if (!TryGetActivePaths(out var paths))
            return "No active display paths were found.";

        int applied = 0;
        foreach (var path in paths)
        {
            var set = new DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE();
            set.header.type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE;
            set.header.size = Marshal.SizeOf<DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE>();
            set.header.adapterId = path.targetInfo.adapterId;
            set.header.id = path.targetInfo.id;
            set.value = enable ? 1u : 0u;

            if (DisplayConfigApi.DisplayConfigSetDeviceInfo(ref set) == DisplayConfigApi.ERROR_SUCCESS)
                applied++;
        }

        return applied > 0 ? null : "Windows refused the HDR change for this display.";
    }

    private static bool TryGetActivePaths(out DISPLAYCONFIG_PATH_INFO[] paths)
    {
        paths = Array.Empty<DISPLAYCONFIG_PATH_INFO>();
        try
        {
            int res = DisplayConfigApi.GetDisplayConfigBufferSizes(
                DisplayConfigApi.QDC_ONLY_ACTIVE_PATHS,
                out uint numPaths,
                out uint numModes);

            if (res != DisplayConfigApi.ERROR_SUCCESS || numPaths == 0)
                return false;

            paths = new DISPLAYCONFIG_PATH_INFO[(int)numPaths];
            var modes = new DISPLAYCONFIG_MODE_INFO[(int)numModes];
            uint p = numPaths, m = numModes;

            res = DisplayConfigApi.QueryDisplayConfig(
                DisplayConfigApi.QDC_ONLY_ACTIVE_PATHS,
                ref p,
                paths,
                ref m,
                modes,
                IntPtr.Zero);

            return res == DisplayConfigApi.ERROR_SUCCESS && p > 0;
        }
        catch
        {
            return false;
        }
    }
}

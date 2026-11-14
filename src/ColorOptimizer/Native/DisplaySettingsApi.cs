using System;
using System.Runtime.InteropServices;

namespace ColorOptimizer.Native;

/// <summary>
/// P/Invoke declarations for display-mode enumeration and switching
/// (user32.dll: EnumDisplaySettings / ChangeDisplaySettingsEx).
/// </summary>
public static class DisplaySettingsApi
{
    public const int ENUM_CURRENT_SETTINGS = -1;

    public const int CDS_UPDATEREGISTRY = 0x00000001;
    public const int CDS_TEST = 0x00000002;
    public const int CDS_FULLSCREEN = 0x00000004;
    public const int CDS_GLOBAL = 0x00000008;
    public const int CDS_NORESET = 0x10000000;

    public const int DM_ORIENTATION = 0x00000001;
    public const int DM_BITSPERPEL = 0x00040000;
    public const int DM_PELSWIDTH = 0x00080000;
    public const int DM_PELSHEIGHT = 0x00100000;
    public const int DM_DISPLAYFLAGS = 0x00200000;
    public const int DM_DISPLAYFREQUENCY = 0x00400000;
    public const int DM_POSITION = 0x00000020;
    public const int DM_DISPLAYFIXEDOUTPUT = 0x20000000;

    /// <summary>2 = DMDFO_STRETCH. The 2-bit DMDFO field occupies the low bits of dmDisplayFixedOutput.</summary>
    public const int DMDFO_DEFAULT = 0x00000000;
    public const int DMDFO_STRETCH = 0x00000002;
    public const int DMDFO_CENTER = 0x00000001;

    public const int DISP_CHANGE_SUCCESSFUL = 0;
    public const int DISP_CHANGE_RESTART = 1;
    public const int DISP_CHANGE_FAILED = -1;
    public const int DISP_CHANGE_BADMODE = -2;
    public const int DISP_CHANGE_NOTUPDATED = -3;
    public const int DISP_CHANGE_BADFLAGS = -4;
    public const int DISP_CHANGE_BADPARAM = -5;

    // Entry points are named explicitly rather than relying on CharSet mapping:
    // resolving the A variant would marshal the 32-character name fields as
    // single-byte, shifting every later field and making the struct size wrong.
    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)]
    public static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsExW", CharSet = CharSet.Unicode)]
    public static extern bool EnumDisplaySettingsEx(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode, int dwFlags);

    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)]
    public static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, int dwflags, IntPtr lParam);

    /// <summary>NULL DEVMODE overload: restores the display settings stored in the registry.</summary>
    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)]
    public static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, IntPtr lpDevMode, IntPtr hwnd, int dwflags, IntPtr lParam);
}

/// <summary>
/// DEVMODE, laid out exactly as the 220-byte DEVMODEW that user32 expects.
///
/// The size is not a detail: <c>ChangeDisplaySettingsEx</c> rejects the call with
/// DISP_CHANGE_FAILED (-1) for *any* mode — including the mode already active —
/// when dmSize does not match the struct Windows knows. An earlier version of
/// this struct stopped at dmDisplayFrequency (188 bytes) and every resolution
/// change failed on real hardware. The trailing fields below exist purely to
/// reach the correct size; they are still the genuine layout.
/// </summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct DEVMODE
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string dmDeviceName;

    public short dmSpecVersion;
    public short dmDriverVersion;
    public short dmSize;
    public short dmDriverExtra;
    public int dmFields;

    public int dmPositionX;
    public int dmPositionY;
    public int dmDisplayOrientation;
    public int dmDisplayFixedOutput;

    public short dmColor;
    public short dmDuplex;
    public short dmYResolution;
    public short dmTTOption;
    public short dmCollate;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string dmFormName;

    public short dmLogPixels;
    public int dmBitsPerPel;
    public int dmPelsWidth;
    public int dmPelsHeight;
    public int dmDisplayFlags;
    public int dmDisplayFrequency;

    // Everything below is required for the struct to be 220 bytes. Color Optimizer never
    // sets these, but omitting them makes every display change fail.
    public int dmICMMethod;
    public int dmICMIntent;
    public int dmMediaType;
    public int dmDitherType;
    public int dmReserved1;
    public int dmReserved2;
    public int dmPanningWidth;
    public int dmPanningHeight;

    public static DEVMODE Create() => new()
    {
        dmDeviceName = string.Empty,
        dmFormName = string.Empty,
        dmSize = (short)Marshal.SizeOf<DEVMODE>()
    };
}

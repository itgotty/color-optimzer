using System.Runtime.InteropServices;

namespace ColorOptimizer.Native;

/// <summary>
/// P/Invoke declarations for the Windows Magnification API (Magnification.dll).
/// Color Optimizer uses <c>MagSetFullscreenColorEffect</c> to draw a colour transform
/// layer over the whole desktop — it changes what the screen shows and never
/// touches the game process or its files.
/// </summary>
public static class MagnificationApi
{
    private const string Dll = "Magnification.dll";

    [DllImport(Dll, CallingConvention = CallingConvention.Winapi, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool MagInitialize();

    [DllImport(Dll, CallingConvention = CallingConvention.Winapi, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool MagUninitialize();

    [DllImport(Dll, CallingConvention = CallingConvention.Winapi, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool MagSetFullscreenColorEffect(ref MAGCOLOREFFECT pEffect);

    [DllImport(Dll, CallingConvention = CallingConvention.Winapi, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool MagGetFullscreenColorEffect(ref MAGCOLOREFFECT pEffect);
}

/// <summary>
/// A 5x5 colour transform matrix, stored row-major (25 floats).
/// Row 0 = output red, row 1 = output green, row 2 = output blue,
/// row 3 = output alpha, row 4 = translation/dummy (kept identity).
/// Each output channel is a linear combination of R, G, B, A plus a constant.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct MAGCOLOREFFECT
{
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 25)]
    public float[] transform;
}

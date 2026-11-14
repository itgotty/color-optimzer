using System;
using System.Runtime.InteropServices;

namespace ColorOptimizer.Native;

/// <summary>
/// Minimal NVAPI bindings used to drive NVIDIA Digital Vibrance. Function
/// pointers are obtained through nvapi_QueryInterface; all calls degrade
/// gracefully on AMD/Intel where nvapi64.dll is not present.
///
/// Every call now reports its <c>NvAPI_Status</c> instead of collapsing to a
/// bool. Without the code there is no way to tell "no NVIDIA GPU" apart from
/// "the driver refused this call on this display", and those need very
/// different handling in the UI.
/// </summary>
public static class NvApi
{
    private const uint NVAPI_MAX_PHYSICAL_GPUS = 64;

    private const uint Id_Initialize = 0x0150E828;
    private const uint Id_Unload = 0xD22BDD7E;
    private const uint Id_EnumPhysicalGPUs = 0xE5AC921F;
    private const uint Id_GPU_GetDigitalVibrance = 0x0153BB0C;
    private const uint Id_GPU_SetDigitalVibrance = 0x294D0804;

    private const string Dll64 = "nvapi64.dll";
    private const string Dll32 = "nvapi.dll";

    // NvAPI_Status values worth naming.
    public const int Ok = 0;
    public const int Error = -1;
    public const int LibraryNotFound = -2;
    public const int NoImplementation = -3;
    public const int ApiNotInitialized = -4;
    public const int InvalidArgument = -5;
    public const int NvidiaDeviceNotFound = -6;
    public const int InvalidHandle = -8;
    public const int ExpectedPhysicalGpuHandle = -101;
    public const int InvalidCombination = -103;
    public const int NotSupported = -104;
    public const int InvalidDisplay = -108;
    public const int InvalidValue = -110;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvApi_Initialize_t();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvApi_Unload_t();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvApi_EnumPhysicalGPUs_t([Out] IntPtr[] handles, out uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvApi_GPU_GetDigitalVibrance_t(IntPtr hGpu, out uint vibranceLevel);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvApi_GPU_SetDigitalVibrance_t(IntPtr hGpu, uint vibranceLevel);

    private static readonly bool _available = TryLoad(out _);
    private static IntPtr _gpuHandle;

    /// <summary>True if the NVIDIA API is available (an NVIDIA GPU is present).</summary>
    public static bool IsAvailable => _available;

    /// <summary>True once Initialise succeeded and a physical GPU handle was taken.</summary>
    public static bool IsInitialized => _gpuHandle != IntPtr.Zero;

    public static bool Initialize()
    {
        if (!_available)
            return false;

        try
        {
            int status = Invoke<NvApi_Initialize_t>(Id_Initialize)();

            // NVAPI_OK or "already initialised" both mean we can proceed.
            if (status != Ok && status != ApiNotInitialized && status != Error)
            {
                LastInitializeStatus = status;
                return false;
            }

            LastInitializeStatus = status;

            var handles = new IntPtr[NVAPI_MAX_PHYSICAL_GPUS];
            int enumStatus = Invoke<NvApi_EnumPhysicalGPUs_t>(Id_EnumPhysicalGPUs)(handles, out uint count);

            if (enumStatus != Ok || count == 0)
                return false;

            _gpuHandle = handles[0];
            return _gpuHandle != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
    }

    public static int LastInitializeStatus { get; private set; } = int.MinValue;

    /// <summary>True when the driver exports the setter at all.</summary>
    public static bool HasSetEntryPoint => HasExport(Id_GPU_SetDigitalVibrance);

    /// <summary>True when the driver exports the getter at all.</summary>
    public static bool HasGetEntryPoint => HasExport(Id_GPU_GetDigitalVibrance);

    private static bool HasExport(uint id)
    {
        if (!_available)
            return false;

        try
        {
            return QueryInterface(IntPtr.Size == 8 ? Dll64 : Dll32, id) != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True when the driver exposes the vibrance entry points at all.</summary>
    public static bool HasDigitalVibranceEntryPoints => HasSetEntryPoint && HasGetEntryPoint;

    /// <summary>Reads the current driver-side vibrance. Returns the raw NVAPI status.</summary>
    public static int GetDigitalVibrance(out uint level)
    {
        level = 0;

        if (!_available || _gpuHandle == IntPtr.Zero)
            return NvidiaDeviceNotFound;

        try
        {
            return Invoke<NvApi_GPU_GetDigitalVibrance_t>(Id_GPU_GetDigitalVibrance)(_gpuHandle, out level);
        }
        catch (EntryPointNotFoundException)
        {
            return NoImplementation;
        }
        catch
        {
            return Error;
        }
    }

    /// <summary>Sets driver-side vibrance (0..100). Returns the raw NVAPI status.</summary>
    public static int SetDigitalVibrance(uint level)
    {
        if (!_available || _gpuHandle == IntPtr.Zero)
            return NvidiaDeviceNotFound;

        try
        {
            return Invoke<NvApi_GPU_SetDigitalVibrance_t>(Id_GPU_SetDigitalVibrance)(
                _gpuHandle, Math.Min(level, 100u));
        }
        catch (EntryPointNotFoundException)
        {
            return NoImplementation;
        }
        catch
        {
            return Error;
        }
    }

    /// <summary>Convenience wrapper used by the UI.</summary>
    public static bool TrySetDigitalVibrance(uint level, out int status)
    {
        status = SetDigitalVibrance(level);
        return status == Ok;
    }

    public static string DescribeStatus(int status) => status switch
    {
        Ok => "OK",
        LibraryNotFound => "nvapi not found",
        NoImplementation => "function not exported by this driver",
        ApiNotInitialized => "nvapi not initialised",
        InvalidArgument => "invalid argument",
        NvidiaDeviceNotFound => "no NVIDIA device",
        InvalidHandle => "invalid GPU handle",
        ExpectedPhysicalGpuHandle => "wrong GPU handle type",
        InvalidCombination => "invalid combination",
        NotSupported => "not supported on this GPU/display",
        InvalidDisplay => "invalid display",
        InvalidValue => "invalid value",
        _ => $"NVAPI status {status}"
    };

    public static void Unload()
    {
        if (!_available)
            return;

        try
        {
            Invoke<NvApi_Unload_t>(Id_Unload)();
        }
        catch
        {
            // Best effort.
        }
        finally
        {
            _gpuHandle = IntPtr.Zero;
        }
    }

    private static bool TryLoad(out string? dll)
    {
        dll = null;
        try
        {
            QueryInterface(IntPtr.Size == 8 ? Dll64 : Dll32, Id_Initialize);
            dll = IntPtr.Size == 8 ? Dll64 : Dll32;
            return true;
        }
        catch (DllNotFoundException)
        {
            if (IntPtr.Size == 8)
            {
                try
                {
                    QueryInterface(Dll32, Id_Initialize);
                    dll = Dll32;
                    return true;
                }
                catch (DllNotFoundException)
                {
                    return false;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static T Invoke<T>(uint id) where T : class
    {
        var dll = IntPtr.Size == 8 ? Dll64 : Dll32;
        IntPtr ptr = QueryInterface(dll, id);
        if (ptr == IntPtr.Zero)
            throw new EntryPointNotFoundException($"NVAPI function 0x{id:X8} not found.");

        return Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr QueryInterface64(uint id);

    [DllImport("nvapi.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr QueryInterface32(uint id);

    private static IntPtr QueryInterface(string dll, uint id)
    {
        return dll == Dll64 ? QueryInterface64(id) : QueryInterface32(id);
    }
}

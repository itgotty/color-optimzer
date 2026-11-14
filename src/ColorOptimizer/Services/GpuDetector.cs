using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace ColorOptimizer.Services;

public enum GpuVendor
{
    Unknown,
    Nvidia,
    Amd,
    Intel
}

public sealed record GpuInfo(GpuVendor Vendor, string Name)
{
    public string VendorName => Vendor switch
    {
        GpuVendor.Nvidia => "NVIDIA",
        GpuVendor.Amd => "AMD",
        GpuVendor.Intel => "Intel",
        _ => "Unknown"
    };
}

/// <summary>
/// Detects the GPU that matters for vibrance by reading the display-adapter
/// driver class from the registry — no WMI or DXGI interop needed.
///
/// A laptop usually has two adapters (Intel iGPU + NVIDIA dGPU). Returning
/// "whichever subkey came first" would silently pick the iGPU and downgrade
/// NVIDIA users to the fallback engine, so candidates are ranked instead:
/// discrete vendors first, iGPU last.
/// </summary>
public static class GpuDetector
{
    private const string AdapterClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    public static GpuInfo Detect()
    {
        var all = DetectAll();
        return all.Count > 0 ? all[0] : new GpuInfo(GpuVendor.Unknown, "Unknown");
    }

    /// <summary>All adapters, best candidate first.</summary>
    public static List<GpuInfo> DetectAll()
    {
        var found = new List<GpuInfo>();

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(AdapterClass);
            if (key == null)
                return found;

            foreach (var name in key.GetSubKeyNames())
            {
                if (!int.TryParse(name, out _))
                    continue;

                using var sub = key.OpenSubKey(name);
                if (sub == null)
                    continue;

                var desc = sub.GetValue("DriverDesc") as string;
                if (string.IsNullOrWhiteSpace(desc))
                    continue;

                var vendorId = (sub.GetValue("MatchingDeviceId") as string)?.ToLowerInvariant() ?? "";
                var vendor = ClassifyVendor(vendorId, desc!);

                found.Add(new GpuInfo(vendor, desc!));
            }
        }
        catch
        {
            // Registry access denied or malformed -> whatever we collected.
        }

        found.Sort((a, b) => Rank(b).CompareTo(Rank(a)));
        return found;
    }

    private static GpuVendor ClassifyVendor(string matchingDeviceId, string description)
    {
        if (matchingDeviceId.Contains("ven_10de"))
            return GpuVendor.Nvidia;
        if (matchingDeviceId.Contains("ven_1002") || matchingDeviceId.Contains("ven_1022"))
            return GpuVendor.Amd;
        if (matchingDeviceId.Contains("ven_8086"))
            return GpuVendor.Intel;

        // Fall back to the description when the device id is missing.
        var d = description.ToLowerInvariant();
        if (d.Contains("nvidia") || d.Contains("geforce") || d.Contains("quadro"))
            return GpuVendor.Nvidia;
        if (d.Contains("amd") || d.Contains("radeon"))
            return GpuVendor.Amd;
        if (d.Contains("intel"))
            return GpuVendor.Intel;

        return GpuVendor.Unknown;
    }

    private static int Rank(GpuInfo gpu)
    {
        int vendorRank = gpu.Vendor switch
        {
            GpuVendor.Nvidia => 40,
            GpuVendor.Amd => 30,
            GpuVendor.Intel => 10,
            _ => 0
        };

        // Integrated "UHD"/"HD Graphics" parts stay below discrete ones of the
        // same vendor; "Arc" is discrete and should not be penalised.
        var name = gpu.Name.ToLowerInvariant();
        if (name.Contains("uhd graphics") || name.Contains("hd graphics"))
            vendorRank -= 5;

        return vendorRank;
    }
}

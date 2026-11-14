using System;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using ColorOptimizer.Native;

namespace ColorOptimizer.Services;

/// <summary>
/// Applies a real gamma curve (and the Dark Boost gain) through the GPU lookup
/// table via <c>SetDeviceGammaRamp</c>.
///
/// Why this exists: a 5x5 colour matrix is a purely linear transform, so it
/// cannot bend mid-tones — it can only scale them (which clips highlights and
/// washes out blacks). A gamma LUT can, so Feature 4's Gamma slider lives here
/// and the matrix is left to do saturation, hue and contrast.
///
/// The original ramps are captured on <see cref="Initialize"/> and restored by
/// <see cref="Restore"/>, which is called on exit and whenever the effect is
/// neutral, so Color Optimizer never leaves the screen altered.
/// </summary>
public sealed class GammaRampService : IDisposable
{
    private readonly object _gate = new();
    private readonly List<DisplayChannel> _channels = new();

    private bool _initialized;
    private bool _canWrite = true;

    /// <summary>Why the last ramp write failed, or null when it worked.</summary>
    public string? LastError { get; private set; }

    /// <summary>True when the display refused the last ramp write.</summary>
    public bool WritesRefused => _initialized && !_canWrite;
    private float _blackLevel;
    private float _gamma = 1f;
    private float _boost = 1f;
    private float _tintR = 1f;
    private float _tintG = 1f;
    private float _tintB = 1f;

    public bool IsAvailable
    {
        get
        {
            lock (_gate)
                // _canWrite is measured by writing the saved ramp once during
        // Initialize(). Without it the app would claim the ramp works on HDR and
        // virtual displays, where SetDeviceGammaRamp quietly returns FALSE.
        return _initialized && _channels.Count > 0 && _canWrite;
        }
    }

    /// <summary>Opens a device context per active display and saves its ramp.</summary>
    public bool Initialize()
    {
        lock (_gate)
        {
            if (_initialized)
                return _channels.Count > 0;

            _initialized = true;

            try
            {
                var device = DISPLAY_DEVICE.Create();
                for (uint i = 0; NativeMethods.EnumDisplayDevices(null, i, ref device, 0); i++)
                {
                    bool attached = (device.StateFlags & DISPLAY_DEVICE.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0;
                    bool mirror = (device.StateFlags & DISPLAY_DEVICE.DISPLAY_DEVICE_MIRRORING_DRIVER) != 0;
                    if (!attached || mirror || string.IsNullOrEmpty(device.DeviceName))
                        continue;

                    IntPtr dc = NativeMethods.CreateDC(null, device.DeviceName, null, IntPtr.Zero);
                    if (dc == IntPtr.Zero)
                        continue;

                    var saved = new ushort[3 * 256];
                    bool haveSaved = NativeMethods.GetDeviceGammaRamp(dc, saved);

                    var channel = new DisplayChannel(device.DeviceName, dc, haveSaved ? saved : null);
                    _channels.Add(channel);

                    // Reset the enumerator struct for the next call: EnumDisplayDevices
                    // expects cb to be re-initialised each iteration.
                    device = DISPLAY_DEVICE.Create();
                }
            }
            catch
            {
                // A driver that refuses DC creation simply means no gamma support.
            }

            // Probe: writing the ramp that is already active changes nothing visible,
        // but it tells us whether this display accepts ramp writes at all.
        if (_channels.Count > 0)
        {
            var probe = _channels[0];

            try
            {
                // Some displays give no saved ramp; skip the probe rather than pass null.
                _canWrite = probe.SavedRamp == null
                    || NativeMethods.SetDeviceGammaRamp(probe.Dc, probe.SavedRamp);

                if (!_canWrite)
                    LastError = "SetDeviceGammaRamp refused at start-up (Win32 " + Marshal.GetLastWin32Error() + ")";
            }
            catch (Exception ex)
            {
                _canWrite = false;
                LastError = ex.GetType().Name + ": " + ex.Message;
            }
        }

        return _channels.Count > 0;
        }
    }

    /// <summary>
    /// Sets the gamma exponent and boost multiplier. Both are applied on the
    /// next <see cref="Apply"/>. Neutral values (1.0 / 1.0) restore the saved
    /// ramps instead of writing a synthetic identity, which keeps the panel
    /// exactly as the user's colour profile left it.
    /// </summary>
    public void SetParameters(float gamma, float boost) => SetParameters(gamma, boost, 1f, 1f, 1f);

    /// <summary>As above, with a per-channel tint applied to the boosted output.</summary>
    public void SetParameters(float gamma, float boost, float tintR, float tintG, float tintB)
    {
        lock (_gate)
        {
            _gamma = Math.Clamp(gamma, 0.1f, 10f);
            _boost = Math.Clamp(boost, 0.1f, 8f);
            _tintR = Math.Clamp(tintR, 0f, 1f);
            _tintG = Math.Clamp(tintG, 0f, 1f);
            _tintB = Math.Clamp(tintB, 0f, 1f);
        }
    }

    public void SetParameters(float gamma, float boost, float tintR, float tintG, float tintB, float blackLevel)
    {
        lock (_gate)
        {
            _blackLevel = Math.Clamp(blackLevel, 0f, 0.5f);
        }

        SetParameters(gamma, boost, tintR, tintG, tintB);
    }

    public bool Apply()
    {
        lock (_gate)
        {
            if (!_initialized || _channels.Count == 0)
                return false;

            bool neutral = Math.Abs(_gamma - 1f) < 0.001f && Math.Abs(_boost - 1f) < 0.001f && Math.Abs(_blackLevel) < 0.001f;

            // Dark Boost is on: the ramp may only brighten from here on.
            bool boostActive = _boost > 1.001f || _blackLevel > 0.001f;

            try
            {
                bool allAccepted = true;
                int lastError = 0;

                foreach (var channel in _channels)
                {
                    bool accepted;

                    if (neutral)
                    {
                        accepted = channel.SavedRamp == null
                            || NativeMethods.SetDeviceGammaRamp(channel.Dc, channel.SavedRamp);
                    }
                    else
                    {
                        accepted = NativeMethods.SetDeviceGammaRamp(
                            channel.Dc, BuildRamp(_gamma, _boost, _tintR, _tintG, _tintB, _blackLevel, boostActive));
                    }

                    if (!accepted)
                    {
                        allAccepted = false;
                        lastError = Marshal.GetLastWin32Error();
                    }
                }

                if (!allAccepted)
                {
                    // Transient: a game switching modes can make one write fail. Keep
                    // _canWrite so the next apply (watchdog) simply tries again.
                    LastError = "SetDeviceGammaRamp refused (Win32 " + lastError + ")";
                }
                else
                {
                    LastError = null;
                }

                return allAccepted;
            }
            catch (Exception ex)
            {
                _canWrite = false;
                LastError = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }
    }

    /// <summary>Puts every display back to the ramp captured at start-up.</summary>
    public void Restore()
    {
        lock (_gate)
        {
            _gamma = 1f;
            _boost = 1f;
            _tintR = 1f;
            _tintG = 1f;
            _tintB = 1f;

            foreach (var channel in _channels)
            {
                try
                {
                    if (channel.SavedRamp != null)
                        NativeMethods.SetDeviceGammaRamp(channel.Dc, channel.SavedRamp);
                }
                catch
                {
                    // Best effort.
                }
            }
        }
    }

    /// <summary>
    /// Builds a 3 x 256 ramp: <c>out = ((in / 255) ^ (1 / gamma)) * boost</c>,
    /// clamped to full scale. Values are monotonic, as the driver requires.
    /// </summary>
    public static ushort[] BuildRamp(float gamma, float boost) =>
        BuildRamp(gamma, boost, 1f, 1f, 1f);

    /// <summary>
    /// Tinted variant used by Dark Boost. Each channel gets its own gain, which
    /// is how a white/green/amber boost is produced without a second overlay
    /// pass. Channel gains above 1 are clamped per channel after shaping.
    /// </summary>
    public static ushort[] BuildRamp(float gamma, float boost, float redGain, float greenGain, float blueGain) =>
        BuildRamp(gamma, boost, redGain, greenGain, blueGain, 0f);

    /// <summary>
    /// Shadow lift raises the black point towards grey. Only positive values are
    /// accepted: a negative lift would make dark areas darker than the original,
    /// which is never what the feature is for.
    /// </summary>
    public static ushort[] BuildRamp(
        float gamma, float boost, float redGain, float greenGain, float blueGain,
        float blackLevel, bool floorToInput = false)
    {
        var ramp = new ushort[3 * 256];
        double exponent = 1.0 / Math.Clamp(gamma, 0.1f, 10.0);

        for (int i = 0; i < 256; i++)
        {
            double normalized = i / 255.0;
            double shaped = Math.Pow(normalized, exponent) * boost;

            // Raise the black point. Only positive lifts reach this function.
            shaped = blackLevel + shaped * (1.0 - blackLevel);

            // The floor guarantees "brighter, never darker": the tint may hold a
            // channel back, but never below the value the pixel already had.
            double floor = floorToInput ? normalized : double.NegativeInfinity;

            ramp[i] = ClampToRamp(Math.Max(floor, shaped * redGain));
            ramp[256 + i] = ClampToRamp(Math.Max(floor, shaped * greenGain));
            ramp[512 + i] = ClampToRamp(Math.Max(floor, shaped * blueGain));
        }

        // Windows silently rejects ramps that stray too far from the identity curve
        // and requires them to be non-decreasing. Clamp so a strong boost is
        // weakened instead of refused (a refusal would leave the screen unboosted).
        for (int c = 0; c < 3; c++)
        {
            int baseIdx = c * 256;
            ushort previous = 0;

            for (int i = 0; i < 256; i++)
            {
                int identity = i * 257;
                int value = Math.Clamp(ramp[baseIdx + i], Math.Max(0, identity - 30000), Math.Min(65535, identity + 30000));
                if (value < previous)
                    value = previous;

                ramp[baseIdx + i] = (ushort)value;
                previous = (ushort)value;
            }
        }

        return ramp;
    }

    private static ushort ClampToRamp(double value)
    {
        if (value > 1.0)
            value = 1.0;
        if (value < 0.0)
            value = 0.0;

        return (ushort)Math.Round(value * 65535.0);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            Restore();

            foreach (var channel in _channels)
            {
                try
                {
                    NativeMethods.DeleteDC(channel.Dc);
                }
                catch
                {
                    // Best effort.
                }
            }

            _channels.Clear();
            _initialized = false;
        }
    }

    private sealed class DisplayChannel
    {
        public DisplayChannel(string name, IntPtr dc, ushort[]? savedRamp)
        {
            Name = name;
            Dc = dc;
            SavedRamp = savedRamp;
        }

        public string Name { get; }

        public IntPtr Dc { get; }

        public ushort[]? SavedRamp { get; }
    }
}

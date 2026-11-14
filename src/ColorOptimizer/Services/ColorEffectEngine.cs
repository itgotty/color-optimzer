using System;
using System.Runtime.InteropServices;
using System.Threading;
using ColorOptimizer.Models;
using ColorOptimizer.Native;

namespace ColorOptimizer.Services;

/// <summary>
/// Owns the Magnification API session and applies the colour transform to the
/// whole desktop.
///
/// Two cooperating halves, because a 5x5 matrix cannot do everything:
///   • the matrix (MagSetFullscreenColorEffect) does saturation, vibrance,
///     hue and contrast — all linear operations;
///   • the gamma LUT (<see cref="GammaRampService"/>) does gamma and the
///     Dark Boost gain — non-linear operations a matrix physically cannot bend.
///
/// Everything is idempotent and reversible: at neutral settings the screen is
/// left exactly as it was, and <see cref="Dispose"/> restores the original ramps
/// and unloads the Magnification API.
/// </summary>
public sealed class ColorEffectEngine : IDisposable
{
    private readonly object _gate = new();
    private readonly GammaRampService _ramp = new();

    private bool _initialized;
    private float _boost = 1f;
    private AppSettings? _lastSettings;
    private float _blackLevel;
    private string _tint = "White";

    // Rec.709 luminance weights used to keep perceived brightness stable.
    private const float Lr = 0.2126f;
    private const float Lg = 0.7152f;
    private const float Lb = 0.0722f;

    public bool IsInitialized => _initialized;

    /// <summary>True when the gamma LUT is usable; false means gamma falls back to a matrix gain.</summary>
    public bool GammaRampAvailable => _ramp.IsAvailable;

    /// <summary>True when the display refuses gamma-ramp writes (HDR, virtual display).</summary>
    public bool RampWritesRefused => _ramp.WritesRefused;

    /// <summary>True when the last gamma-ramp write was accepted by the display.</summary>
    public bool LastRampApplied { get; private set; }

    /// <summary>Why the last ramp write failed, for the status line.</summary>
    public string? RampError => _ramp.LastError;

    /// <summary>Extra saturation contributed by the (AMD/Intel) vibrance fallback, 0..3.</summary>
    public float VibranceFallbackFactor { get; set; }

    /// <summary>
    /// Transient multiplier used by Dark Boost while its key is held. 1.0 = off.
    /// Kept separate from the persisted settings so releasing the key restores
    /// the previous state exactly.
    /// </summary>
    public float Boost
    {
        get
        {
            lock (_gate)
                return _boost;
        }
    }

    private System.Threading.SynchronizationContext? _uiContext;

    public bool Initialize()
    {
        _uiContext = System.Threading.SynchronizationContext.Current;

        lock (_gate)
        {
            try
            {
                _initialized = MagnificationApi.MagInitialize();
            }
            catch
            {
                _initialized = false;
            }

            try
            {
                _ramp.Initialize();
            }
            catch
            {
                // Gamma is optional; the matrix half still works without it.
            }

            return _initialized;
        }
    }

    public static float[] Identity() => new float[]
    {
        1, 0, 0, 0, 0,
        0, 1, 0, 0, 0,
        0, 0, 1, 0, 0,
        0, 0, 0, 1, 0,
        0, 0, 0, 0, 1
    };

    /// <summary>
    /// Builds a saturation matrix for a multiplier <paramref name="s"/>
    /// (1.0 = unchanged, 3.0 = triple saturation).
    /// </summary>
    public static float[] SaturationMatrix(float s)
    {
        float inv = 1f - s;
        return new float[]
        {
            Lr * inv + s, Lg * inv,      Lb * inv,      0, 0,
            Lr * inv,      Lg * inv + s, Lb * inv,      0, 0,
            Lr * inv,      Lg * inv,      Lb * inv + s, 0, 0,
            0,             0,             0,             1, 0,
            0,             0,             0,             0, 1
        };
    }

    /// <summary>
    /// Decides whether the ramp still has to carry the boost. When "saturation on
    /// top" is on and the matrix was accepted, the boost already lives in the
    /// matrix; otherwise the ramp keeps it so brightness is never lost.
    /// </summary>
    public static float RampBoostFor(bool saturationOnTop, float boost, bool matrixApplied) =>
        saturationOnTop && matrixApplied ? 1f : boost;

    /// <summary>
    /// While true every apply is ignored and the screen is put back to neutral, so
    /// the Compare button can show the untouched picture. A sticky flag is needed
    /// because the watchdog, the sliders and the Dark Boost poll all call in.
    /// </summary>
    public bool Bypass { get; private set; }

    public void SetBypass(bool bypass)
    {
        Bypass = bypass;

        if (bypass)
        {
            ApplyIdentity();

            lock (_gate)
                _ramp.SetParameters(1f, 1f, 1f, 1f, 1f, 0f);

            LastRampApplied = _ramp.Apply();
            return;
        }

        var settings = _lastSettings;

        if (settings != null)
            ApplySettings(settings);
    }

    public bool ApplySettings(AppSettings settings)
    {
        if (Bypass)
            return false;

        if (!settings.EffectEnabled)
        {
            ApplyIdentity();
            return false;
        }

        float boost;
        lock (_gate)
            boost = _boost;

        // Gamma lives in the LUT when it is available. When it is not (locked-down
        // drivers, remote sessions, HDR panels that own the LUT), fall back to a
        // gain so the slider still does something rather than silently nothing.
        // Dark Boost takes the same route: without a writable LUT the boost has to
        // be a matrix gain or it would do nothing at all.
        _lastSettings = settings;

        // The base gamma slider only; Dark Boost never goes through GammaGainMatrix
        // because 1/gamma scales every pixel DOWN, which darkened the whole screen.
        float gammaForMatrix = _ramp.IsAvailable
            ? 1f
            : Math.Clamp((float)settings.Gamma, 0.2f, 4f);

        bool boosting = boost > 1.001f;
        var (tintR, tintG, tintB) = TintToRgb(_tint);

        // Never below zero: a crushed black point would darken the picture, and the
        // point of Dark Boost is to see more in the dark.
        float blackLevel = Math.Clamp((float)(settings.DarkBoost.BlackLevel / 100.0), 0f, 0.5f);

        // The lift must come from the gamma curve, never from a gain that clips, and
        // it must never end up below 1.0 where it would darken the picture instead.
        float rampGamma = (float)settings.Gamma;

        if (boosting)
            rampGamma = Math.Max(1.0f, (float)(settings.Gamma * settings.DarkBoost.GammaBoost()));

        // Ramp first, so the matrix knows whether it has to carry the lift itself.
        lock (_gate)
        {
            _blackLevel = blackLevel;
            _ramp.SetParameters(rampGamma, boost, tintR, tintG, tintB, blackLevel);
        }

        LastRampApplied = _ramp.Apply();

        // "Saturation on top" folds a small shadow lift into the matrix BEFORE the
        // saturation stage, so lifted colours get re-saturated. When the LUT is not
        // usable the matrix must carry the whole lift. Both use a lift that raises
        // blacks and keeps white at white: the picture can only get brighter.
        bool saturationOnTop = settings.DarkBoost.SaturationOnTop && boosting;
        bool matrixCarriesLift = boosting && (!_ramp.IsAvailable || !LastRampApplied);

        var matrix = BuildMatrix(settings, VibranceFallbackFactor, gammaForMatrix);

        if (saturationOnTop || matrixCarriesLift)
        {
            float lift = Math.Clamp((boost - 1f) * 1.5f + (matrixCarriesLift ? blackLevel : 0f), 0f, 0.35f);
            matrix = ColorMatrix.Multiply(ShadowLiftMatrix(lift), matrix);
        }

        return Apply(matrix);
    }

    /// <summary>
    /// Sets the transient Dark Boost multiplier and re-applies the gamma half.
    /// Does nothing else, so it can be called at key-repeat rate without the
    /// cost of rebuilding the colour matrix.
    /// </summary>
    public void SetBoost(float boost, double gamma, string tint = "White")
    {
        if (Bypass)
            return;

        var (r, g, b) = TintToRgb(tint);

        AppSettings? settings;

        lock (_gate)
        {
            _boost = Math.Clamp(boost, 0.1f, 8f);
            _tint = tint;
            _ramp.SetParameters((float)gamma, _boost, r, g, b, _blackLevel);
            settings = _lastSettings;
        }

        // When the LUT is not writable the boost can only arrive through the
        // colour matrix, so the matrix has to be rebuilt with the new gain.
        // Dark Boost calls this from a timer thread, but the Magnification API only
        // works on the thread that initialised it, so hop over to the UI thread.
        if (settings != null)
        {
            var ui = _uiContext;
            if (ui != null && SynchronizationContext.Current != ui)
            {
                ui.Post(_ => { try { ApplySettings(settings); } catch { } }, null);
                return;
            }

            ApplySettings(settings);
            return;
        }

        LastRampApplied = _ramp.Apply();
    }

    /// <summary>
    /// Channel gains for the three Dark Boost tints. The gains are kept near 1.0
    /// so the tint shifts colour without destroying the boost's brightness.
    /// </summary>
    public static (float r, float g, float b) TintToRgb(string? tint)
    {
        var (r, g, b) = tint switch
        {
            "Green" => (0.72f, 1.00f, 0.72f),
            "Clean" => (0.96f, 1.00f, 1.04f),   // barely-there cool neutral
            "Amber" => (1.00f, 0.82f, 0.55f),
            "Cyan" => (0.72f, 1.00f, 1.00f),
            _ => (1.00f, 1.00f, 1.00f)
        };

        // A tint must shift colour, not steal brightness. Without this Amber would
        // cost 16 % of the screen luminance and the boost would look darker than it
        // is. Scaling up so the luminance stays at 1 keeps the tint but not the loss.
        float luminance = 0.2126f * r + 0.7152f * g + 0.0722f * b;

        if (luminance > 0.01f && luminance < 1.0f)
        {
            float scale = Math.Min(1.0f / luminance, 1.6f);
            r = Math.Min(1f, r * scale);
            g = Math.Min(1f, g * scale);
            b = Math.Min(1f, b * scale);
        }

        return (r, g, b);
    }

    public bool SetSaturation(int percent)
    {
        float s = Math.Clamp(percent, 0, 300) / 100f;
        return Apply(SaturationMatrix(s));
    }

    /// <summary>
    /// Builds the single combined matrix: saturation → vibrance → hue →
    /// contrast → gamma gain (the last only for the no-LUT fallback).
    ///
    /// Composition uses row-vector convention (<c>v' = v * M</c>), matching the
    /// Magnification API and GDI+. Applying A then B is <c>Multiply(A, B)</c>,
    /// so the steps are chained left to right in visual order.
    /// </summary>
    public static float[] BuildMatrix(AppSettings s, float vibranceFallback) =>
        BuildMatrix(s, vibranceFallback, (float)s.Gamma);

    public static float[] BuildMatrix(AppSettings s, float vibranceFallback, float gammaGain)
    {
        float saturation = Math.Clamp(s.SaturationPercent, 0, 300) / 100f;

        // The AMD/Intel vibrance fallback adds saturation on top of the slider.
        if (vibranceFallback > 0f)
            saturation = Math.Clamp(saturation * (1f + Math.Clamp(vibranceFallback, 0f, 3f)), 0f, 3f);

        float contrast = (float)Math.Clamp(s.Contrast / 100.0, 0.5, 2.0);
        float hue = (float)s.Hue;

        return ColorMatrix.Multiply(
            ColorMatrix.Multiply(
                ColorMatrix.Multiply(SaturationMatrix(saturation), HueRotationMatrix(hue)),
                ContrastMatrix(contrast)),
            GammaGainMatrix(gammaGain));
    }

    /// <summary>Hue rotation matrix (standard GDI+ coefficients).</summary>
    public static float[] HueRotationMatrix(float degrees)
    {
        if (Math.Abs(degrees) < 0.0001f)
            return Identity();

        float rad = degrees * (float)Math.PI / 180f;
        float c = (float)Math.Cos(rad);
        float s = (float)Math.Sin(rad);

        return new float[]
        {
            0.213f + c * 0.787f - s * 0.213f,  0.715f - c * 0.715f - s * 0.715f,  0.072f - c * 0.072f + s * 0.928f,  0, 0,
            0.213f - c * 0.213f + s * 0.143f,  0.715f + c * 0.285f + s * 0.140f,  0.072f - c * 0.072f - s * 0.283f,  0, 0,
            0.213f - c * 0.213f - s * 0.787f,  0.715f - c * 0.715f + s * 0.715f,  0.072f + c * 0.928f + s * 0.072f,  0, 0,
            0,                                 0,                                 0,                                 1, 0,
            0,                                 0,                                 0,                                 0, 1
        };
    }

    /// <summary>Contrast matrix; <paramref name="c"/> is 0.5..2.0 (1.0 = neutral).</summary>
    public static float[] ContrastMatrix(float c)
    {
        float t = 0.5f * (1f - c);
        return new float[]
        {
            c, 0, 0, 0, t,
            0, c, 0, 0, t,
            0, 0, c, 0, t,
            0, 0, 0, 1, 0,
            0, 0, 0, 0, 1
        };
    }

    /// <summary>
    /// Per-channel gain of <c>1/gamma</c>. Linear approximation used only when
    /// the gamma LUT is unavailable — see <see cref="GammaRampService"/> for the
    /// accurate path.
    /// </summary>
    public static float[] GammaGainMatrix(float gamma)
    {
        if (Math.Abs(gamma - 1f) < 0.0001f)
            return Identity();

        float g = 1f / Math.Clamp(gamma, 0.1f, 10f);
        return new float[]
        {
            g, 0, 0, 0, 0,
            0, g, 0, 0, 0,
            0, 0, g, 0, 0,
            0, 0, 0, 1, 0,
            0, 0, 0, 0, 1
        };
    }

    /// <summary>
    /// <c>out = in * (1 - lift) + lift</c> per colour channel: black rises to
    /// <paramref name="lift"/>, white stays white. Never darker than the input.
    /// </summary>
    public static float[] ShadowLiftMatrix(float lift)
    {
        if (lift <= 0.0001f)
            return Identity();

        float s = 1f - lift;
        return new float[]
        {
            s, 0, 0, 0, lift,
            0, s, 0, 0, lift,
            0, 0, s, 0, lift,
            0, 0, 0, 1, 0,
            0, 0, 0, 0, 1
        };
    }

    /// <summary>Result of the most recent attempt to push a matrix to the driver.</summary>
    public bool LastApplySucceeded { get; private set; }

    /// <summary>Win32 error from that attempt, 0 when it worked.</summary>
    public int LastApplyError { get; private set; }

    /// <summary>True once at least one attempt has been made.</summary>
    public bool HasApplied { get; private set; }

    public bool Apply(float[] matrix25)
    {
        lock (_gate)
        {
            if (!_initialized)
            {
                LastApplySucceeded = false;
                LastApplyError = 0;
                return false;
            }

            try
            {
                var effect = new MAGCOLOREFFECT { transform = MatrixForApi(matrix25) };
                bool ok = MagnificationApi.MagSetFullscreenColorEffect(ref effect);

                HasApplied = true;
                LastApplySucceeded = ok;
                LastApplyError = ok ? 0 : Marshal.GetLastWin32Error();

                if (ok)
                    _lastApiMatrix = effect.transform;

                return ok;
            }
            catch
            {
                HasApplied = true;
                LastApplySucceeded = false;
                LastApplyError = -1;
                return false;
            }
        }
    }

    /// <summary>
    /// Converts a matrix built in Color Optimizer's convention into the one the API
    /// expects.
    ///
    /// Color Optimizer builds row-vector matrices: <c>out_i = sum_j m[i,j] * in_j + m[i,4]</c>,
    /// which is the natural way to write a saturation matrix (each row sums to 1,
    /// so white stays white). MAGCOLOREFFECT / GDI+ are column-vector: the
    /// documented examples put the translation in the LAST ROW and read the
    /// coefficients column-wise, i.e. <c>out_i = sum_j m[j,i] * in_j + m[4,i]</c>.
    ///
    /// Handing our matrix over unchanged therefore applied the transpose. The
    /// saturation matrix is not symmetric, so the visible result was that whites
    /// and greys turned magenta as saturation rose — measured: white at 300 %
    /// became (255, 0, 255). Transposing here makes the two conventions agree,
    /// and as a side effect contrast's offset and the hue direction become
    /// correct too.
    /// </summary>
    internal static float[] MatrixForApi(float[] m)
    {
        var transposed = new float[25];

        for (int row = 0; row < 5; row++)
        {
            for (int column = 0; column < 5; column++)
                transposed[column * 5 + row] = m[row * 5 + column];
        }

        return transposed;
    }

    private float[]? _lastApiMatrix;

    /// <summary>
    /// True when the matrix currently registered with Windows is still the one we
    /// set. Games, driver resets, DWM restarts and display-mode changes can drop
    /// the effect; a watchdog uses this to notice and put it back.
    /// </summary>
    public bool IsEffectIntact()
    {
        lock (_gate)
        {
            // Nothing was ever applied successfully: there is nothing to watch,
            // and retrying a failing call every few seconds would only spam the
            // driver.
            if (!_initialized || _lastApiMatrix == null)
                return true;

            try
            {
                var current = new MAGCOLOREFFECT { transform = new float[25] };

                if (!MagnificationApi.MagGetFullscreenColorEffect(ref current))
                    return false;

                var read = current.transform;

                if (read == null || read.Length < 25)
                    return false;

                for (int i = 0; i < 25; i++)
                {
                    if (Math.Abs(read[i] - _lastApiMatrix[i]) > 0.002f)
                        return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }
    }
    public bool ApplyIdentity()
    {
        lock (_gate)
        {
            _boost = 1f;
            _ramp.SetParameters(1f, 1f);
        }

        _ramp.Apply();
        return Apply(Identity());
    }

    public void Dispose()
    {
        lock (_gate)
            _boost = 1f;

        try
        {
            _ramp.Restore();
            _ramp.Dispose();
        }
        catch
        {
            // Best effort.
        }

        lock (_gate)
        {
            if (!_initialized)
                return;

            try
            {
                var effect = new MAGCOLOREFFECT { transform = Identity() };
                MagnificationApi.MagSetFullscreenColorEffect(ref effect);
                MagnificationApi.MagUninitialize();
            }
            catch
            {
                // Best effort.
            }

            _initialized = false;
        }
    }
}

/// <summary>
/// Small helpers for composing 5x5 colour matrices. Row-vector convention:
/// a colour is a row <c>[r g b a 1]</c> and the matrix is applied as
/// <c>v' = v * M</c>, so the translation column is indices 4, 9 and 14.
/// </summary>
public static class ColorMatrix
{
    public static float[] Multiply(float[] a, float[] b)
    {
        var result = new float[25];
        for (int r = 0; r < 5; r++)
        {
            for (int c = 0; c < 5; c++)
            {
                float sum = 0f;
                for (int k = 0; k < 5; k++)
                {
                    sum += a[r * 5 + k] * b[k * 5 + c];
                }

                result[r * 5 + c] = sum;
            }
        }

        return result;
    }

    /// <summary>Applies a matrix to an 8-bit RGB colour, clamped to [0,255].</summary>
    public static (byte r, byte g, byte b) Transform(float[] m, byte r, byte g, byte b)
    {
        float R = r / 255f, G = g / 255f, B = b / 255f;
        float oR = m[0] * R + m[1] * G + m[2] * B + m[4];
        float oG = m[5] * R + m[6] * G + m[7] * B + m[9];
        float oB = m[10] * R + m[11] * G + m[12] * B + m[14];
        return (
            (byte)Math.Clamp((int)(oR * 255f), 0, 255),
            (byte)Math.Clamp((int)(oG * 255f), 0, 255),
            (byte)Math.Clamp((int)(oB * 255f), 0, 255));
    }

    /// <summary>
    /// Finds the colour that lands on the requested one *after* the matrix is
    /// applied — the inverse transform.
    ///
    /// This exists because the Magnification layer filters the entire screen,
    /// including Color Optimizer's own window. A preview swatch drawn "unfiltered" is
    /// therefore filtered too, so comparing it with the result was meaningless.
    /// Pre-compensating the swatch makes it appear as the true original.
    ///
    /// Returns false when the answer lies outside the displayable range: a colour
    /// that is already fully saturated cannot be made to look unchanged through a
    /// saturation boost, whatever is drawn.
    /// </summary>
    public static bool TryUntransform(float[] m, byte r, byte g, byte b, out byte outR, out byte outG, out byte outB)
    {
        outR = r;
        outG = g;
        outB = b;

        float a = m[0], bb = m[1], c = m[2];
        float d = m[5], e = m[6], f = m[7];
        float g0 = m[10], h = m[11], i = m[12];

        float determinant = a * (e * i - f * h) - bb * (d * i - f * g0) + c * (d * h - e * g0);

        if (Math.Abs(determinant) < 1e-9f)
            return false;

        float inv = 1f / determinant;

        float i00 = (e * i - f * h) * inv;
        float i01 = (c * h - bb * i) * inv;
        float i02 = (bb * f - c * e) * inv;
        float i10 = (f * g0 - d * i) * inv;
        float i11 = (a * i - c * g0) * inv;
        float i12 = (c * d - a * f) * inv;
        float i20 = (d * h - e * g0) * inv;
        float i21 = (bb * g0 - a * h) * inv;
        float i22 = (a * e - bb * d) * inv;

        float tr = r / 255f - m[4];
        float tg = g / 255f - m[9];
        float tb = b / 255f - m[14];

        float xr = i00 * tr + i01 * tg + i02 * tb;
        float xg = i10 * tr + i11 * tg + i12 * tb;
        float xb = i20 * tr + i21 * tg + i22 * tb;

        const float slack = 0.002f;
        bool inGamut = xr >= -slack && xr <= 1f + slack
                       && xg >= -slack && xg <= 1f + slack
                       && xb >= -slack && xb <= 1f + slack;

        outR = ToByte(xr);
        outG = ToByte(xg);
        outB = ToByte(xb);

        return inGamut;
    }

    private static byte ToByte(float value) =>
        (byte)Math.Clamp((int)Math.Round(value * 255f), 0, 255);
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace ColorOptimizer.Models;

/// <summary>
/// Persisted user settings, stored as JSON in %APPDATA%\Color Optimizer\settings.json.
///
/// Every field the app has today lives here, including the ones belonging to
/// features that are not wired to UI yet, so the on-disk schema stays stable
/// and an older build can read a newer file without losing data.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Bumped when a migration is needed in <see cref="AfterLoad"/>.</summary>
    public int SchemaVersion { get; set; } = 2;

    // --- Feature 1: Saturation ------------------------------------------------
    public int SaturationPercent { get; set; } = 100;

    // --- Feature 2: Resolution / Refresh / HDR ---------------------------------
    public int? LastWidth { get; set; }
    public int? LastHeight { get; set; }
    public int? LastRefreshRate { get; set; }
    public bool HdrEnabled { get; set; }

    // --- Feature 3: Digital vibrance ------------------------------------------
    /// <summary>0..100. On NVIDIA this is the driver value; elsewhere it is a 0..100 factor.</summary>
    public int Vibrance { get; set; }

    // --- Feature 4: Fine tune --------------------------------------------------
    public double Hue { get; set; }
    public double Contrast { get; set; } = 100;
    public double Gamma { get; set; } = 1.0;

    /// <summary>Sidebar sections the user has switched off, by key (Color, Looks, ...).</summary>
    public List<string> HiddenSections { get; set; } = new();

    // --- Global behaviour ------------------------------------------------------
    public bool EffectEnabled { get; set; } = true;
    public bool FirstRunCompleted { get; set; }
    public bool StartMinimized { get; set; }

    // --- Feature 5: Per-game presets -------------------------------------------
    public List<LookPreset> Presets { get; set; } = new();

    /// <summary>Id of the preset last activated manually, or null for "current values".</summary>
    public string? ActivePresetId { get; set; }

    /// <summary>Restore the pre-game look when the bound game exits.</summary>
    public bool RestoreAfterGame { get; set; } = true;

    // --- Feature 6: Crosshair --------------------------------------------------
    public CrosshairSettings Crosshair { get; set; } = new();

    // --- Feature 10: Dark Boost ------------------------------------------------
    public DarkBoostSettings DarkBoost { get; set; } = new();

    // ------------------------------------------------------------------ helpers --

    public LookPreset? ActivePreset =>
        ActivePresetId == null ? null : Presets.FirstOrDefault(p => p.Id == ActivePresetId);

    public LookPreset? FindPreset(string? id) =>
        id == null ? null : Presets.FirstOrDefault(p => p.Id == id);

    public LookPreset? FindPresetByName(string name) =>
        Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Copies a preset's colour values onto the live settings.</summary>
    public void ApplyPreset(LookPreset preset)
    {
        SaturationPercent = preset.Saturation;
        Vibrance = preset.Vibrance;
        Hue = preset.Hue;
        Contrast = preset.Contrast;
        Gamma = preset.Gamma;
        ActivePresetId = preset.Id;
        EnsureValid();
    }

    /// <summary>Snapshots the live colour values into a new (unsaved) preset object.</summary>
    public LookPreset CaptureAs(string name) => new()
    {
        Name = string.IsNullOrWhiteSpace(name) ? "New look" : name.Trim(),
        Saturation = SaturationPercent,
        Vibrance = Vibrance,
        Hue = Hue,
        Contrast = Contrast,
        Gamma = Gamma,
        BuiltIn = false
    };

    /// <summary>The preset whose process list contains <paramref name="processName"/>, if any.</summary>
    public LookPreset? PresetForProcess(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return null;

        return Presets.FirstOrDefault(p =>
            p.Processes.Any(proc => string.Equals(proc, processName, StringComparison.OrdinalIgnoreCase)));
    }

    public void EnsureValid()
    {
        SaturationPercent = Math.Clamp(SaturationPercent, 100, 300);
        Vibrance = Math.Clamp(Vibrance, 0, 100);
        Contrast = Math.Clamp(Contrast, 50, 200);
        Gamma = Math.Clamp(Gamma, 0.5, 2.5);
        Hue = Math.Clamp(Hue, -180, 180);

        HiddenSections ??= new List<string>();

        Crosshair ??= new CrosshairSettings();
        DarkBoost ??= new DarkBoostSettings();

        Crosshair.EnsureValid();
        DarkBoost.EnsureValid();

        if (LastRefreshRate is int hz)
            LastRefreshRate = hz <= 0 ? null : hz;

        foreach (var preset in Presets)
        {
            preset.Saturation = Math.Clamp(preset.Saturation, 100, 300);
            preset.Vibrance = Math.Clamp(preset.Vibrance, 0, 100);
            preset.Contrast = Math.Clamp(preset.Contrast, 50, 200);
            preset.Gamma = Math.Clamp(preset.Gamma, 0.5, 2.5);
            preset.Hue = Math.Clamp(preset.Hue, -180, 180);
            preset.Processes ??= new List<string>();
            preset.Tags ??= new List<string>();

            // Normalise process names once, at the boundary, so every lookup
            // downstream can assume a bare file name.
            for (int i = 0; i < preset.Processes.Count; i++)
                preset.Processes[i] = NormaliseProcessName(preset.Processes[i]);
            preset.Processes.RemoveAll(string.IsNullOrWhiteSpace);
        }
    }

    /// <summary>Runs after deserialisation: repairs nulls and seeds built-ins.</summary>
    public void AfterLoad()
    {
        Presets ??= new List<LookPreset>();
        HiddenSections ??= new List<string>();

        Crosshair ??= new CrosshairSettings();
        DarkBoost ??= new DarkBoostSettings();

        // Drop duplicates that a hand-edited file could introduce.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Presets.RemoveAll(p => p == null || !seen.Add(p.Id));

        foreach (var preset in Presets)
        {
            preset.Processes ??= new List<string>();
            preset.Tags ??= new List<string>();
        }

        BuiltInPresets.Seed(this);

        if (ActivePresetId != null && FindPreset(ActivePresetId) == null)
            ActivePresetId = null;

        EnsureValid();
    }

    /// <summary>
    /// "C:\Games\rust\RustClient.exe" and "\"RustClient.exe\"" both become
    /// "RustClient.exe" so a pasted path or a quoted name still binds.
    /// </summary>
    public static string NormaliseProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var value = raw.Trim().Trim('"');

        try
        {
            if (value.Contains('\\') || value.Contains('/'))
                value = System.IO.Path.GetFileName(value);
        }
        catch
        {
            // Malformed path: keep the raw text.
        }

        if (!value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
            value += ".exe";

        return value;
    }
}

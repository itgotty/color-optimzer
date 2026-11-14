using System;
using System.Collections.Generic;

namespace ColorOptimizer.Models;

/// <summary>
/// A named bundle of colour values. Presets are the unit the user creates,
/// shares and binds to games; the seven built-ins ship with the app and can be
/// duplicated but not deleted.
/// </summary>
public sealed class LookPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "New look";

    public int Saturation { get; set; } = 100;

    public int Vibrance { get; set; }

    public double Hue { get; set; }

    public double Contrast { get; set; } = 100;

    public double Gamma { get; set; } = 1.0;

    /// <summary>Process names (e.g. "RustClient.exe") that activate this look automatically.</summary>
    public List<string> Processes { get; set; } = new();

    /// <summary>Built-in presets are seeded on first run and cannot be deleted.</summary>
    public bool BuiltIn { get; set; }

    public string? Author { get; set; }

    public List<string> Tags { get; set; } = new();

    public LookPreset Clone() => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Name = Name,
        Saturation = Saturation,
        Vibrance = Vibrance,
        Hue = Hue,
        Contrast = Contrast,
        Gamma = Gamma,
        Processes = new List<string>(Processes),
        BuiltIn = false,
        Author = Author,
        Tags = new List<string>(Tags)
    };

    public override string ToString() => Name;
}

/// <summary>Crosshair overlay configuration (Feature 6).</summary>
public sealed class CrosshairSettings
{
    public bool Enabled { get; set; }

    /// <summary>Dot, Cross, Circle, T, Picture.</summary>
    public string Style { get; set; } = "Cross";

    public int Size { get; set; } = 12;

    /// <summary>#RRGGBB.</summary>
    public string Color { get; set; } = "#00FF66";

    public int Opacity { get; set; } = 100;

    public bool Outline { get; set; } = true;

    public int OffsetX { get; set; }

    public int OffsetY { get; set; }

    /// <summary>Absolute path to a user-supplied PNG for the Picture style.</summary>
    public string? PicturePath { get; set; }

    public string Hotkey { get; set; } = "F8";

    public void EnsureValid()
    {
        Size = Math.Clamp(Size, 1, 100);
        Opacity = Math.Clamp(Opacity, 0, 100);
        OffsetX = Math.Clamp(OffsetX, -100, 100);
        OffsetY = Math.Clamp(OffsetY, -100, 100);

        var allowed = new[] { "Dot", "Cross", "Circle", "T", "Picture" };
        if (Array.IndexOf(allowed, Style) < 0)
            Style = "Cross";
    }
}

/// <summary>Dark Boost configuration (Feature 10).</summary>
public sealed class DarkBoostSettings
{
    public bool Enabled { get; set; }

    /// <summary>Virtual-key name, e.g. "LMenu" for Left Alt.</summary>
    public string Hotkey { get; set; } = "LMenu";

    /// <summary>Boost gain 1..10 on the slider; multiplied into the ramp.</summary>
    public int Strength { get; set; } = 5;

    /// <summary>White, Green, Clean, Amber or Cyan. Tints the boost.</summary>
    public string Tint { get; set; } = "White";

    /// <summary>Set once the user has accepted the ban-risk warning.</summary>
    public bool WarningAccepted { get; set; }

    /// <summary>
    /// Keep the boost applied permanently instead of requiring the key to be
    /// held. Off by default; this is the setting with the highest ban risk.
    /// </summary>
    public bool AlwaysOn { get; set; }

    /// <summary>
    /// Black level in percent, -50..50. Positive lifts the shadows (more visible
    /// detail), negative crushes them.
    /// </summary>
    public double BlackLevel { get; set; }

    /// <summary>
    /// Applies the saturation matrix on top of the boost instead of under it, so
    /// colours stay saturated while the picture is brightened.
    /// </summary>
    public bool SaturationOnTop { get; set; }

    public void EnsureValid()
    {
        Strength = Math.Clamp(Strength, 1, 10);

        if (Tint != "White" && Tint != "Green" && Tint != "Clean" && Tint != "Amber" && Tint != "Cyan")
            Tint = "White";

        BlackLevel = Math.Clamp(BlackLevel, 0, 50);
    }

    /// <summary>
    /// Maps 1..10 to a gamma multiplier used while the key is held. This is the
    /// shadow lift: a gamma curve keeps the highlights intact (value 1 stays 1)
    /// while raising everything below it, which is what lets you see in a dark room
    /// without washing the picture out.
    /// </summary>
    public float GammaBoost() => 1.0f + Strength * 0.25f;

    /// <summary>
    /// Maps 1..10 to a small linear gain. Deliberately tiny: the visible lift comes
    /// from the gamma curve, a large gain would clip every highlight to white.
    /// </summary>
    public float GainBoost() => 1.0f + Strength * 0.02f;
}
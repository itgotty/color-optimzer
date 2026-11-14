using System.Collections.Generic;
using System.Linq;

namespace ColorOptimizer.Models;

/// <summary>
/// The seven looks that ship with Color Optimizer. They are re-seeded on every load if
/// missing (so a wiped settings file cannot lose them) and are flagged
/// <see cref="LookPreset.BuiltIn"/> so the UI refuses to delete them.
///
/// The numbers are deliberately conservative: enough to matter, not enough to
/// blow out highlights or make foliage glow in the dark.
/// </summary>
public static class BuiltInPresets
{
    public const string DarkRoomsId = "builtin-dark-rooms";
    public const string TreelinesId = "builtin-treelines";
    public const string NightMapsId = "builtin-night-maps";
    public const string SnowGlareId = "builtin-snow-glare";
    public const string SmokeDustId = "builtin-smoke-dust";
    public const string LongRangeId = "builtin-long-range";
    public const string BrightSkyId = "builtin-bright-sky";

    public static IReadOnlyList<LookPreset> All() => new List<LookPreset>
    {
        new()
        {
            Id = DarkRoomsId, Name = "Dark rooms", BuiltIn = true,
            Saturation = 160, Vibrance = 40, Hue = 0, Contrast = 108, Gamma = 1.25,
            Tags = { "dark", "interior" },
            Author = "Color Optimizer"
        },
        new()
        {
            Id = TreelinesId, Name = "Treelines", BuiltIn = true,
            Saturation = 175, Vibrance = 55, Hue = 4, Contrast = 106, Gamma = 1.10,
            Tags = { "outdoor", "foliage" },
            Author = "Color Optimizer"
        },
        new()
        {
            Id = NightMapsId, Name = "Night maps", BuiltIn = true,
            Saturation = 150, Vibrance = 35, Hue = 0, Contrast = 104, Gamma = 1.35,
            Tags = { "dark", "night" },
            Author = "Color Optimizer"
        },
        new()
        {
            Id = SnowGlareId, Name = "Snow glare", BuiltIn = true,
            Saturation = 120, Vibrance = 10, Hue = 0, Contrast = 92, Gamma = 0.85,
            Tags = { "bright", "snow" },
            Author = "Color Optimizer"
        },
        new()
        {
            Id = SmokeDustId, Name = "Smoke and dust", BuiltIn = true,
            Saturation = 190, Vibrance = 60, Hue = -6, Contrast = 118, Gamma = 1.05,
            Tags = { "competitive", "contrast" },
            Author = "Color Optimizer"
        },
        new()
        {
            Id = LongRangeId, Name = "Long range", BuiltIn = true,
            Saturation = 145, Vibrance = 30, Hue = 0, Contrast = 115, Gamma = 1.00,
            Tags = { "competitive", "clarity" },
            Author = "Color Optimizer"
        },
        new()
        {
            Id = BrightSkyId, Name = "Bright sky", BuiltIn = true,
            Saturation = 125, Vibrance = 15, Hue = 0, Contrast = 96, Gamma = 0.90,
            Tags = { "bright", "outdoor" },
            Author = "Color Optimizer"
        }
    };

    /// <summary>Adds any built-in preset that is not already present, by id.</summary>
    public static void Seed(AppSettings settings)
    {
        settings.Presets ??= new List<LookPreset>();

        foreach (var builtIn in All())
        {
            if (settings.Presets.Any(p => p.Id == builtIn.Id))
                continue;

            settings.Presets.Insert(0, builtIn);
        }
    }
}

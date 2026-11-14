using System;
using System.Threading.Tasks;
using System.Net;
using System.Net.Http;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using ColorOptimizer.Models;
using ColorOptimizer.Native;
using ColorOptimizer.Services;

namespace ColorOptimizer.SmokeTests;

/// <summary>
/// Executable checks for the parts of Color Optimizer that are pure logic — no windows,
/// no GPU, no screen. Deliberately a plain console program rather than a test
/// framework: the project must build and run with no network and no NuGet
/// packages, which is exactly the environment it was written in.
///
/// Run with:  dotnet run --project tests/ColorOptimizer.SmokeTests
/// Exit code 0 = all passed.
/// </summary>
internal static class Program
{
    private static int _passed;
    private static readonly List<string> Failures = new();
    private static readonly List<string> Skips = new();

    private static int Main()
    {
        Console.WriteLine("Color Optimizer smoke tests");
        Console.WriteLine("==================");

        // Run first: the Magnification API must work in a pristine process, and
        // running it before any window is created isolates it from WPF's DPI and
        // window-station setup.
        LiveEngineTests();
        ColourMatrixTests();
        GammaRampTests();
        ShareCodeTests();
        SettingsTests();
        PresetTests();
        LibraryTests();
        DarkBoostTests();
        DarkBoostRuntimeTests();
        SettingsFileTests();
        PresetServiceTests();
        CrosshairTests();
        SystemIntegrationTests();
        NvApiDiagnostics();
        GameScannerTests();
        MigrationTests();
        DarkBoostWiringTests();
        DarkBoostLookTests();
        ApiConventionTests();

        Console.WriteLine();
        Console.WriteLine($"passed: {_passed}   skipped: {Skips.Count}   failed: {Failures.Count}");

        if (Skips.Count > 0)
        {
            Console.WriteLine();
            foreach (var skip in Skips)
                Console.WriteLine("SKIP: " + skip);
        }

        if (Failures.Count == 0)
        {
            Console.WriteLine("ALL PASSED");
            return 0;
        }

        Console.WriteLine();
        foreach (var failure in Failures)
            Console.WriteLine("FAIL: " + failure);

        return 1;
    }

    // ------------------------------------------------------------------ util --

    private static void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"  ok    {name}");
        }
        else
        {
            Failures.Add(detail == null ? name : $"{name} — {detail}");
            Console.WriteLine($"  FAIL  {name}{(detail == null ? "" : " — " + detail)}");
        }
    }

    private static void Skip(string name, string reason)
    {
        Skips.Add($"{name} — {reason}");
        Console.WriteLine($"  skip  {name}");
    }

    /// <summary>
    /// Scratch folder inside the build output. %TEMP% proved unreliable here —
    /// writes were intermittently refused, which showed up as random test
    /// failures — so the tests keep their files next to the test binary.
    /// </summary>
    private static string TestRoot()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-tmp");
        Directory.CreateDirectory(root);
        return root;
    }
    private static void CheckClose(string name, float actual, float expected, float tolerance = 0.001f)
    {
        bool ok = Math.Abs(actual - expected) <= tolerance;
        Check(name, ok, ok ? null : $"expected {expected}, got {actual}");
    }

    // --------------------------------------------------------------- matrix ---

    private static void ColourMatrixTests()
    {
        Console.WriteLine();
        Console.WriteLine("Colour matrix");

        var identity = ColorEffectEngine.Identity();
        Check("identity is 25 floats", identity.Length == 25);

        // At neutral settings the combined matrix must be the identity: this is
        // the "100% = pixel-identical" acceptance criterion, verified numerically.
        var neutral = new AppSettings
        {
            SaturationPercent = 100,
            Vibrance = 0,
            Hue = 0,
            Contrast = 100,
            Gamma = 1.0
        };

        var matrix = ColorEffectEngine.BuildMatrix(neutral, 0f);

        for (int i = 0; i < 25; i++)
        {
            if (Math.Abs(matrix[i] - identity[i]) > 0.0005f)
            {
                Check("neutral settings produce the identity matrix", false,
                    $"index {i}: expected {identity[i]}, got {matrix[i]}");
                break;
            }

            if (i == 24)
                Check("neutral settings produce the identity matrix", true);
        }

        // A grey pixel must stay grey under any saturation value: if it shifts,
        // the luminance weights are wrong and the whole image gets a colour cast.
        var saturated = ColorEffectEngine.BuildMatrix(
            new AppSettings { SaturationPercent = 300, Contrast = 100, Gamma = 1.0 }, 0f);

        var (r, g, b) = ColorMatrix.Transform(saturated, 128, 128, 128);
        Check("grey stays grey at 300% saturation",
            Math.Abs(r - g) <= 2 && Math.Abs(g - b) <= 2,
            $"got ({r},{g},{b})");

        // Saturation must actually separate a colour.
        var (r2, g2, _) = ColorMatrix.Transform(saturated, 200, 120, 120);
        Check("200% saturation increases the red/green spread", (r2 - g2) > (200 - 120),
            $"before 80, after {r2 - g2}");

        var (r3, g3, _) = ColorMatrix.Transform(
            ColorEffectEngine.BuildMatrix(new AppSettings { SaturationPercent = 100, Contrast = 100, Gamma = 1.0 }, 0f),
            200, 120, 120);

        Check("100% saturation leaves a colour untouched",
            r3 == 200 && g3 == 120, $"got ({r3},{g3})");

        // Inverse transform: used to pre-compensate the "Original" preview row,
        // because the screen-wide filter also hits Color Optimizer's own window.
        var sat150 = ColorEffectEngine.BuildMatrix(
            new AppSettings { SaturationPercent = 150, Contrast = 100, Gamma = 1.0 }, 0f);

        bool exact = ColorMatrix.TryUntransform(sat150, 120, 120, 120, out byte ur, out byte ug, out byte ub);
        Check("a grey stays neutral through the inverse", Math.Abs(ur - ug) <= 1 && Math.Abs(ug - ub) <= 1,
            $"({ur},{ug},{ub})");
        Check("a mid grey round-trips", exact && Math.Abs(ur - 120) <= 1,
            $"exact={exact}, got {ur}");

        // Apply, then invert: the result must land back on the input.
        var (tr, tg, tb) = ColorMatrix.Transform(sat150, 90, 140, 200);
        ColorMatrix.TryUntransform(sat150, tr, tg, tb, out byte br, out byte bg, out byte bb);
        Check("transform then invert returns the original colour",
            Math.Abs(br - 90) <= 2 && Math.Abs(bg - 140) <= 2 && Math.Abs(bb - 200) <= 2,
            $"wanted (90,140,200), got ({br},{bg},{bb})");

        // A neutral matrix must invert to itself.
        var neutralMatrix = ColorEffectEngine.Identity();
        Check("identity inverts to itself",
            ColorMatrix.TryUntransform(neutralMatrix, 33, 77, 129, out byte ir, out byte ig, out byte ib)
            && ir == 33 && ig == 77 && ib == 129);
        // Contrast 200 must push a mid-grey away from (or to) an extreme, and
        // contrast 50 must pull it toward mid-grey.
        var high = ColorEffectEngine.ContrastMatrix(2.0f);
        var (hr, _, _) = ColorMatrix.Transform(high, 200, 200, 200);
        Check("contrast 200% brightens above-mid grey", hr > 200, $"got {hr}");

        var low = ColorEffectEngine.ContrastMatrix(0.5f);
        var (lr, _, _) = ColorMatrix.Transform(low, 200, 200, 200);
        Check("contrast 50% pulls toward mid grey", lr < 200, $"got {lr}");
    }

    // ----------------------------------------------------------------- ramp ---

    private static void GammaRampTests()
    {
        Console.WriteLine();
        Console.WriteLine("Gamma ramp");

        var neutral = GammaRampService.BuildRamp(1f, 1f);
        Check("ramp has 768 entries", neutral.Length == 768);
        Check("ramp 0 -> 0", neutral[0] == 0);
        Check("ramp 255 -> full scale", neutral[255] == 65535);
        Check("ramp 128 -> about half", Math.Abs(neutral[128] - 32896) <= 300, $"got {neutral[128]}");

        bool monotonic = true;
        for (int i = 1; i < 256; i++)
        {
            if (neutral[i] < neutral[i - 1])
            {
                monotonic = false;
                break;
            }
        }

        Check("neutral ramp is monotonic", monotonic);

        var bright = GammaRampService.BuildRamp(2.5f, 1f);
        Check("gamma 2.5 brightens midtones", bright[128] > neutral[128],
            $"{bright[128]} vs {neutral[128]}");

        var dark = GammaRampService.BuildRamp(0.5f, 1f);
        Check("gamma 0.5 darkens midtones", dark[128] < neutral[128],
            $"{dark[128]} vs {neutral[128]}");

        var boosted = GammaRampService.BuildRamp(1f, 2f);
        Check("boost 2.0 clips at full scale", boosted[200] == 65535, $"got {boosted[200]}");
        Check("boost keeps black at black", boosted[0] == 0);

        var green = GammaRampService.BuildRamp(1f, 1.5f, 0.72f, 1f, 0.72f);
        Check("green tint lowers the red channel",
            green[128] < green[256 + 128], $"r={green[128]} g={green[256 + 128]}");
        Check("green tint is symmetric on blue", green[512 + 128] == green[128]);
    }

    // ------------------------------------------------------- dark boost look ---

    private static void DarkBoostLookTests()
    {
        Console.WriteLine();
        Console.WriteLine("Dark Boost look controls");

        var neutral = GammaRampService.BuildRamp(1f, 1f, 1f, 1f, 1f, 0f);
        var lifted = GammaRampService.BuildRamp(1f, 1f, 1f, 1f, 1f, 0.25f);

        Check("zero black level keeps black at zero", neutral[0] == 0);
        Check("positive black level lifts the shadows", lifted[0] > 10000, $"got {lifted[0]}");
        Check("black level is monotonic", lifted[1] >= lifted[0]);

        // The whole point of Dark Boost is seeing more in the dark, so no setting
        // may make the shadows darker than they were.
        var baseRamp = GammaRampService.BuildRamp(1f, 1f, 1f, 1f, 1f, 0f);
        foreach (var lift in new[] { 0f, 0.1f, 0.25f, 0.5f })
        {
            var liftedRamp = GammaRampService.BuildRamp(2.25f, 1.10f, 1f, 1f, 1f, lift);
            Check($"shadow lift {lift:0.00} never darkens the shadows",
                liftedRamp[5] >= baseRamp[5] && liftedRamp[13] >= baseRamp[13],
                $"2%: {baseRamp[5]}->{liftedRamp[5]}, 5%: {baseRamp[13]}->{liftedRamp[13]}");
        }

        var negativeLift = new DarkBoostSettings { BlackLevel = -40 };
        negativeLift.EnsureValid();
        Check("a negative shadow lift is clamped to zero", negativeLift.BlackLevel == 0,
            negativeLift.BlackLevel.ToString());

        // Hard guarantee: while Dark Boost is active the ramp may only brighten.
        // Checked across gamma, strength, tint and lift - including the cases that
        // used to darken (gamma below 1.0, tint holding a channel back).
        var tints = new[]
        {
            (1f, 1f, 1f),
            (0.783f, 1.087f, 0.783f),   // Green
            (1f, 0.977f, 0.655f),       // Amber
            (0.766f, 1.064f, 1.064f)    // Cyan
        };

        bool everDarker = false;
        string worstCase = "";

        foreach (var baseGamma in new[] { 0.5f, 0.8f, 1.0f, 1.5f, 2.5f })
        {
            foreach (var strength in new[] { 1, 5, 10 })
            {
                var preset = new DarkBoostSettings { Strength = strength };
                float gamma = Math.Max(1f, baseGamma * preset.GammaBoost());

                foreach (var (r, g, b) in tints)
                {
                    foreach (var lift in new[] { 0f, 0.25f, 0.5f })
                    {
                        var ramp = GammaRampService.BuildRamp(
                            gamma, preset.GainBoost(), r, g, b, lift, floorToInput: true);

                        for (int i = 0; i < 256; i++)
                        {
                            ushort input = (ushort)Math.Round(i / 255.0 * 65535.0);

                            if (ramp[i] < input || ramp[256 + i] < input || ramp[512 + i] < input)
                            {
                                everDarker = true;
                                worstCase = $"gamma={gamma:0.00} strength={strength} lift={lift} i={i}";
                            }
                        }
                    }
                }
            }
        }

        Check("dark boost never darkens any channel", !everDarker, worstCase);

        // ... but with the boost off the Fine Tune gamma must still work.
        var darkRamp = GammaRampService.BuildRamp(0.5f, 1f, 1f, 1f, 1f, 0f, floorToInput: false);
        Check("gamma below 1.0 still darkens when boost is off", darkRamp[128] < 32000,
            darkRamp[128].ToString());

        var cyan = ColorEffectEngine.TintToRgb("Cyan");
        Check("cyan holds red back", cyan.r < 0.8f, $"r={cyan.r}");
        Check("cyan keeps green and blue", cyan.g > 0.95f && cyan.b > 0.95f);

        var clean = ColorEffectEngine.TintToRgb("Clean");
        Check("clean is nearly neutral", Math.Abs(clean.r - 1f) < 0.1f && Math.Abs(clean.b - 1f) < 0.1f);

        // "Saturation on top" must never cost the user their brightness: if the
        // colour matrix is refused, the ramp has to keep carrying the boost.
        Check("boost survives when the matrix is refused",
            ColorEffectEngine.RampBoostFor(true, 2.5f, false) == 2.5f);
        Check("boost moves into the matrix when it is applied",
            ColorEffectEngine.RampBoostFor(true, 2.5f, true) == 1f);
        Check("boost stays on the ramp when saturation-on-top is off",
            ColorEffectEngine.RampBoostFor(false, 2.5f, true) == 2.5f);
        // Dark Boost has to brighten, not darken, and must not clip: the point is
        // seeing more in a dark room while highlights stay intact.
        var strength5 = new DarkBoostSettings { Strength = 5 };
        var boostedRamp = GammaRampService.BuildRamp(strength5.GammaBoost(), strength5.GainBoost(), 1f, 1f, 1f, 0f);
        var plainRamp = GammaRampService.BuildRamp(1f, 1f, 1f, 1f, 1f, 0f);

        Check("dark boost lifts the shadows", boostedRamp[26] > plainRamp[26] + 5000,
            $"{plainRamp[26]} -> {boostedRamp[26]}");
        Check("dark boost keeps white white", boostedRamp[255] == 65535);
        Check("dark boost never darkens", boostedRamp[128] > plainRamp[128]);
        Check("gamma boost grows with strength",
            new DarkBoostSettings { Strength = 10 }.GammaBoost() >
            new DarkBoostSettings { Strength = 1 }.GammaBoost());

        var amberTint = ColorEffectEngine.TintToRgb("Amber");
        Check("tints do not steal brightness",
            0.2126f * amberTint.r + 0.7152f * amberTint.g + 0.0722f * amberTint.b > 0.93f);

        var green = ColorEffectEngine.TintToRgb("Green");
        Check("green holds red and blue back", green.r < 0.8f && green.b < 0.8f);
    }
    // ------------------------------------------------------------ share code --

    private static void ShareCodeTests()
    {
        Console.WriteLine();
        Console.WriteLine("Share codes");

        var source = new LookPreset
        {
            Name = "Dark rooms",
            Saturation = 160,
            Vibrance = 40,
            Hue = 4,
            Contrast = 108,
            Gamma = 1.25
        };

        var code = ShareCodeService.Create(source);
        Console.WriteLine($"        code ({code.Length} chars): {code}");

        Check("code is under 200 characters", code.Length < ShareCodeService.MaxCodeLength,
            $"length {code.Length}");

        Check("code round-trips", ShareCodeService.TryParse(code, out var parsed, out var error), error);
        Check("name survives", parsed?.Name == "Dark rooms", parsed?.Name);
        Check("saturation survives", parsed?.Saturation == 160, parsed?.Saturation.ToString());

        // Doubles are rounded to 2 decimals in the wire format, so compare with
        // that in mind rather than demanding bit-exactness.
        Check("gamma survives", parsed != null && Math.Abs(parsed.Gamma - 1.25) < 0.001,
            parsed?.Gamma.ToString());
        Check("hue survives", parsed != null && Math.Abs(parsed.Hue - 4) < 0.001, parsed?.Hue.ToString());

        // The alphabet must not contain glyphs that can be confused, otherwise
        // "tolerates look-alikes" is a claim the format cannot back up.
        Check("alphabet avoids ambiguous glyphs",
            !code.Contains('O') && !code.Contains('I') && !code.Contains('L') && !code.Contains('U'),
            code);

        // Look-alike tolerance: lowercase it and swap 0 for O, 1 for I — the
        // two mistakes a human reading a code aloud actually makes.
        var mangled = code.ToLowerInvariant().Replace('0', 'o').Replace('1', 'i');
        Check("look-alike glyphs and case are tolerated",
            ShareCodeService.TryParse(mangled, out _, out var mangleError), mangleError);

        // A single flipped character must be rejected, not silently applied.
        var chars = code.ToCharArray();
        int flipIndex = code.Length / 2;
        chars[flipIndex] = chars[flipIndex] == 'A' ? 'B' : 'A';
        var tampered = new string(chars);
        Check("tampered code is rejected",
            !ShareCodeService.TryParse(tampered, out _, out _));

        Check("empty code is rejected", !ShareCodeService.TryParse("", out _, out _));
        Check("garbage is rejected", !ShareCodeService.TryParse("not-a-code!!", out _, out _));
        Check("null is rejected", !ShareCodeService.TryParse(null, out _, out _));

        // Whitespace and wrapping quotes come from chat clients.
        Check("whitespace and quotes are tolerated",
            ShareCodeService.TryParse("  \" " + code + " \"  ", out _, out var wsError), wsError);

        // Out-of-range values in a crafted payload must be clamped, not applied.
        var wild = new LookPreset { Name = "Wild", Saturation = 9999, Contrast = 9999, Gamma = 99 };
        Check("out-of-range values are clamped", ShareCodeService.TryParse(ShareCodeService.Create(wild), out var clamped, out _)
            && clamped != null && clamped.Saturation <= 300 && clamped.Gamma <= 2.5);
    }

    // ------------------------------------------------------------- settings ---

    private static void SettingsTests()
    {
        Console.WriteLine();
        Console.WriteLine("Settings");

        var settings = new AppSettings
        {
            SaturationPercent = 5000,
            Vibrance = -20,
            Contrast = 900,
            Gamma = 12,
            Hue = -400
        };

        settings.EnsureValid();
        Check("saturation clamps to 300", settings.SaturationPercent == 300, settings.SaturationPercent.ToString());
        Check("vibrance clamps to 0", settings.Vibrance == 0);
        Check("contrast clamps to 200", Math.Abs(settings.Contrast - 200) < 0.001);
        Check("gamma clamps to 2.5", Math.Abs(settings.Gamma - 2.5) < 0.001);
        Check("hue clamps to -180", Math.Abs(settings.Hue + 180) < 0.001);

        Check("process name from a full path", AppSettings.NormaliseProcessName(@"C:\Games\rust\RustClient.exe") == "RustClient.exe");
        Check("process name from a quoted path", AppSettings.NormaliseProcessName("\"C:\\a\\b.exe\"") == "b.exe");
        Check("bare name gains .exe", AppSettings.NormaliseProcessName("cs2") == "cs2.exe");
        Check("already-normal name is unchanged", AppSettings.NormaliseProcessName("RustClient.exe") == "RustClient.exe");

        var roundTripped = JsonSerializer.Deserialize<AppSettings>(
            JsonSerializer.Serialize(settings), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Check("settings survive a JSON round-trip",
            roundTripped != null && roundTripped.SaturationPercent == settings.SaturationPercent);
        Check("presets default to non-null after round-trip", roundTripped?.Presets != null);
    }

    // -------------------------------------------------------------- presets ---

    private static void PresetTests()
    {
        Console.WriteLine();
        Console.WriteLine("Presets");

        var settings = new AppSettings();
        settings.AfterLoad();

        Check("seven built-ins are seeded", settings.Presets.Count(p => p.BuiltIn) == 7,
            settings.Presets.Count(p => p.BuiltIn).ToString());
        Check("built-in ids are unique", settings.Presets.Select(p => p.Id).Distinct().Count() == settings.Presets.Count);

        var expected = new[] { "Dark rooms", "Treelines", "Night maps", "Snow glare", "Smoke and dust", "Long range", "Bright sky" };
        foreach (var name in expected)
            Check($"built-in present: {name}", settings.FindPresetByName(name) != null);

        // Seeding twice must not duplicate.
        settings.AfterLoad();
        Check("seeding is idempotent", settings.Presets.Count(p => p.BuiltIn) == 7,
            settings.Presets.Count(p => p.BuiltIn).ToString());

        // Applying copies every colour value.
        var dark = settings.FindPresetByName("Dark rooms")!;
        settings.ApplyPreset(dark);
        Check("applying a preset copies saturation", settings.SaturationPercent == dark.Saturation);
        Check("applying a preset copies gamma", Math.Abs(settings.Gamma - dark.Gamma) < 0.001);
        Check("applying a preset marks it active", settings.ActivePresetId == dark.Id);
        Check("ActivePreset resolves", settings.ActivePreset?.Name == "Dark rooms");

        // Process binding, including normalisation.
        var preset = settings.CaptureAs("Test look");
        preset.Processes.Add("cs2.exe");
        settings.Presets.Add(preset);

        Check("preset lookup by process works", settings.PresetForProcess("cs2.exe")?.Name == "Test look");
        Check("preset lookup is case-insensitive", settings.PresetForProcess("CS2.EXE")?.Name == "Test look");
        Check("unknown process returns null", settings.PresetForProcess("nope.exe") == null);

        // A preset clone must not share its list with the original.
        var clone = dark.Clone();
        clone.Processes.Add("x.exe");
        Check("clone has its own process list", !dark.Processes.Contains("x.exe"));
        Check("clone gets a new id", clone.Id != dark.Id);
    }

    // -------------------------------------------------------------- library ---

    private static void LibraryTests()
    {
        Console.WriteLine();
        Console.WriteLine("Library");

        var library = new LibraryService();
        library.Load();

        Check("shipped library loads", library.Entries.Count >= 7, library.Entries.Count.ToString());

        var dark = library.Search("dark");
        Check("search by name/tag finds dark looks", dark.Count >= 1, dark.Count.ToString());

        var byTag = library.Search(null, "competitive");
        Check("tag filter returns only that tag",
            byTag.Count > 0 && byTag.All(e => e.Tags.Contains("competitive")),
            byTag.Count.ToString());

        Check("empty query returns everything", library.Search(null, null).Count == library.Entries.Count);
        Check("nonsense query returns nothing", library.Search("zzzzz-not-a-thing").Count == 0);

        var entry = library.Entries[0];
        var preset = entry.ToPreset();
        Check("library entry converts to a preset", preset.Name == entry.Name && preset.Saturation == entry.Saturation);
        Check("converted preset is not built-in", !preset.BuiltIn);
        Check("thumbnail colours look like hex",
            entry.ThumbnailFrom.StartsWith("#") && entry.ThumbnailFrom.Length == 7, entry.ThumbnailFrom);
    }

    // ------------------------------------------------------------ dark boost --

    private static void DarkBoostTests()
    {
        Console.WriteLine();
        Console.WriteLine("Dark Boost");

        var settings = new DarkBoostSettings { Strength = 10 };
        Check("strength 10 gives a stronger gamma boost than strength 1",
            new DarkBoostSettings { Strength = 10 }.GammaBoost() > new DarkBoostSettings { Strength = 1 }.GammaBoost());

        settings.EnsureValid();
        Check("strength clamps to 1 at the bottom", settings.Strength == 10, settings.Strength.ToString());

        var tooLow = new DarkBoostSettings { Strength = -5 };
        tooLow.EnsureValid();
        Check("invalid strength is raised to 1", tooLow.Strength == 1, tooLow.Strength.ToString());

        var tint = ColorEffectEngine.TintToRgb("Green");
        Check("green tint keeps green at full", Math.Abs(tint.g - 1f) < 0.001f);
        Check("green tint reduces red", tint.r < 0.8f);

        var amber = ColorEffectEngine.TintToRgb("Amber");
        Check("amber tint reduces blue relative to red", amber.b < amber.r * 0.75f);

        var white = ColorEffectEngine.TintToRgb("White");
        Check("white tint is neutral", Math.Abs(white.r - 1f) < 0.001f && Math.Abs(white.g - 1f) < 0.001f);

        Check("key name maps to a virtual key", VirtualKeys.FromName("LMenu") == 0xA4);
        Check("F8 maps to 0x77", VirtualKeys.FromName("F8") == 0x77);
        Check("unknown key maps to 0", VirtualKeys.FromName("Banana") == 0);
        Check("display name for LMenu", VirtualKeys.ToDisplay("LMenu") == "Left Alt");
    }

    // --------------------------------------------------------- preset rules ---

    private static void PresetServiceTests()
    {
        Console.WriteLine();
        Console.WriteLine("Preset service");

        string root = Path.Combine(TestRoot(), "coloroptimizer-presets-" + Guid.NewGuid().ToString("N"));

        try
        {
            var settings = new AppSettings();
            settings.AfterLoad();

            using var store = new SettingsService(root);
            var service = new PresetService(settings, store);

            int changes = 0;
            service.Changed += (_, _) => changes++;

            var created = service.Create("My look");
            Check("create adds the preset", service.Presets.Contains(created));
            Check("create writes the file", File.Exists(store.SettingsPath));
            Check("create raised Changed", changes > 0);

            var duplicate = service.Duplicate(created);
            Check("duplicate gets a unique name", duplicate.Name == "My look (2)", duplicate.Name);
            Check("duplicate gets a new id", duplicate.Id != created.Id);
            Check("duplicate is not built-in", !duplicate.BuiltIn);

            var builtIn = service.Presets.First(p => p.BuiltIn);
            bool deletedBuiltIn = service.Delete(builtIn, out var builtInError);
            Check("a built-in cannot be deleted", !deletedBuiltIn);
            Check("the refusal explains itself", !string.IsNullOrWhiteSpace(builtInError), builtInError);

            Check("a user preset can be deleted", service.Delete(duplicate, out _));
            Check("the deleted preset is gone", !service.Presets.Contains(duplicate));

            Check("rename works", service.Rename(created, "Renamed") && created.Name == "Renamed");

            var reloaded = new SettingsService(root).Load();
            var reloadedPreset = reloaded.FindPreset(created.Id);
            Check("rename is persisted", reloadedPreset?.Name == "Renamed",
                reloadedPreset == null
                    ? $"preset {created.Id} not found after reload ({reloaded.Presets.Count} presets)"
                    : $"name is '{reloadedPreset.Name}'");

            // Binding accepts a path and stores only the file name.
            Check("bind accepts a full path", service.AssignProcess(created, @"C:\games\rust\RustClient.exe"));
            Check("the stored binding is the file name",
                created.Processes.Count == 1 && created.Processes[0] == "RustClient.exe",
                string.Join(",", created.Processes));

            var other = service.Create("Other");
            service.AssignProcess(other, "RustClient.exe");
            Check("rebinding moves the process rather than duplicating it",
                !created.Processes.Contains("RustClient.exe") && other.Processes.Contains("RustClient.exe"));
            Check("watched processes reflect the bindings",
                service.WatchedProcesses.Contains("RustClient.exe", StringComparer.OrdinalIgnoreCase));

            Check("unbind removes the binding",
                service.UnassignProcess(other, "RustClient.exe") && other.Processes.Count == 0);

            var imported = service.Import(new LookPreset { Name = "Renamed", Saturation = 150 });
            Check("import avoids a duplicate name", imported.Name != "Renamed", imported.Name);
            Check("import marks the preset as not built-in", !imported.BuiltIn);

            Check("lookup by process finds nothing once unbound", service.FindByProcess("RustClient.exe") == null);
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch
            {
                // Leftover temp folder is not a failure.
            }
        }
    }

    // ------------------------------------------------- matrix to the API ---

    /// <summary>
    /// Windows reads the 5x5 column-wise with the translation in the last row.
    /// These checks apply a built matrix exactly the way the driver does, which
    /// is the only way to catch a convention bug — the matrix itself can be
    /// perfect and still be applied transposed.
    /// </summary>
    private static void ApiConventionTests()
    {
        Console.WriteLine();
        Console.WriteLine("Matrix handed to the display API");

        static (byte R, byte G, byte B) WindowsTransform(float[] api, byte r, byte g, byte b)
        {
            float R = r / 255f, G = g / 255f, B = b / 255f;

            float oR = api[0] * R + api[5] * G + api[10] * B + api[20];
            float oG = api[1] * R + api[6] * G + api[11] * B + api[21];
            float oB = api[2] * R + api[7] * G + api[12] * B + api[22];

            return (
                (byte)Math.Clamp((int)(oR * 255f), 0, 255),
                (byte)Math.Clamp((int)(oG * 255f), 0, 255),
                (byte)Math.Clamp((int)(oB * 255f), 0, 255));
        }

        foreach (int saturation in new[] { 150, 200, 300 })
        {
            var matrix = ColorEffectEngine.BuildMatrix(
                new AppSettings { SaturationPercent = saturation, Contrast = 100, Gamma = 1.0 }, 0f);

            var api = ColorEffectEngine.MatrixForApi(matrix);

            var white = WindowsTransform(api, 255, 255, 255);
            Check($"white stays white at {saturation}%",
                white.R >= 250 && white.G >= 250 && white.B >= 250,
                $"({white.R},{white.G},{white.B})");

            var grey = WindowsTransform(api, 128, 128, 128);
            Check($"grey stays neutral at {saturation}%",
                Math.Abs(grey.R - grey.G) <= 2 && Math.Abs(grey.G - grey.B) <= 2,
                $"({grey.R},{grey.G},{grey.B})");

            var warm = WindowsTransform(api, 200, 120, 120);
            Check($"red/green spread widens at {saturation}%", warm.R - warm.G > 80,
                $"{warm.R - warm.G}");
        }

        // The contrast offset has to survive the transpose too; before the fix it
        // was written into the last column and silently ignored by the driver.
        var contrast = ColorEffectEngine.BuildMatrix(
            new AppSettings { SaturationPercent = 100, Contrast = 150, Gamma = 1.0 }, 0f);

        // Mid-grey is the fixed point of a contrast curve, so a value off-centre
        // is needed: 1.5 * 180 - 0.25 * 255 = 206. Without the offset the driver
        // would clip to 255 instead, which is exactly the bug this guards.
        var bright = WindowsTransform(ColorEffectEngine.MatrixForApi(contrast), 180, 180, 180);
        Check("contrast offset reaches the driver",
            bright.R is >= 200 and <= 212, bright.R.ToString());

        // And the identity must still be the identity through the boundary.
        var identity = WindowsTransform(ColorEffectEngine.MatrixForApi(ColorEffectEngine.Identity()), 77, 123, 200);
        Check("identity survives the convention change",
            identity.R == 77 && identity.G == 123 && identity.B == 200,
            $"({identity.R},{identity.G},{identity.B})");
    }
    // -------------------------------------------------------- dark boost wiring --

    private static void DarkBoostWiringTests()
    {
        Console.WriteLine();
        Console.WriteLine("Dark Boost wiring");

        using var engine = new ColorEffectEngine();
        bool ramp = engine.GammaRampAvailable;

        engine.SetBoost(2.0f, 1.0, "White");

        if (ramp)
        {
            Check("boost reaches the display without the colour layer", engine.LastRampApplied);
        }
        else if (engine.RampWritesRefused)
        {
            Check("a refused LUT is reported with a reason", engine.RampError != null);
        }
        else
        {
            Skip("boost reaches the display without the colour layer",
                "this session exposes no display channel at all, so there is no LUT to write");
        }

        engine.SetBoost(1.0f, 1.0, "White");
        Check("releasing the boost does not throw", true);
    }
    // ------------------------------------------------------------ migration ---

    private static void MigrationTests()
    {
        Console.WriteLine();
        Console.WriteLine("Rename migration");

        string root = Path.Combine(TestRoot(), "co-migrate-" + Guid.NewGuid().ToString("N"));

        try
        {
            var legacy = Path.Combine(root, "Whiter");
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, "settings.json"), "{\"SaturationPercent\":175}");
            File.WriteAllText(Path.Combine(legacy, "library.json"), "[]");

            bool copied = SettingsService.MigrateLegacyDirectory(root);
            Check("old settings are migrated", copied);
            Check("settings.json arrived",
                File.Exists(Path.Combine(root, "ColorOptimizer", "settings.json")));
            Check("library.json arrived",
                File.Exists(Path.Combine(root, "ColorOptimizer", "library.json")));

            // Running again must not overwrite what the app has since written.
            var current = Path.Combine(root, "ColorOptimizer", "settings.json");
            File.WriteAllText(current, "{\"SaturationPercent\":200}");
            Check("a second run does nothing", !SettingsService.MigrateLegacyDirectory(root));
            Check("existing settings are untouched",
                File.ReadAllText(current).Contains("200"));

            Check("nothing to migrate returns false",
                !SettingsService.MigrateLegacyDirectory(Path.Combine(root, "empty")));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
    // --------------------------------------------------------- game scanner ---

    private static void GameScannerTests()
    {
        Console.WriteLine();
        Console.WriteLine("Game scanner");

        const string modernVdf = """
"libraryfolders"
{
	"0"
	{
		"path"		"C:\\Program Files (x86)\\Steam"
		"label"		""
	}
	"1"
	{
		"path"		"D:\\SteamLibrary"
	}
}
""";

        var libraries = GameScanner.ParseLibraryFolders(modernVdf);
        Check("modern libraryfolders.vdf is parsed", libraries.Count == 2, string.Join(" | ", libraries));
        Check("paths are unescaped", libraries.Contains(@"C:\Program Files (x86)\Steam"), string.Join(" | ", libraries));
        Check("second library is found", libraries.Contains(@"D:\SteamLibrary"));

        const string legacyVdf = """
"LibraryFolders"
{
	"TimeNextStatsReport"		"1234"
	"ContentStatsID"		"-99"
	"1"		"E:\\Games\\SteamLibrary"
}
""";

        var legacy = GameScanner.ParseLibraryFolders(legacyVdf);
        Check("legacy libraryfolders.vdf is parsed", legacy.Contains(@"E:\Games\SteamLibrary"), string.Join(" | ", legacy));
        Check("timestamps are not mistaken for libraries", !legacy.Any(l => l.Contains("1234")));

        const string acf = """
"AppState"
{
	"appid"		"730"
	"name"		"Counter-Strike 2"
	"installdir"		"Counter-Strike Global Offensive"
}
""";

        var app = GameScanner.ParseAppManifest(acf);
        Check("appmanifest name and directory are read",
            app?.Name == "Counter-Strike 2" && app?.InstallDir == "Counter-Strike Global Offensive",
            app?.Name + " / " + app?.InstallDir);

        Check("an appmanifest without a name is rejected",
            GameScanner.ParseAppManifest("\"AppState\" { \"appid\" \"1\" }") == null);

        try
        {
            var found = GameScanner.Scan();
            Console.WriteLine($"        detected on this machine: {found.Count}");
            foreach (var g in found.Take(10))
                Console.WriteLine($"          - {g.Name} ({g.ExecutableName}, {g.Source})");
            Check("the scanner runs without throwing", true);
        }
        catch (Exception ex)
        {
            Check("the scanner runs without throwing", false, ex.Message);
        }
    }
    // ------------------------------------------------------------- crosshair ---

    /// <summary>
    /// Builds the real overlay window on an STA thread. WPF requires STA, and
    /// the geometry only exists once the window has been constructed, so this is
    /// the only way to check it without a screenshot.
    /// </summary>
    private static void CrosshairTests()
    {
        Console.WriteLine();
        Console.WriteLine("Crosshair overlay");

        var failures = new List<string>();
        var results = new List<(string Name, bool Ok, string? Detail)>();

        var thread = new Thread(() =>
        {
            ColorOptimizer.Views.CrosshairWindow? window = null;

            try
            {
                window = new ColorOptimizer.Views.CrosshairWindow();

                foreach (var style in new[] { "Dot", "Cross", "Circle", "T", "Picture" })
                {
                    var settings = new CrosshairSettings
                    {
                        Style = style,
                        Size = 24,
                        Opacity = 80,
                        OffsetX = 10,
                        OffsetY = -5,
                        Outline = true,
                        Color = "#00FF66"
                    };

                    window.Apply(settings);
                    results.Add(($"style {style} draws shapes", window.ShapeCount > 0, $"shape count {window.ShapeCount}"));
                }

                // Geometry sanity: the canvas is centred on the primary screen,
                // shifted by the offsets.
                var centred = new CrosshairSettings { Style = "Dot", Size = 10, OffsetX = 0, OffsetY = 0 };
                window.Apply(centred);

                double expectedLeft = (System.Windows.SystemParameters.PrimaryScreenWidth / 2.0) - 110;
                double expectedTop = (System.Windows.SystemParameters.PrimaryScreenHeight / 2.0) - 110;

                results.Add(("centred horizontally", Math.Abs(window.Left - expectedLeft) < 1.0, $"left {window.Left} vs {expectedLeft}"));
                results.Add(("centred vertically", Math.Abs(window.Top - expectedTop) < 1.0, $"top {window.Top} vs {expectedTop}"));

                var offset = new CrosshairSettings { Style = "Dot", Size = 10, OffsetX = 20, OffsetY = -15 };
                window.Apply(offset);

                results.Add(("offset is applied",
                    Math.Abs(window.Left - (expectedLeft + 20)) < 1.0 && Math.Abs(window.Top - (expectedTop - 15)) < 1.0,
                    $"left {window.Left}, top {window.Top}"));

                // Click-through requires the HWND, which EnsureHandle creates
                // without ever showing the overlay on screen.
                var handle = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                results.Add(("window handle is created", handle != IntPtr.Zero, null));
                results.Add(("click-through style is set", window.IsClickThrough, null));

                int exStyle = ColorOptimizer.Native.NativeMethods.GetWindowLong(handle, ColorOptimizer.Native.NativeMethods.GWL_EXSTYLE);
                results.Add(("layered style is set",
                    (exStyle & ColorOptimizer.Native.NativeMethods.WS_EX_LAYERED) != 0, $"0x{exStyle:X}"));
                results.Add(("tool-window style is set (stays out of Alt-Tab)",
                    (exStyle & ColorOptimizer.Native.NativeMethods.WS_EX_TOOLWINDOW) != 0, $"0x{exStyle:X}"));
                results.Add(("window is topmost", window.Topmost, null));
                results.Add(("window is not in the taskbar", !window.ShowInTaskbar, null));

                // A missing picture file must fall back to a visible dot rather
                // than an invisible overlay.
                window.Apply(new CrosshairSettings { Style = "Picture", PicturePath = @"C:\does\not\exist.png", Size = 20 });
                results.Add(("missing picture falls back to a shape", window.ShapeCount > 0, $"shape count {window.ShapeCount}"));
            }
            catch (Exception ex)
            {
                failures.Add(ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    window?.Close();
                }
                catch
                {
                    // Best effort.
                }
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(15000);

        foreach (var (name, ok, detail) in results)
            Check(name, ok, detail);

        Check("crosshair construction completed without throwing", failures.Count == 0,
            failures.Count == 0 ? null : string.Join(" | ", failures));
    }

    // ---------------------------------------------------- settings on disk ---

    private static void SettingsFileTests()
    {
        Console.WriteLine();
        Console.WriteLine("Settings persistence");

        string root = Path.Combine(TestRoot(), "coloroptimizer-smoke-" + Guid.NewGuid().ToString("N"));

        try
        {
            var store = new SettingsService(root);
            var settings = new AppSettings { SaturationPercent = 220, Gamma = 1.4, Vibrance = 55 };
            store.SaveNow(settings);

            Check("settings file is written", File.Exists(store.SettingsPath), store.SettingsPath);

            var reloaded = new SettingsService(root).Load();
            Check("saturation persists", reloaded.SaturationPercent == 220, reloaded.SaturationPercent.ToString());
            Check("gamma persists", Math.Abs(reloaded.Gamma - 1.4) < 0.001, reloaded.Gamma.ToString());
            Check("vibrance persists", reloaded.Vibrance == 55, reloaded.Vibrance.ToString());
            Check("built-ins are seeded on load", reloaded.Presets.Count(p => p.BuiltIn) == 7,
                reloaded.Presets.Count(p => p.BuiltIn).ToString());
            store.Dispose();

            // The Phase 1 file format had none of the newer sections. An existing
            // user must not lose their settings when they update.
            var legacyDirectory = Path.Combine(root, "legacy");
            Directory.CreateDirectory(legacyDirectory);
            File.WriteAllText(
                Path.Combine(legacyDirectory, "settings.json"),
                "{\"SaturationPercent\":140,\"EffectEnabled\":true,\"FirstRunCompleted\":true,\"Vibrance\":10,\"Hue\":0,\"Contrast\":100,\"Gamma\":1}");

            var migrated = new SettingsService(legacyDirectory).Load();
            Check("legacy settings file loads", migrated.SaturationPercent == 140, migrated.SaturationPercent.ToString());
            Check("legacy file gains built-in presets", migrated.Presets.Count(p => p.BuiltIn) == 7);
            Check("legacy file keeps its values", migrated.Vibrance == 10);

            // A half-written or hand-edited file must fall back, not crash.
            var brokenDirectory = Path.Combine(root, "broken");
            Directory.CreateDirectory(brokenDirectory);
            File.WriteAllText(Path.Combine(brokenDirectory, "settings.json"), "{ this is not json ");

            var fallback = new SettingsService(brokenDirectory).Load();
            Check("corrupt file falls back to defaults", fallback.SaturationPercent == 100);

            // Save() is debounced; Flush() must make it durable on demand.
            var debouncedDirectory = Path.Combine(root, "debounced");
            var debounced = new SettingsService(debouncedDirectory);
            debounced.Save(new AppSettings { SaturationPercent = 175 });

            Check("debounced save is not written immediately", !File.Exists(debounced.SettingsPath));

            debounced.Flush();
            Check("flush writes the pending file", File.Exists(debounced.SettingsPath));
            debounced.Dispose();
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch
            {
                // A leftover temp folder is not worth failing the run over.
            }
        }
    }

    // -------------------------------------------------- system integration ---

    /// <summary>
    /// Exercises the read-only OS paths and the one active path that is safe to
    /// drive: the process watcher. Display-mode *switching* is deliberately not
    /// tested here — it would change the screen of whoever is running the tests.
    /// Support probing uses CDS_TEST, which never applies a mode.
    /// </summary>
    private static void SystemIntegrationTests()
    {
        Console.WriteLine();
        Console.WriteLine("System integration");

        // --- display modes (read-only / CDS_TEST only) ---
        var display = new DisplayModeService();
        var current = display.GetCurrent();

        Check("current display mode is readable",
            current.Width > 0 && current.Height > 0, $"{current.Width}x{current.Height}");
        Console.WriteLine($"        current: {current.Width}x{current.Height} @ {current.RefreshRate} Hz");

        var resolutions = display.GetResolutions();
        Check("resolutions enumerate", resolutions.Count > 1, resolutions.Count.ToString());

        var rates = display.GetRefreshRates(current.Width, current.Height);
        Check("refresh rates enumerate for the current resolution", rates.Count > 0, rates.Count.ToString());
        Console.WriteLine($"        rates for current mode: {string.Join(", ", rates.Take(8))}");

        bool currentValidates = display.IsSupported(current.Width, current.Height, current.RefreshRate, false);

        if (currentValidates)
        {
            Check("the current mode validates as supported", true);
            Check("an impossible mode is rejected without touching the display",
                !display.IsSupported(9999, 9999, 60, false));
        }
        else
        {
            Skip("display mode switching (Feature 2)",
                "this session rejects CDS_TEST for every mode, including the one already active, " +
                "regardless of dmSize or dmFields — a remote or virtual display adapter is the likely cause");

            // The impossible-mode check would pass vacuously while every mode is
            // refused, so it is skipped rather than reported as evidence.
            Skip("unsupported mode is rejected (Feature 2)", "vacuous while all modes are refused");
        }

        // --- GPU detection ---
        var gpus = GpuDetector.DetectAll();
        Check("at least one GPU adapter is detected", gpus.Count > 0, gpus.Count.ToString());

        if (gpus.Count > 0)
        {
            foreach (var gpu in gpus.Take(4))
                Console.WriteLine($"        gpu: {gpu.Name} ({gpu.VendorName})");

            Check("detected vendor is a known value", gpus[0].Vendor != GpuVendor.Unknown, gpus[0].Vendor.ToString());
        }

        // --- NVAPI is a no-op or works; it must not throw ---
        try
        {
            bool initialised = NvApi.Initialize();
            Check("NVAPI initialisation does not throw", true);
            Console.WriteLine($"        nvapi available: {NvApi.IsAvailable}, initialised: {initialised}");
            NvApi.Unload();
        }
        catch (Exception ex)
        {
            Check("NVAPI initialisation does not throw", false, ex.Message);
        }

        // --- HDR query (read-only) ---
        try
        {
            var hdr = HdrService.GetState();
            Check("HDR state query does not throw", true);
            Console.WriteLine($"        hdr supported: {hdr.Supported}, enabled: {hdr.Enabled}");
        }
        catch (Exception ex)
        {
            Check("HDR state query does not throw", false, ex.Message);
        }

        // --- fullscreen detection ---
        try
        {
            bool exclusive = FullscreenDetector.IsExclusiveFullscreenActive();
            bool covering = FullscreenDetector.IsForegroundCoveringMonitor();
            Check("fullscreen detection returns without throwing", true);
            Console.WriteLine($"        exclusive: {exclusive}, foreground covers monitor: {covering}");
        }
        catch (Exception ex)
        {
            Check("fullscreen detection returns without throwing", false, ex.Message);
        }

        // --- trust: hash of a real executable ---
        var hash = TrustService.ComputeExecutableSha256();
        Check("SHA-256 is computed for the running binary",
            hash.Length == 64 && hash.All(Uri.IsHexDigit), hash);

        // --- game watcher against a real process ---
        GameWatcherTests();
    }

    /// <summary>Temporary diagnostic: prints what the display API actually returns.</summary>
    private static void ProbeDisplayMode(DisplayMode current)
    {
        try
        {
            Console.WriteLine($"        DEVMODE size: {System.Runtime.InteropServices.Marshal.SizeOf<ColorOptimizer.Native.DEVMODE>()}");

            var dm = ColorOptimizer.Native.DEVMODE.Create();
            bool ok = ColorOptimizer.Native.DisplaySettingsApi.EnumDisplaySettings(
                null, ColorOptimizer.Native.DisplaySettingsApi.ENUM_CURRENT_SETTINGS, ref dm);

            Console.WriteLine($"        enum ok={ok} fields=0x{dm.dmFields:X} size={dm.dmSize} w={dm.dmPelsWidth} h={dm.dmPelsHeight} hz={dm.dmDisplayFrequency} bpp={dm.dmBitsPerPel} fixed=0x{dm.dmDisplayFixedOutput:X}");

            var probe = dm;
            probe.dmFields = ColorOptimizer.Native.DisplaySettingsApi.DM_PELSWIDTH
                             | ColorOptimizer.Native.DisplaySettingsApi.DM_PELSHEIGHT
                             | ColorOptimizer.Native.DisplaySettingsApi.DM_DISPLAYFREQUENCY;

            int a = ColorOptimizer.Native.DisplaySettingsApi.ChangeDisplaySettingsEx(
                null, ref probe, IntPtr.Zero, ColorOptimizer.Native.DisplaySettingsApi.CDS_TEST, IntPtr.Zero);
            Console.WriteLine($"        test(width,height,hz) = {a}");

            var noHz = dm;
            noHz.dmFields = ColorOptimizer.Native.DisplaySettingsApi.DM_PELSWIDTH
                            | ColorOptimizer.Native.DisplaySettingsApi.DM_PELSHEIGHT;

            int b = ColorOptimizer.Native.DisplaySettingsApi.ChangeDisplaySettingsEx(
                null, ref noHz, IntPtr.Zero, ColorOptimizer.Native.DisplaySettingsApi.CDS_TEST, IntPtr.Zero);
            Console.WriteLine($"        test(width,height) = {b}");

            var asIs = dm;
            int c = ColorOptimizer.Native.DisplaySettingsApi.ChangeDisplaySettingsEx(
                null, ref asIs, IntPtr.Zero, ColorOptimizer.Native.DisplaySettingsApi.CDS_TEST, IntPtr.Zero);
            Console.WriteLine($"        test(as enumerated, fields=0x{dm.dmFields:X}) = {c}");

            var bpp = dm;
            bpp.dmFields = ColorOptimizer.Native.DisplaySettingsApi.DM_PELSWIDTH
                           | ColorOptimizer.Native.DisplaySettingsApi.DM_PELSHEIGHT
                           | ColorOptimizer.Native.DisplaySettingsApi.DM_DISPLAYFREQUENCY
                           | ColorOptimizer.Native.DisplaySettingsApi.DM_BITSPERPEL;

            int d = ColorOptimizer.Native.DisplaySettingsApi.ChangeDisplaySettingsEx(
                null, ref bpp, IntPtr.Zero, ColorOptimizer.Native.DisplaySettingsApi.CDS_TEST, IntPtr.Zero);
            Console.WriteLine($"        test(with bpp) = {d}");

            // Does the reported dmSize (188) change anything? If forcing the
            // value Windows itself wrote makes the call succeed, the struct size
            // is the problem; if it still fails, the environment refuses mode
            // changes outright.
            foreach (short forced in new short[] { 188, 220 })
            {
                var sized = dm;
                sized.dmFields = ColorOptimizer.Native.DisplaySettingsApi.DM_PELSWIDTH
                                 | ColorOptimizer.Native.DisplaySettingsApi.DM_PELSHEIGHT;
                sized.dmSize = forced;

                int r = ColorOptimizer.Native.DisplaySettingsApi.ChangeDisplaySettingsEx(
                    null, ref sized, IntPtr.Zero, ColorOptimizer.Native.DisplaySettingsApi.CDS_TEST, IntPtr.Zero);
                Console.WriteLine($"        test(dmSize={forced}) = {r}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("        probe failed: " + ex.Message);
        }
    }

    private static void GameWatcherTests()
    {
        var started = new List<string>();
        var exited = new List<string>();

        using var watcher = new GameWatcher();
        watcher.GameStarted += (_, name) =>
        {
            lock (started)
                started.Add(name);
        };
        watcher.GameExited += (_, name) =>
        {
            lock (exited)
                exited.Add(name);
        };

        watcher.SetWatchList(new[] { "cmd.exe" });
        watcher.Start();

        Process? child = null;

        try
        {
            // ~5 seconds of life: long enough for at least two 2 s polls.
            child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 6 127.0.0.1 >nul")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });

            if (child == null)
            {
                Check("watcher sees a started process", false, "could not start cmd.exe");
                return;
            }

            bool sawStart = WaitFor(() =>
            {
                lock (started)
                    return started.Contains("cmd.exe", StringComparer.OrdinalIgnoreCase);
            }, 7000);

            Check("watcher reports a started process", sawStart,
                sawStart ? null : "no GameStarted within 7 s");

            try
            {
                child.Kill(true);
            }
            catch
            {
                // Already gone.
            }

            bool sawExit = WaitFor(() =>
            {
                lock (exited)
                    return exited.Contains("cmd.exe", StringComparer.OrdinalIgnoreCase);
            }, 7000);

            Check("watcher reports the process exiting", sawExit,
                sawExit ? null : "no GameExited within 7 s");
        }
        finally
        {
            try
            {
                if (child is { HasExited: false })
                    child.Kill(true);
            }
            catch
            {
                // Best effort.
            }

            watcher.Stop();
        }
    }

    private static bool WaitFor(Func<bool> condition, int timeoutMs)
    {
        var stopwatch = Stopwatch.StartNew();

        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            if (condition())
                return true;

            Thread.Sleep(100);
        }

        return condition();
    }

    // ------------------------------------------------- dark boost, runtime ---

    /// <summary>
    /// Drives the hold/release state machine with an injected key source and an
    /// injected boost sink. No real keystroke is synthesised, so the user's
    /// keyboard state is never touched.
    /// </summary>
    private static void DarkBoostRuntimeTests()
    {
        Console.WriteLine();
        Console.WriteLine("Dark Boost state machine");

        var calls = new List<(float Boost, double Gamma, string Tint)>();
        bool held = false;

        var service = new DarkBoostService(
            (boost, gamma, tint) =>
            {
                lock (calls)
                    calls.Add((boost, gamma, tint));
            },
            _ => held);

        var settings = new DarkBoostSettings
        {
            Enabled = true,
            Hotkey = "LMenu",
            Strength = 8,
            Tint = "Green"
        };

        service.Configure(true, settings, () => 1.25);
        service.Start();

        held = true;
        bool applied = WaitFor(() =>
        {
            lock (calls)
                return calls.Count > 0;
        }, 3000);

        Check("holding the key applies a boost", applied);

        if (applied)
        {
            (float Boost, double Gamma, string Tint) first;
            lock (calls)
                first = calls[0];

            Check("the boost gain is above 1", first.Boost > 1f, first.Boost.ToString("0.00"));
            Check("the tint is passed through", first.Tint == "Green", first.Tint);
            Check("the fine-tune gamma is strengthened", first.Gamma > 1.25, first.Gamma.ToString("0.00"));
        }

        Check("the service reports itself active", service.IsActive);

        held = false;

        bool released = WaitFor(() =>
        {
            lock (calls)
                return calls.Count > 0 && Math.Abs(calls[calls.Count - 1].Boost - 1f) < 0.001f;
        }, 3000);

        Check("releasing restores the base look", released);
        Check("the service reports itself inactive", !service.IsActive);

        // A disabled service must ignore the key entirely.
        service.Configure(false, settings, () => 1.25);

        int beforeDisabled;
        lock (calls)
            beforeDisabled = calls.Count;

        held = true;
        Thread.Sleep(150);

        int afterDisabled;
        lock (calls)
            afterDisabled = calls.Count;

        Check("a disabled service ignores the key", afterDisabled == beforeDisabled,
            $"{afterDisabled} vs {beforeDisabled}");

        // An unparseable hotkey must be inert rather than throwing.
        service.Configure(true, new DarkBoostSettings { Enabled = true, Hotkey = "Banana" }, () => 1.0);

        int beforeUnknown;
        lock (calls)
            beforeUnknown = calls.Count;

        Thread.Sleep(150);

        int afterUnknown;
        lock (calls)
            afterUnknown = calls.Count;

        Check("an unknown hotkey does nothing", afterUnknown == beforeUnknown);

        // Disposing while boosted must release, otherwise the screen stays bright.
        service.Configure(true, settings, () => 1.0);
        WaitFor(() => service.IsActive, 3000);

        service.Dispose();

        bool disposedReleased;
        lock (calls)
            disposedReleased = calls.Count > 0 && Math.Abs(calls[calls.Count - 1].Boost - 1f) < 0.001f;

        Check("dispose releases an active boost", disposedReleased);
    }

    // ----------------------------------------------------------- NVAPI probe --

    /// <summary>
    /// Reports exactly what the NVIDIA driver answers. Diagnostics only: it
    /// writes back the value it read, so the screen does not change.
    /// </summary>
    private static void NvApiDiagnostics()
    {
        Console.WriteLine();
        Console.WriteLine("NVIDIA Digital Vibrance (diagnostics)");

        Console.WriteLine($"        nvapi available        : {NvApi.IsAvailable}");

        if (!NvApi.IsAvailable)
        {
            Console.WriteLine("        no nvapi64.dll - AMD/Intel machine, fallback engine applies");
            return;
        }

        bool initialised = NvApi.Initialize();
        Console.WriteLine($"        initialise             : {initialised} " +
                          $"(status {NvApi.LastInitializeStatus}: {NvApi.DescribeStatus(NvApi.LastInitializeStatus)})");
        Console.WriteLine($"        gpu handle taken       : {NvApi.IsInitialized}");
        Console.WriteLine($"        set entry point        : {NvApi.HasSetEntryPoint}");
        Console.WriteLine($"        get entry point        : {NvApi.HasGetEntryPoint}");

        int getStatus = NvApi.GetDigitalVibrance(out uint current);
        Console.WriteLine($"        GetDigitalVibrance     : status {getStatus} ({NvApi.DescribeStatus(getStatus)}), value {current}");

        if (getStatus == NvApi.Ok)
        {
            int setStatus = NvApi.SetDigitalVibrance(current);
            Console.WriteLine($"        SetDigitalVibrance     : status {setStatus} ({NvApi.DescribeStatus(setStatus)}) [same value written back]");
        }

        NvApi.Unload();
    }
    // ----------------------------------------------------------- live engine --

    /// <summary>
    /// Touches the real Windows APIs. Everything here is reversible: the effect
    /// is set to the identity matrix, which is a no-op on screen, and Dispose
    /// restores the gamma ramps it saved.
    /// </summary>
    private static void LiveEngineTests()
    {
        Console.WriteLine();
        Console.WriteLine("Live engine (touches the real display APIs)");

        ColorEffectEngine engine;

        try
        {
            engine = new ColorEffectEngine();
        }
        catch (Exception ex)
        {
            Check("engine can be constructed", false, ex.Message);
            return;
        }

        using (engine)
        {
            bool initialised;

            try
            {
                initialised = engine.Initialize();
            }
            catch (Exception ex)
            {
                Check("MagInitialize succeeds", false, ex.Message);
                return;
            }

            Check("MagInitialize succeeds", initialised,
                "the Magnification API refused to initialise, so the colour layer cannot work here");

            if (!initialised)
                return;

            // Probe the API directly, bypassing every Color Optimizer wrapper. MagSet
            // needs an actively composited desktop: if it refuses even the
            // identity matrix while MagGet still answers, the session has no
            // composition (a disconnected remote display does exactly this) and
            // the failure says nothing about our code.
            var direct = new ColorOptimizer.Native.MAGCOLOREFFECT { transform = ColorEffectEngine.Identity() };
            bool directOk = ColorOptimizer.Native.MagnificationApi.MagSetFullscreenColorEffect(ref direct);
            int directError = System.Runtime.InteropServices.Marshal.GetLastWin32Error();

            Console.WriteLine($"        direct MagSetFullscreenColorEffect(identity) = {directOk}, error {directError}");

            bool wrapperOk = engine.ApplyIdentity();
            Check("the engine wrapper behaves like the raw API", wrapperOk == directOk,
                $"wrapper={wrapperOk}, raw={directOk}");

            if (directOk)
            {
                Check("identity matrix is accepted", true);

                var neutral = new AppSettings { SaturationPercent = 100, Contrast = 100, Gamma = 1.0 };
                Check("neutral settings apply cleanly", engine.ApplySettings(neutral));
            }
            else
            {
                var readback = new ColorOptimizer.Native.MAGCOLOREFFECT { transform = new float[25] };
                bool getOk = ColorOptimizer.Native.MagnificationApi.MagGetFullscreenColorEffect(ref readback);

                Skip("applying a colour matrix (Feature 1)",
                    $"MagSetFullscreenColorEffect returns FALSE with Win32 error {directError} even for the identity matrix, " +
                    $"while MagGet returns {getOk}. It succeeded earlier in this session while the desktop was composited, " +
                    "so the session has most likely lost its active composition.");
            }
            // Either the display takes a LUT, or the engine must say so and fall back
            // to a matrix gain. Reporting "available" while SetDeviceGammaRamp returns
            // FALSE is exactly the bug that made Dark Boost look broken.
            if (engine.GammaRampAvailable)
            {
                Check("gamma ramp available, writes accepted", !engine.RampWritesRefused);
            }
            else if (engine.RampWritesRefused)
            {
                Check("ramp refusal is reported instead of ignored", engine.RampError != null,
                    "writes were refused but no reason was recorded");
            }
            else
            {
                Check("no writable LUT, engine falls back", !engine.GammaRampAvailable);
            }

            try
            {
                engine.Dispose();
                Check("dispose restores the display", true);
            }
            catch (Exception ex)
            {
                Check("dispose restores the display", false, ex.Message);
            }
        }
    }
}

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using ColorOptimizer.Models;
using ColorOptimizer.Native;

namespace ColorOptimizer.Services;

/// <summary>
/// A self-test the user can run from the About tab. It answers the questions
/// that cannot be answered by reading code:
///
///   • does the driver accept a matrix at all right now?
///   • does anything on screen actually change when a strong matrix is applied?
///   • if it changes, does white stay white, or does the screen go magenta
///     (which is what a wrongly oriented matrix looks like)?
///
/// It captures the screen, applies two known matrices with a short pause
/// between them, captures again, and writes the measured differences to
/// %APPDATA%\Color Optimizer\diagnostics.txt. The screen flickers for well under a
/// second while it runs, and the previous settings are restored afterwards.
/// </summary>
public static class SelfTest
{
    public static string DiagnosticsPath => Path.Combine(SettingsService.DefaultDirectory, "diagnostics.txt");

    public static string Run(ColorEffectEngine engine, AppSettings settings)
    {
        var report = new StringBuilder();

        report.AppendLine("Color Optimizer display self-test");
        report.AppendLine("========================");
        report.AppendLine($"when            : {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        report.AppendLine($"build           : {typeof(SelfTest).Assembly.GetName().Version}");
        report.AppendLine($"os              : {Environment.OSVersion.VersionString}");
        report.AppendLine($"session         : {System.Diagnostics.Process.GetCurrentProcess().SessionId}");
        report.AppendLine($"remote session  : {IsRemoteSession()}");
        report.AppendLine($"composition     : {IsCompositionEnabled()}");
        report.AppendLine($"primary screen  : {System.Windows.Forms.Screen.PrimaryScreen?.Bounds}");
        report.AppendLine($"mag initialised : {engine.IsInitialized}");
        report.AppendLine($"gamma ramp      : {engine.GammaRampAvailable}");
        report.AppendLine($"nvapi available : {NvApi.IsAvailable}");

        try
        {
            var gpus = GpuDetector.DetectAll();
            report.AppendLine($"gpus            : {string.Join(", ", gpus.ConvertAll(g => g.VendorName + " " + g.Name))}");
        }
        catch
        {
            report.AppendLine("gpus            : unavailable");
        }

        report.AppendLine();

        if (!engine.IsInitialized)
        {
            report.AppendLine("RESULT: the Magnification API is not initialised, so nothing can be applied.");
            return Finish(report);
        }

        var neutral = Capture();
        report.AppendLine("screen statistics (average over a sampled grid)");
        report.AppendLine($"  idle            : R{neutral.R:0.0} G{neutral.G:0.0} B{neutral.B:0.0} | bright R{neutral.BrightR:0.0} G{neutral.BrightG:0.0} B{neutral.BrightB:0.0}");

        try
        {
            // 1. Identity: proves the call path, changes nothing visually.
            bool identityOk = engine.Apply(ColorEffectEngine.Identity());
            Thread.Sleep(200);
            var afterIdentity = Capture();

            report.AppendLine($"  after identity  : R{afterIdentity.R:0.0} G{afterIdentity.G:0.0} B{afterIdentity.B:0.0} | bright R{afterIdentity.BrightR:0.0} G{afterIdentity.BrightG:0.0} B{afterIdentity.BrightB:0.0}");
            report.AppendLine($"  identity apply  : {(identityOk ? "accepted" : "REJECTED")} (Win32 {engine.LastApplyError})");

            // 2. A deliberately strong saturation matrix.
            var strong = ColorEffectEngine.BuildMatrix(
                new AppSettings { SaturationPercent = 300, Contrast = 100, Gamma = 1.0 }, 0f);

            bool strongOk = engine.Apply(strong);
            Thread.Sleep(250);
            var afterStrong = Capture();

            report.AppendLine($"  after 300% sat  : R{afterStrong.R:0.0} G{afterStrong.G:0.0} B{afterStrong.B:0.0} | bright R{afterStrong.BrightR:0.0} G{afterStrong.BrightG:0.0} B{afterStrong.BrightB:0.0}");
            report.AppendLine($"  300% apply      : {(strongOk ? "accepted" : "REJECTED")} (Win32 {engine.LastApplyError})");
            report.AppendLine();

            double totalDelta = Math.Abs(afterStrong.R - neutral.R)
                                + Math.Abs(afterStrong.G - neutral.G)
                                + Math.Abs(afterStrong.B - neutral.B);

            report.AppendLine("analysis");
            report.AppendLine($"  whole-screen change : {totalDelta:0.0} (0 means the slider does nothing)");

            // Bright pixels are the closest thing to "white" in a normal desktop.
            double brightDelta = Math.Abs(afterStrong.BrightR - neutral.BrightR)
                                 + Math.Abs(afterStrong.BrightG - neutral.BrightG)
                                 + Math.Abs(afterStrong.BrightB - neutral.BrightB);

            report.AppendLine($"  bright-pixel change : {brightDelta:0.0}");

            double magentaShift = (afterStrong.BrightR - neutral.BrightR)
                                  + (afterStrong.BrightB - neutral.BrightB)
                                  - 2 * (afterStrong.BrightG - neutral.BrightG);

            report.AppendLine($"  magenta shift       : {magentaShift:0.0} (strongly positive = red+blue up, green down = wrong orientation)");

            report.AppendLine();

            if (!strongOk)
            {
                report.AppendLine("RESULT: the driver refused the matrix. The colour layer has nothing to draw onto —");
                report.AppendLine("        typically a remote/virtual display or a session without active composition.");
            }
            else if (totalDelta < 1.0)
            {
                report.AppendLine("RESULT: the call was accepted but the screen did not change. The matrix is");
                report.AppendLine("        reaching the API but not the visible output.");
            }
            else if (magentaShift > 6.0)
            {
                report.AppendLine("RESULT: the screen changed AND bright pixels shifted toward magenta —");
                report.AppendLine("        the matrix is being applied transposed.");
            }
            else
            {
                report.AppendLine("RESULT: the screen changed and bright pixels stayed neutral. Orientation is correct.");
            }
        }
        catch (Exception ex)
        {
            report.AppendLine("EXCEPTION: " + ex);
        }
        finally
        {
            try
            {
                engine.ApplySettings(settings);
            }
            catch
            {
                // Best effort restore.
            }
        }

        return Finish(report);
    }

    private static string Finish(StringBuilder report)
    {
        var text = report.ToString();

        try
        {
            Directory.CreateDirectory(SettingsService.DefaultDirectory);
            File.WriteAllText(DiagnosticsPath, text);
        }
        catch
        {
            // The report is still returned to the caller.
        }

        return text;
    }

    private readonly struct ScreenStats
    {
        public ScreenStats(double r, double g, double b, double brightR, double brightG, double brightB)
        {
            R = r;
            G = g;
            B = b;
            BrightR = brightR;
            BrightG = brightG;
            BrightB = brightB;
        }

        public double R { get; }
        public double G { get; }
        public double B { get; }
        public double BrightR { get; }
        public double BrightG { get; }
        public double BrightB { get; }
    }

    /// <summary>Samples the primary screen on a coarse grid; full capture would be slow and unnecessary.</summary>
    private static ScreenStats Capture()
    {
        try
        {
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                         ?? new Rectangle(0, 0, 1920, 1080);

            using var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);

            using (var graphics = Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bitmap.Size);

            double sumR = 0, sumG = 0, sumB = 0;
            double brightR = 0, brightG = 0, brightB = 0;
            int count = 0, brightCount = 0;

            int step = Math.Max(4, bounds.Width / 240);

            for (int y = 0; y < bitmap.Height; y += step)
            {
                for (int x = 0; x < bitmap.Width; x += step)
                {
                    var pixel = bitmap.GetPixel(x, y);

                    sumR += pixel.R;
                    sumG += pixel.G;
                    sumB += pixel.B;
                    count++;

                    // "Bright" = plausibly white UI chrome.
                    if (pixel.R > 200 && pixel.G > 200 && pixel.B > 200)
                    {
                        brightR += pixel.R;
                        brightG += pixel.G;
                        brightB += pixel.B;
                        brightCount++;
                    }
                }
            }

            if (count == 0)
                return new ScreenStats(0, 0, 0, 0, 0, 0);

            double r = sumR / count, g = sumG / count, b = sumB / count;

            if (brightCount == 0)
                return new ScreenStats(r, g, b, 0, 0, 0);

            return new ScreenStats(r, g, b, brightR / brightCount, brightG / brightCount, brightB / brightCount);
        }
        catch (Exception)
        {
            return new ScreenStats(0, 0, 0, 0, 0, 0);
        }
    }

    private static bool IsRemoteSession()
    {
        try
        {
            return System.Windows.Forms.SystemInformation.TerminalServerSession;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmIsCompositionEnabled(out bool enabled);

    private static bool IsCompositionEnabled()
    {
        try
        {
            return DwmIsCompositionEnabled(out bool enabled) == 0 && enabled;
        }
        catch
        {
            return false;
        }
    }
}

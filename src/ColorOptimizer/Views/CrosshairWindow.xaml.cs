using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ColorOptimizer.Models;
using ColorOptimizer.Native;

namespace ColorOptimizer.Views;

/// <summary>
/// Click-through crosshair overlay (Feature 6).
///
/// Implementation notes that matter for the acceptance criteria:
///   • <c>WS_EX_TRANSPARENT</c> makes the whole window invisible to hit-testing,
///     so clicks and drags pass to the game; <c>WS_EX_NOACTIVATE</c> stops it
///     stealing focus when it appears; <c>WS_EX_TOOLWINDOW</c> keeps it out of
///     Alt-Tab and the taskbar.
///   • It is <c>Topmost</c>, which covers borderless and windowed games. In
///     exclusive fullscreen nothing external can draw over the swap chain — the
///     UI says so rather than pretending otherwise.
///   • Nothing is animated and nothing polls: cost is one static window, which
///     is why it stays under the 1% CPU budget in the spec.
/// </summary>
public partial class CrosshairWindow : Window
{
    /// <summary>Canvas is square and centred; 220 px covers the 100 px maximum plus outline.</summary>
    private const double CanvasSize = 220;

    /// <summary>
    /// Number of shapes currently drawn. Exposed so the geometry can be checked
    /// without a screenshot: a style that produces no shapes is a broken
    /// crosshair even though nothing throws.
    /// </summary>
    public int ShapeCount => Root.Children.Count;

    /// <summary>True once the click-through extended styles are applied to the HWND.</summary>
    public bool IsClickThrough { get; private set; }

    public CrosshairWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            int exStyle = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);

            exStyle |= NativeMethods.WS_EX_TRANSPARENT
                       | NativeMethods.WS_EX_LAYERED
                       | NativeMethods.WS_EX_TOOLWINDOW
                       | NativeMethods.WS_EX_NOACTIVATE;

            NativeMethods.SetWindowLong(handle, NativeMethods.GWL_EXSTYLE, exStyle);

            IsClickThrough = (NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE)
                              & NativeMethods.WS_EX_TRANSPARENT) != 0;
        }
        catch
        {
            // Without the styles the crosshair still draws; it would just be
            // clickable and focusable, which is bad but not fatal.
        }
    }

    /// <summary>Rebuilds the geometry and repositions the window.</summary>
    public void Apply(CrosshairSettings settings)
    {
        if (settings == null)
            return;

        settings.EnsureValid();

        Width = CanvasSize;
        Height = CanvasSize;

        Root.Children.Clear();
        Root.Opacity = Math.Clamp(settings.Opacity / 100.0, 0.0, 1.0);

        var color = ParseColor(settings.Color, Colors.Lime);
        double centre = CanvasSize / 2.0;

        switch (settings.Style)
        {
            case "Dot":
                BuildDot(centre, settings.Size, color);
                break;

            case "Circle":
                BuildCircle(centre, settings.Size, color, settings.Outline);
                break;

            case "T":
                BuildTee(centre, settings.Size, color, settings.Outline);
                break;

            case "Picture":
                BuildPicture(centre, settings.Size, settings.PicturePath, settings.Outline);
                break;

            default:
                BuildCross(centre, settings.Size, color, settings.Outline);
                break;
        }

        PositionWindow(settings);
    }

    /// <summary>Centres on the primary screen and applies the user's pixel offset.</summary>
    private void PositionWindow(CrosshairSettings settings)
    {
        double screenWidth = SystemParameters.PrimaryScreenWidth;
        double screenHeight = SystemParameters.PrimaryScreenHeight;

        // Offsets are specified in pixels and the window is DPI-aware, so they
        // are applied in device-independent units one-to-one.
        Left = (screenWidth / 2.0) - (CanvasSize / 2.0) + settings.OffsetX;
        Top = (screenHeight / 2.0) - (CanvasSize / 2.0) + settings.OffsetY;
    }

    private void BuildDot(double centre, int size, Color color)
    {
        double diameter = Math.Clamp(size, 1, 100);

        var dot = new Ellipse
        {
            Width = diameter,
            Height = diameter,
            Fill = new SolidColorBrush(color)
        };

        Canvas.SetLeft(dot, centre - diameter / 2.0);
        Canvas.SetTop(dot, centre - diameter / 2.0);
        Root.Children.Add(dot);
    }

    private void BuildCross(double centre, int size, Color color, bool outline)
    {
        double length = Math.Clamp(size, 2, 100);
        double thickness = Math.Max(1, length / 8.0);

        // Gap in the middle so the cross never hides what is directly under the
        // reticle — the same reason real crosshairs are four separate arms.
        double gap = Math.Max(1, length / 5.0);
        double arm = (length - gap) / 2.0;

        AddBar(centre - gap / 2.0 - arm, centre - thickness / 2.0, arm, thickness, color, outline);
        AddBar(centre + gap / 2.0, centre - thickness / 2.0, arm, thickness, color, outline);
        AddBar(centre - thickness / 2.0, centre - gap / 2.0 - arm, thickness, arm, color, outline);
        AddBar(centre - thickness / 2.0, centre + gap / 2.0, thickness, arm, color, outline);
    }

    private void AddBar(double x, double y, double width, double height, Color color, bool outline)
    {
        if (outline)
        {
            var halo = new Rectangle
            {
                Width = width + 2,
                Height = height + 2,
                Fill = new SolidColorBrush(Color.FromArgb(0xAA, 0, 0, 0))
            };

            Canvas.SetLeft(halo, x - 1);
            Canvas.SetTop(halo, y - 1);
            Root.Children.Add(halo);
        }

        var bar = new Rectangle
        {
            Width = width,
            Height = height,
            Fill = new SolidColorBrush(color)
        };

        Canvas.SetLeft(bar, x);
        Canvas.SetTop(bar, y);
        Root.Children.Add(bar);
    }

    private void BuildCircle(double centre, int size, Color color, bool outline)
    {
        double diameter = Math.Clamp(size, 4, 100);
        double thickness = Math.Max(1, diameter / 12.0);

        if (outline)
        {
            var halo = new Ellipse
            {
                Width = diameter + 2,
                Height = diameter + 2,
                Stroke = new SolidColorBrush(Color.FromArgb(0xAA, 0, 0, 0)),
                StrokeThickness = thickness + 2
            };

            Canvas.SetLeft(halo, centre - (diameter + 2) / 2.0);
            Canvas.SetTop(halo, centre - (diameter + 2) / 2.0);
            Root.Children.Add(halo);
        }

        var ring = new Ellipse
        {
            Width = diameter,
            Height = diameter,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = thickness
        };

        Canvas.SetLeft(ring, centre - diameter / 2.0);
        Canvas.SetTop(ring, centre - diameter / 2.0);
        Root.Children.Add(ring);

        // A ring alone is hard to aim with; a 2 px centre pip fixes that.
        var pip = new Ellipse
        {
            Width = 2,
            Height = 2,
            Fill = new SolidColorBrush(color)
        };

        Canvas.SetLeft(pip, centre - 1);
        Canvas.SetTop(pip, centre - 1);
        Root.Children.Add(pip);
    }

    private void BuildTee(double centre, int size, Color color, bool outline)
    {
        double length = Math.Clamp(size, 4, 100);
        double thickness = Math.Max(1, length / 8.0);

        // Horizontal bar on top, stem hanging down: the classic "T" reticle.
        AddBar(centre - length / 2.0, centre - length / 2.0, length, thickness, color, outline);
        AddBar(centre - thickness / 2.0, centre - length / 2.0, thickness, length, color, outline);
    }

    private void BuildPicture(double centre, int size, string? path, bool outline)
    {
        double dimension = Math.Clamp(size, 8, 100);

        BitmapImage? bitmap = LoadBitmap(path);
        if (bitmap == null)
        {
            // A missing or unreadable picture must not leave the user with an
            // invisible crosshair and no explanation, so fall back to a dot.
            BuildDot(centre, size, Colors.OrangeRed);
            return;
        }

        if (outline)
        {
            var halo = new Rectangle
            {
                Width = dimension + 2,
                Height = dimension + 2,
                Fill = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0))
            };

            Canvas.SetLeft(halo, centre - (dimension + 2) / 2.0);
            Canvas.SetTop(halo, centre - (dimension + 2) / 2.0);
            Root.Children.Add(halo);
        }

        var image = new Image
        {
            Source = bitmap,
            Width = dimension,
            Height = dimension,
            Stretch = Stretch.Uniform
        };

        Canvas.SetLeft(image, centre - dimension / 2.0);
        Canvas.SetTop(image, centre - dimension / 2.0);
        Root.Children.Add(image);
    }

    /// <summary>
    /// Loads a user PNG. The file is opened with read sharing and closed
    /// immediately (OnLoad) so the user can replace it while the overlay runs.
    /// </summary>
    private static BitmapImage? LoadBitmap(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static Color ParseColor(string? value, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        try
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }
        catch
        {
            return fallback;
        }
    }
}

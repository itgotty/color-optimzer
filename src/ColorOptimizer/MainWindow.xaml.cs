using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using ColorOptimizer.Models;
using ColorOptimizer.Native;
using ColorOptimizer.Services;
using ColorOptimizer.Views;
using Forms = System.Windows.Forms;

namespace ColorOptimizer;

public partial class MainWindow : Window
{
    private static readonly (byte r, byte g, byte b)[] PreviewColors =
    {
        (255, 0, 0), (255, 140, 0), (255, 220, 0), (0, 180, 0),
        (0, 180, 255), (80, 80, 255), (180, 0, 255), (150, 150, 150)
    };

    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;
    private readonly ColorEffectEngine _engine;
    private readonly DisplayModeService _displayService;
    private readonly bool _magInitialized;
    private readonly bool _nvidiaDetected;
    private bool _vibranceIsNvidia;

    private Forms.NotifyIcon? _tray;
    private bool _allowClose;
    private bool _uiReady;
    private bool _populatingDisplay;

    private DispatcherTimer? _fullscreenTimer;
    private DispatcherTimer? _effectWatchdog;
    private bool _exclusiveFullscreen;

    private PresetService? _presetService;
    private GameWatcher? _gameWatcher;
    private LibraryService? _library;
    private CrosshairWindow? _crosshair;
    private DarkBoostService? _darkBoost;
    private GlobalHotkey? _crosshairHotkey;

    private LookPreset? _preGameSnapshot;
    private string? _activeGameProcess;
    private bool _suppressSliderApply;
    private bool _darkBoostWarningShown;

    public MainWindow(AppSettings settings, SettingsService settingsService, ColorEffectEngine engine, bool magInitialized)
    {
        // Assign dependencies before InitializeComponent so XAML event handlers
        // (which can fire while the visual tree is built) never see null fields.
        _settings = settings;
        _settingsService = settingsService;
        _engine = engine;
        _magInitialized = magInitialized;
        _displayService = new DisplayModeService();
        _nvidiaDetected = GpuDetector.Detect().Vendor == GpuVendor.Nvidia;

        // Driver-backed vibrance only when the driver actually exports the call.
        // Current NVIDIA drivers serve neither the getter nor the setter through
        // nvapi_QueryInterface, so assuming "NVIDIA mode" left the slider doing
        // nothing at all — silently, which is the worst possible failure.
        _vibranceIsNvidia = _nvidiaDetected && NvApi.HasSetEntryPoint;

        InitializeComponent();

        SetupPreviewSwatches();
        SetupTray();

        ShowBuildStamp();

        // The visual tree is fully built; let handlers run now.
        _uiReady = true;

        // Fit short screens (a 768 px laptop, a 600 px VM) without ever going
        // below the MinHeight the layout needs — otherwise the Quit button and
        // the status dot fall off the bottom edge with no way to reach them.
        var workArea = SystemParameters.WorkArea;
        Height = Math.Min(Height, Math.Max(MinHeight, workArea.Height - 32));
        Width = Math.Min(Width, Math.Max(MinWidth, workArea.Width - 32));

        // Fullscreen awareness. Polled at ~1.4 Hz: cheap enough to ignore, fast
        // enough that the hint appears while the user is still tabbing in.
        _fullscreenTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(700)
        };
        _fullscreenTimer.Tick += FullscreenTimer_Tick;
        _fullscreenTimer.Start();

        // The colour layer can be dropped by a display-mode change, a driver
        // reset or a DWM restart. Check every few seconds and put it back, so the
        // effect cannot silently disappear mid-session.
        _effectWatchdog = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _effectWatchdog.Tick += EffectWatchdog_Tick;
        _effectWatchdog.Start();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        SaturationSlider.Value = _settings.SaturationPercent;
        UpdateSaturationLabel();

        ConfigureVibranceUi(_vibranceIsNvidia, null);

        HueSlider.Value = _settings.Hue;
        ContrastSlider.Value = _settings.Contrast;
        GammaSlider.Value = _settings.Gamma;
        UpdateVibranceLabel();
        UpdateFineTuneLabels();

        InitializePresets();
        InitializeGames();
        InitializeSidebarSettings();
        BuildStretchPresets();
        InitializeCrosshair();
        InitializeDarkBoost();

        NavColor.IsChecked = true;

        PopulateDisplay();
        UpdateEffectStatus();

        // Paint the preview once up front: at start-up no slider value changes,
        // so no ValueChanged fires and the swatches (and their explanatory note)
        // would stay empty until the first drag.
        UpdatePreview();
    }

    // ---------------------------------------------------------------- Color --

    private void SaturationSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _suppressSliderApply)
            return;

        UpdateSaturationLabel();
        ApplyColorSettingsSoon();
    }

    private void UpdateSaturationLabel()
    {
        int value = (int)SaturationSlider.Value;
        SaturationValueText.Text = $"{value}%";
        ResetSaturationButton.IsEnabled = value != 100;
        UpdateEffectiveSaturationText();
    }

    /// <summary>
    /// Switches the whole screen to neutral so the difference can be seen exactly.
    /// This really bypasses the engine instead of faking an "original" swatch: the
    /// layer covers the window too, so only a real bypass is honest.
    /// </summary>
    private bool _comparing;

    private void CompareButton_Click(object sender, RoutedEventArgs e)
    {
        _comparing = !_comparing;

        try
        {
            _engine.SetBypass(_comparing);
        }
        catch
        {
            // A bypass that fails must not leave the app in a weird state.
            _comparing = false;
        }

        CompareButton.Content = _comparing ? "Showing original" : "Show original";
        CompareButton.Foreground = _comparing
            ? (Brush)FindResource("AccentBrush")
            : (Brush)FindResource("TextBrush");

        UpdateEffectStatus();
    }
    private void ResetSaturation_Click(object sender, RoutedEventArgs e)
    {
        SaturationSlider.Value = 100;
    }

    private void VibranceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _suppressSliderApply)
            return;

        int raw = (int)Math.Round(VibranceSlider.Value);

        if (_vibranceIsNvidia)
        {
            _settings.Vibrance = raw;

            int status = NvApi.SetDigitalVibrance((uint)raw);

            if (status != NvApi.Ok)
            {
                // The driver refused mid-session. Never leave the slider dead:
                // switch to our own engine and say why.
                FallBackToEngineVibrance(raw, status);
                return;
            }
        }
        else
        {
            _settings.Vibrance = (int)Math.Round(raw / 200.0 * 100.0);
        }

        UpdateVibranceLabel();
        ApplyColorSettings();
    }

    private void HueSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _suppressSliderApply) return;
        UpdateFineTuneLabels();
        ApplyColorSettingsSoon();
    }

    private void ContrastSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _suppressSliderApply) return;
        UpdateFineTuneLabels();
        ApplyColorSettingsSoon();
    }

    private void GammaSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _suppressSliderApply) return;
        UpdateFineTuneLabels();
        ApplyColorSettingsSoon();
    }

    private void ResetFineTune_Click(object sender, RoutedEventArgs e)
    {
        HueSlider.Value = 0;
        ContrastSlider.Value = 100;
        GammaSlider.Value = 1.0;
    }

    /// <summary>
    /// Applies at most once per frame. A drag fires ValueChanged dozens of times a
    /// second; each apply rebuilds the matrix, writes the ramp and repaints the
    /// preview. Collapsing them keeps the thumb glued to the pointer.
    /// </summary>
    private bool _applyScheduled;

    private void ApplyColorSettingsSoon()
    {
        if (_applyScheduled)
            return;

        _applyScheduled = true;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            _applyScheduled = false;
            ApplyColorSettings();
        }), System.Windows.Threading.DispatcherPriority.Render);
    }
    /// <summary>Recomputes and applies the combined color matrix from every slider.</summary>
    private void ApplyColorSettings()
    {
        if (!_uiReady)
            return;

        _settings.SaturationPercent = (int)Math.Round(SaturationSlider.Value);
        _settings.Hue = HueSlider.Value;
        _settings.Contrast = ContrastSlider.Value;
        _settings.Gamma = GammaSlider.Value;
        _settingsService.Save(_settings);

        // The engine owns two independent halves: the magnification colour matrix
        // and the gamma ramp. Gating the whole call on the matrix having started
        // meant that where MagSetFullscreenColorEffect fails, the ramp was never
        // written - which is exactly why Dark Boost did nothing on such machines.
        _engine.VibranceFallbackFactor = _vibranceIsNvidia ? 0f : _settings.Vibrance / 100f;
        _engine.ApplySettings(_settings);

        UpdatePreview();
        UpdateEffectStatus();

    }

    /// <summary>
    /// Puts the vibrance slider into the correct mode.
    ///
    /// Driver-backed mode drives NVIDIA's own control (0..100). Engine mode adds
    /// saturation through the colour matrix (slider 0..300, stored 0..100) —
    /// the same path AMD and Intel have always used. The engine mode is the
    /// fallback whenever the driver does not offer the call, which is the case
    /// on current NVIDIA drivers.
    /// </summary>
    private void ConfigureVibranceUi(bool driverBacked, int? fallbackReason)
    {
        _uiReady = false;
        try
        {
            if (driverBacked)
            {
                VibranceSlider.Maximum = 100;
                VibranceMaxLabel.Text = "100";
                VibranceHintText.Text = "NVIDIA driver vibrance — also visible in the NVIDIA Control Panel.";
                VibranceSlider.Value = Math.Clamp(_settings.Vibrance, 0, 100);
            }
            else
            {
                VibranceSlider.Maximum = 200;
                VibranceMaxLabel.Text = "200";
                VibranceSlider.Value = Math.Clamp(_settings.Vibrance, 0, 100) / 100.0 * 200.0;

                if (fallbackReason is int status)
                {
                    VibranceHintText.Text =
                        $"Your NVIDIA driver refused the request ({NvApi.DescribeStatus(status)}), " +
                        "so Color Optimizer applies vibrance with its own engine.";
                }
                else if (_nvidiaDetected)
                {
                    VibranceHintText.Text =
                        "Your NVIDIA driver does not expose Digital Vibrance to apps, so Color Optimizer applies " +
                        "the same effect with its own engine.";
                }
                else
                {
                    VibranceHintText.Text = "AMD/Intel: Color Optimizer applies the same effect with its own engine.";
                }
            }
        }
        finally
        {
            _uiReady = true;
        }

        UpdateVibranceLabel();
    }

    private void FallBackToEngineVibrance(int sliderValue, int status)
    {
        _vibranceIsNvidia = false;
        _settings.Vibrance = Math.Clamp(sliderValue, 0, 100);
        ConfigureVibranceUi(false, status);
        ApplyColorSettings();
    }

    private void UpdateVibranceLabel()
    {
        VibranceValueText.Text = ((int)Math.Round(VibranceSlider.Value)).ToString();
        UpdateEffectiveSaturationText();
    }

    /// <summary>
    /// Saturation and vibrance are the same operation here, and saying so is the
    /// only honest option: a 5x5 colour matrix can only scale saturation
    /// linearly, so a second "vibrance" slider can only multiply it. Real
    /// vibrance (protecting already-saturated colours) needs per-pixel work,
    /// which the Magnification API does not offer.
    /// </summary>
    private void UpdateEffectiveSaturationText()
    {
        if (VibranceEffectiveText == null)
            return;

        if (_vibranceIsNvidia)
        {
            VibranceEffectiveText.Text = "Applied by the NVIDIA driver as its own control, separate from Saturation.";
            return;
        }

        double saturation = SaturationSlider.Value / 100.0;
        double vibrance = 1.0 + _settings.Vibrance / 100.0;
        double effective = saturation * vibrance * 100.0;

        VibranceEffectiveText.Text =
            $"Vibrance multiplies Saturation, so together they give about {effective:0}%. " +
            "The Windows API can only scale colour linearly — that is why the two sliders behave alike.";
    }

    private void UpdateFineTuneLabels()
    {
        HueValueText.Text = $"{(int)Math.Round(HueSlider.Value)}°";
        ContrastValueText.Text = $"{(int)Math.Round(ContrastSlider.Value)}%";
        GammaValueText.Text = GammaSlider.Value.ToString("0.00");
    }

    private void SetupPreviewSwatches()
    {
        foreach (var (r, g, b) in PreviewColors)
        {
            PreviewOriginal.Children.Add(MakeSwatch(r, g, b));
            PreviewFiltered.Children.Add(MakeSwatch(r, g, b));
        }
    }

    private static Rectangle MakeSwatch(byte r, byte g, byte b)
    {
        return new Rectangle
        {
            Width = 58,
            Height = 34,
            RadiusX = 6,
            RadiusY = 6,
            Margin = new Thickness(0, 0, 6, 0),
            Fill = new SolidColorBrush(Color.FromRgb(r, g, b))
        };
    }

    private void UpdatePreview()
    {
        var matrix = _settings.EffectEnabled
            ? ColorEffectEngine.BuildMatrix(_settings, _vibranceIsNvidia ? 0f : _settings.Vibrance / 100f)
            : ColorEffectEngine.Identity();

        bool anyClipped = false;

        for (int i = 0; i < PreviewColors.Length; i++)
        {
            var (r, g, b) = PreviewColors[i];

            var (fr, fg, fb) = ColorMatrix.Transform(matrix, r, g, b);

            if (PreviewFiltered.Children[i] is Rectangle filtered)
                filtered.Fill = new SolidColorBrush(Color.FromRgb(fr, fg, fb));

            // The colour layer covers the whole screen, this window included, so
            // an "original" swatch drawn plainly would be filtered as well and the
            // comparison would be meaningless. Pre-compensating it with the
            // inverse matrix makes it *look* untouched.
            if (PreviewOriginal.Children[i] is Rectangle original)
            {
                bool exact = ColorMatrix.TryUntransform(matrix, r, g, b, out byte ur, out byte ug, out byte ub);
                original.Fill = new SolidColorBrush(Color.FromRgb(ur, ug, ub));

                if (!exact)
                    anyClipped = true;
            }
        }

        if (PreviewNoteText != null)
        {
            PreviewNoteText.Text = anyClipped
                ? "Original is pre-compensated with the inverse matrix so it survives the screen filter. " +
                  "Fully saturated samples cannot be restored exactly — those show the closest possible colour."
                : "Original is pre-compensated with the inverse matrix, so it still looks unchanged once the " +
                  "screen filter is applied.";
        }
    }

    // -------------------------------------------------------------- Display --

    private void PopulateDisplay()
    {
        _populatingDisplay = true;
        try
        {
            var current = _displayService.GetCurrent();

            var resolutions = _displayService.GetResolutions();
            if (resolutions.Count == 0)
                resolutions.Add(new DisplayMode(current.Width, current.Height, 0));

            ResolutionCombo.ItemsSource = resolutions;
            var currentRes = resolutions.FirstOrDefault(r => r.Width == current.Width && r.Height == current.Height)
                             ?? resolutions[0];
            ResolutionCombo.SelectedItem = currentRes;

            PopulateRefresh(currentRes.Width, currentRes.Height, current.RefreshRate);

            var hdr = HdrService.GetState();
            HdrToggle.Visibility = hdr.Supported ? Visibility.Visible : Visibility.Collapsed;
            HdrToggle.IsChecked = hdr.Enabled;
        }
        finally
        {
            _populatingDisplay = false;
        }
    }

    private void PopulateRefresh(int width, int height, int currentRate)
    {
        var rates = _displayService.GetRefreshRates(width, height);
        if (rates.Count == 0)
            rates.Add(currentRate > 0 ? currentRate : 60);

        RefreshCombo.ItemsSource = rates;
        RefreshCombo.SelectedItem = rates.Contains(currentRate) ? currentRate : rates[0];
    }

    private void ResolutionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _populatingDisplay || ResolutionCombo.SelectedItem is not DisplayMode mode)
            return;

        var rates = _displayService.GetRefreshRates(mode.Width, mode.Height);
        PopulateRefresh(mode.Width, mode.Height, rates.Count > 0 ? rates[0] : 60);
    }

    private void ApplyDisplay_Click(object sender, RoutedEventArgs e)
    {
        if (ResolutionCombo.SelectedItem is not DisplayMode res)
            return;

        int rate = RefreshCombo.SelectedItem is int r ? r : 60;
        var before = _displayService.GetCurrent();

        var result = _displayService.Apply(res.Width, res.Height, rate, stretched: false);

        if (result.Success)
        {
            _settings.LastWidth = res.Width;
            _settings.LastHeight = res.Height;
            _settings.LastRefreshRate = rate;
            _settingsService.Save(_settings);

            SetStatus(DisplayStatusText, $"Applied {res.Width} x {res.Height} @ {rate} Hz.", ok: true);
        }
        else
        {
            // Rollback to the previous mode on failure.
            _displayService.Apply(before.Width, before.Height, before.RefreshRate, stretched: false);
            SetStatus(DisplayStatusText, result.Message ?? "Failed to apply the display mode.", ok: false);
        }
    }

    private void PresetStretched_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
            return;

        var parts = tag.Split('x');
        if (parts.Length != 2 || !int.TryParse(parts[0], out int w) || !int.TryParse(parts[1], out int h))
            return;

        int rate = RefreshCombo.SelectedItem is int r ? r : 60;
        var before = _displayService.GetCurrent();

        var result = _displayService.Apply(w, h, rate, stretched: true);

        if (result.Success)
        {
            _settings.LastWidth = w;
            _settings.LastHeight = h;
            _settings.LastRefreshRate = rate;
            _settingsService.Save(_settings);
            SetStatus(DisplayStatusText, $"Applied stretched {w} x {h} @ {rate} Hz (Aspect Ratio: Off).", ok: true);
        }
        else
        {
            _displayService.Apply(before.Width, before.Height, before.RefreshRate, stretched: false);
            SetStatus(DisplayStatusText, result.Message ?? "Failed to apply the stretched mode.", ok: false);
        }
    }

    private void ResetDisplay_Click(object sender, RoutedEventArgs e)
    {
        var result = _displayService.ResetToDefault();
        if (result.Success)
            SetStatus(DisplayStatusText, result.Message ?? "Display settings reset to Windows defaults.", ok: true);
        else
            SetStatus(DisplayStatusText, result.Message ?? "Failed to reset display settings.", ok: false);

        PopulateDisplay();
    }

    private void HdrToggle_Click(object sender, RoutedEventArgs e)
    {
        bool enable = HdrToggle.IsChecked == true;
        var error = HdrService.SetEnabled(enable);

        if (error != null)
        {
            HdrToggle.IsChecked = !enable;
            SetStatus(DisplayStatusText, error, ok: false);
        }
        else
        {
            _settings.HdrEnabled = enable;
            _settingsService.Save(_settings);
            SetStatus(DisplayStatusText, enable ? "HDR enabled." : "HDR disabled.", ok: true);
        }
    }

    // ------------------------------------------------------------------ Nav --

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_uiReady)
            return;

        SetPanelVisible(PanelColor, NavColor.IsChecked == true);
        SetPanelVisible(PanelPresets, NavPresets.IsChecked == true);
        SetPanelVisible(PanelLibrary, NavLibrary.IsChecked == true);
        SetPanelVisible(PanelCrosshair, NavCrosshair.IsChecked == true);
        SetPanelVisible(PanelDarkBoost, NavDarkBoost.IsChecked == true);
        SetPanelVisible(PanelDisplay, NavDisplay.IsChecked == true);
        SetPanelVisible(PanelAbout, NavAbout.IsChecked == true);
        SetPanelVisible(PanelSettings, NavSettings.IsChecked == true);
    }

    private void DonateCopy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string address })
            return;
        try
        {
            System.Windows.Clipboard.SetText(address);
            DonateStatusText.Text = "Address copied.";
        }
        catch
        {
            DonateStatusText.Text = "Could not access the clipboard. Select the address and press Ctrl+C.";
        }
    }

    /// <summary>
    /// Deliberately not named Show: Window already has an instance Show(), and a
    /// same-named static helper invites a very confusing overload resolution bug.
    /// </summary>
    private static void SetPanelVisible(UIElement panel, bool visible) =>
        panel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    // --------------------------------------------------------------- About --

    private void OnRequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        TrustService.OpenUrl(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private void RunSelfTest_Click(object sender, RoutedEventArgs e)
    {
        SelfTestBox.Text = "Running… the screen will flicker briefly.";
        Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Render);

        try
        {
            SelfTestBox.Text = SelfTest.Run(_engine, _settings);
        }
        catch (Exception ex)
        {
            SelfTestBox.Text = "Self-test failed: " + ex.Message;
        }
    }

    // ---------------------------------------------------------------- Tray --

    private void SetupTray()
    {
        _tray = new Forms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "Color Optimizer",
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Color Optimizer", null, (_, _) => ShowMainWindow());
        menu.Items.Add(new Forms.ToolStripSeparator());

        var effectItem = new Forms.ToolStripMenuItem("Effect enabled")
        {
            Checked = _settings.EffectEnabled,
            CheckOnClick = true
        };
        effectItem.CheckedChanged += EffectItem_CheckedChanged;
        menu.Items.Add(effectItem);

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => QuitApplication());

        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowMainWindow();
    }

    private void EffectItem_CheckedChanged(object? sender, EventArgs e)
    {
        if (sender is not Forms.ToolStripMenuItem item)
            return;

        _settings.EffectEnabled = item.Checked;
        _settingsService.Save(_settings);

        if (_magInitialized)
            _engine.ApplySettings(_settings);

        UpdateEffectStatus();
    }

    private void UpdateEffectStatus()
    {
        if (!_magInitialized)
        {
            EffectStatusText.Text = "Effect: unavailable";
            EffectStatusDot.Fill = (Brush)FindResource("BadBrush");
            return;
        }

        if (!_settings.EffectEnabled)
        {
            EffectStatusText.Text = "Effect: OFF";
            EffectStatusDot.Fill = (Brush)FindResource("BadBrush");
            return;
        }

        // Saying "ON" while the driver refuses the matrix is the worst possible
        // status: the user moves the slider, nothing happens, and the app claims
        // everything is fine. Report what actually happened.
        if (_engine.HasApplied && !_engine.LastApplySucceeded)
        {
            int code = _engine.LastApplyError;

            EffectStatusText.Text = code == 87
                ? "Effect: not applied - Win32 87 - the desktop has no active composition"
                : $"Effect: not applied - Win32 {code}";

            EffectStatusDot.Fill = (Brush)FindResource("BadBrush");
            return;
        }

        EffectStatusText.Text = _engine.HasApplied ? "Effect: ON" : "Effect: ready";
        EffectStatusDot.Fill = (Brush)FindResource("GoodBrush");
    }

    // --------------------------------------------------------- Window chrome --

    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        try
        {
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                return;
            }

            DragMove();
        }
        catch
        {
            // DragMove throws if the button is already released.
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    // The X closes the product, not just the window: no tray zombie.
    private void Close_Click(object sender, RoutedEventArgs e) => QuitApplication();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    internal void ShowMainWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void Quit_Click(object sender, RoutedEventArgs e) => QuitApplication();

    private void QuitApplication()
    {
        _allowClose = true;

        _fullscreenTimer?.Stop();
        _effectWatchdog?.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _gameWatcher?.Dispose();
        _darkBoost?.Dispose();
        _crosshairHotkey?.Dispose();

        try
        {
            _crosshair?.Close();
        }
        catch
        {
            // Already gone.
        }

        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }

        System.Windows.Application.Current.Shutdown();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            _tray?.ShowBalloonTip(2000, "Color Optimizer", "Color Optimizer keeps running in the tray. Right-click the icon to quit.", Forms.ToolTipIcon.Info);
        }

        base.OnClosing(e);
    }

    // --------------------------------------------------------------- Looks ---

    private void InitializePresets()
    {
        _presetService = new PresetService(_settings, _settingsService);
        _presetService.Changed += (_, _) => RefreshPresetUi();

        RefreshPresetUi();

        _gameWatcher = new GameWatcher();
        _gameWatcher.GameStarted += (_, name) => Dispatcher.BeginInvoke(new Action(() => OnGameStarted(name)));
        _gameWatcher.GameExited += (_, name) => Dispatcher.BeginInvoke(new Action(() => OnGameExited(name)));
        _gameWatcher.SetWatchList(_presetService.WatchedProcesses);
        _gameWatcher.Start();
    }

    private void RefreshPresetUi()
    {
        if (_presetService == null)
            return;

        var previous = BindPresetCombo.SelectedItem as LookPreset;

        BindPresetCombo.ItemsSource = null;
        BindPresetCombo.ItemsSource = _presetService.Presets;

        var keep = previous == null ? null : _presetService.FindById(previous.Id);
        BindPresetCombo.SelectedItem = keep ?? (_presetService.Presets.Count > 0 ? _presetService.Presets[0] : null);

        PresetsListNode.Children.Clear();
        foreach (var preset in _presetService.Presets)
            PresetsListNode.Children.Add(BuildPresetRow(preset));
    }

    private UIElement BuildPresetRow(LookPreset preset)
    {
        var border = new Border
        {
            Background = (Brush)FindResource("SurfaceAltBrush"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = preset.Name,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White
        });

        text.Children.Add(new TextBlock
        {
            Text = $"S {preset.Saturation}%  ·  V {preset.Vibrance}  ·  H {preset.Hue:0}°  ·  C {preset.Contrast:0}%  ·  G {preset.Gamma:0.00}",
            FontSize = 12,
            Foreground = (Brush)FindResource("MutedBrush"),
            Margin = new Thickness(0, 3, 0, 0)
        });

        if (preset.Processes.Count > 0)
        {
            text.Children.Add(new TextBlock
            {
                Text = "Auto-activates for: " + string.Join(", ", preset.Processes),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("GoodBrush"),
                Margin = new Thickness(0, 3, 0, 0)
            });
        }

        Grid.SetColumn(text, 0);
        grid.Children.Add(text);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        actions.Children.Add(MakeRowButton("Activate", preset.Id, ActivateLook_Click));
        actions.Children.Add(MakeRowButton("Copy code", preset.Id, CopyLookCode_Click));
        actions.Children.Add(MakeRowButton("Duplicate", preset.Id, DuplicateLook_Click));

        if (!preset.BuiltIn)
            actions.Children.Add(MakeRowButton("Delete", preset.Id, DeleteLook_Click));

        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        border.Child = grid;
        return border;
    }

    private Button MakeRowButton(string content, string presetId, RoutedEventHandler handler)
    {
        var button = new Button
        {
            Content = content,
            Style = (Style)FindResource("GhostButton"),
            Tag = presetId,
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(10, 6, 10, 6),
            FontSize = 12.5
        };

        button.Click += handler;
        return button;
    }

    private LookPreset? ResolvePreset(object sender)
    {
        if (sender is Button { Tag: string id } && _presetService != null)
            return _presetService.FindById(id);

        return null;
    }

    private void CreatePreset_Click(object sender, RoutedEventArgs e)
    {
        if (_presetService == null)
            return;

        var preset = _presetService.Create(NewPresetName.Text);
        NewPresetName.Text = string.Empty;

        _settings.ActivePresetId = preset.Id;
        _settingsService.Save(_settings);

        SetStatus(PresetCreateStatus, $"Saved \"{preset.Name}\".", true);
    }

    private void ActivateLook_Click(object sender, RoutedEventArgs e)
    {
        var preset = ResolvePreset(sender);
        if (preset == null)
            return;

        ApplyLook(preset, markActive: true);
        SetStatus(PresetCreateStatus, $"\"{preset.Name}\" is now active.", true);
    }

    private void CopyLookCode_Click(object sender, RoutedEventArgs e)
    {
        var preset = ResolvePreset(sender);
        if (preset == null)
            return;

        try
        {
            var code = ShareCodeService.Create(preset);
            Clipboard.SetText(code);
            SetStatus(PresetCreateStatus, $"Share code copied ({code.Length} characters).", true);
        }
        catch (Exception ex)
        {
            SetStatus(PresetCreateStatus, "Could not copy the code: " + ex.Message, false);
        }
    }

    private void DuplicateLook_Click(object sender, RoutedEventArgs e)
    {
        var preset = ResolvePreset(sender);
        if (preset == null || _presetService == null)
            return;

        var copy = _presetService.Duplicate(preset);
        SetStatus(PresetCreateStatus, $"Created \"{copy.Name}\".", true);
    }

    private void DeleteLook_Click(object sender, RoutedEventArgs e)
    {
        var preset = ResolvePreset(sender);
        if (preset == null || _presetService == null)
            return;

        if (_presetService.Delete(preset, out var error))
            SetStatus(PresetCreateStatus, $"Deleted \"{preset.Name}\".", true);
        else
            SetStatus(PresetCreateStatus, error ?? "Could not delete that look.", false);
    }

    private void BindProcess_Click(object sender, RoutedEventArgs e)
    {
        if (_presetService == null)
            return;

        if (BindPresetCombo.SelectedItem is not LookPreset preset)
        {
            SetStatus(BindStatusText, "Choose a look first.", false);
            return;
        }

        var name = AppSettings.NormaliseProcessName(BindProcessBox.Text);
        if (string.IsNullOrWhiteSpace(name))
        {
            SetStatus(BindStatusText, "Type a process name, for example RustClient.exe.", false);
            return;
        }

        _presetService.AssignProcess(preset, name);

        // New bindings must reach the watcher immediately, otherwise the user
        // has to restart the app before a game is recognised.
        _gameWatcher?.SetWatchList(_presetService.WatchedProcesses);

        BindProcessBox.Text = string.Empty;
        SetStatus(BindStatusText, $"\"{preset.Name}\" now activates for {name}.", true);
    }

    private void UnbindProcess_Click(object sender, RoutedEventArgs e)
    {
        if (_presetService == null)
            return;

        if (BindPresetCombo.SelectedItem is not LookPreset preset)
        {
            SetStatus(BindStatusText, "Choose a look first.", false);
            return;
        }

        var name = AppSettings.NormaliseProcessName(BindProcessBox.Text);
        if (string.IsNullOrWhiteSpace(name))
        {
            SetStatus(BindStatusText, "Type the process name to unbind.", false);
            return;
        }

        if (_presetService.UnassignProcess(preset, name))
            SetStatus(BindStatusText, $"{name} no longer activates \"{preset.Name}\".", true);
        else
            SetStatus(BindStatusText, $"{name} was not bound to \"{preset.Name}\".", false);

        _gameWatcher?.SetWatchList(_presetService.WatchedProcesses);
    }

    /// <summary>
    /// Writes a look onto every control in one quiet batch, then applies once.
    /// Applying per-slider would mean up to five full-screen matrix writes and
    /// five settings saves for a single activation — visible as a flicker.
    /// </summary>
    private void ApplyLook(LookPreset preset, bool markActive)
    {
        _suppressSliderApply = true;
        try
        {
            SaturationSlider.Value = preset.Saturation;
            HueSlider.Value = preset.Hue;
            ContrastSlider.Value = preset.Contrast;
            GammaSlider.Value = preset.Gamma;

            _settings.Vibrance = preset.Vibrance;
            VibranceSlider.Value = _vibranceIsNvidia ? preset.Vibrance : preset.Vibrance / 100.0 * 200.0;
        }
        finally
        {
            _suppressSliderApply = false;
        }

        UpdateSaturationLabel();
        UpdateVibranceLabel();
        UpdateFineTuneLabels();

        _settings.ActivePresetId = markActive ? preset.Id : null;

        ApplyColorSettings();
    }

    // ------------------------------------------------------------ Activator ---

    private void OnGameStarted(string processName)
    {
        if (_presetService == null || string.IsNullOrWhiteSpace(processName))
            return;

        // One game at a time: a second launcher must not overwrite the snapshot.
        if (_activeGameProcess != null)
            return;

        var preset = _presetService.FindByProcess(processName);
        if (preset == null)
            return;

        _preGameSnapshot = _settings.CaptureAs("(before game)");
        _activeGameProcess = processName;

        ApplyLook(preset, markActive: true);

        SetStatus(PresetCreateStatus, $"{processName} started — switched to \"{preset.Name}\".", true);
        UpdateEffectStatus();
    }

    private void OnGameExited(string processName)
    {
        if (_activeGameProcess == null)
            return;

        if (!string.Equals(_activeGameProcess, processName, StringComparison.OrdinalIgnoreCase))
            return;

        _activeGameProcess = null;

        if (_preGameSnapshot != null && _settings.RestoreAfterGame)
        {
            ApplyLook(_preGameSnapshot, markActive: false);
            SetStatus(PresetCreateStatus, $"{processName} closed — previous settings restored.", true);
        }

        _preGameSnapshot = null;
        UpdateEffectStatus();
    }

    private static Color ParseColorOrDefault(string? text, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
            return fallback;

        try
        {
            return (Color)ColorConverter.ConvertFromString(text);
        }
        catch
        {
            return fallback;
        }
    }
    // ------------------------------------------------------ Sidebar settings --

    /// <summary>Sidebar entries the user can switch off, in display order.</summary>
    private static readonly (string Key, string Label)[] Sections =
    {
        ("Color", "Color"),
        ("Looks", "Looks"),
        ("Library", "Library"),
        ("Crosshair", "Crosshair"),
        ("DarkBoost", "Dark Boost"),
        ("Display", "Display"),
        ("About", "About")
    };

    private void InitializeSidebarSettings()
    {
        if (SectionsListNode == null)
            return;

        SectionsListNode.Children.Clear();

        foreach (var (key, label) in Sections)
        {
            var box = new CheckBox
            {
                Content = label,
                Tag = key,
                IsChecked = !_settings.HiddenSections.Contains(key),
                Margin = new Thickness(0, 4, 0, 4),
                FontSize = 13.5,
                Foreground = (Brush)FindResource("TextBrush")
            };

            box.Checked += SectionToggled;
            box.Unchecked += SectionToggled;
            SectionsListNode.Children.Add(box);
        }

        ApplySidebarVisibility();
        SectionsStatusText.Text = "Checked sections are visible on the left.";
    }

    private void SectionToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string key } box)
            return;

        bool visible = box.IsChecked == true;

        if (visible)
            _settings.HiddenSections.Remove(key);
        else if (!_settings.HiddenSections.Contains(key))
            _settings.HiddenSections.Add(key);

        _settingsService.Save(_settings);
        ApplySidebarVisibility();
    }

    private void ApplySidebarVisibility()
    {
        foreach (var (key, _) in Sections)
        {
            var nav = NavFor(key);
            if (nav == null)
                continue;

            nav.Visibility = _settings.HiddenSections.Contains(key) ? Visibility.Collapsed : Visibility.Visible;
        }

        // Never leave the user on a section that just disappeared.
        if (NavColor.IsChecked != true && NavColor.Visibility != Visibility.Visible && NavSettings.IsChecked != true)
            NavColor.IsChecked = true;
    }

    private RadioButton? NavFor(string key) => key switch
    {
        "Color" => NavColor,
        "Looks" => NavPresets,
        "Library" => NavLibrary,
        "Crosshair" => NavCrosshair,
        "DarkBoost" => NavDarkBoost,
        "Display" => NavDisplay,
        "About" => NavAbout,
        _ => null
    };
    // ------------------------------------------------------- low memory mode --

    private bool _lowMemory;

    private void Window_StateChanged(object sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
            EnterLowMemoryMode();
        else
            ExitLowMemoryMode();
    }

    /// <summary>
    /// Minimised is the state a background tool spends most of its life in, so it
    /// should cost the least. The colour layer keeps being watched - at a slower
    /// rate - because pausing it would break the product's only job.
    /// </summary>
    private void EnterLowMemoryMode()
    {
        if (_lowMemory)
            return;

        _lowMemory = true;

        try
        {
            if (_effectWatchdog != null)
                _effectWatchdog.Interval = TimeSpan.FromSeconds(15);

            if (_fullscreenTimer != null)
                _fullscreenTimer.Interval = TimeSpan.FromSeconds(5);

            _darkBoost?.SetIdle(true);

            // 40x40 game icons are the largest thing this window caches.
            IconCache.Clear();
        }
        catch
        {
            // Bookkeeping must not fail a minimise.
        }

        // Give the pages back to Windows. Without this the working set stays at
        // whatever it reached while the window was visible. The pseudo-handle is
        // used because Process.Handle needs PROCESS_SET_QUOTA, which locked-down
        // sessions refuse.
        try
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();

            var self = NativeMethods.GetCurrentProcess();
            NativeMethods.EmptyWorkingSet(self);
            NativeMethods.SetProcessWorkingSetSize(self, new IntPtr(-1), new IntPtr(-1));
        }
        catch
        {
            // Not fatal.
        }
    }

    private void ExitLowMemoryMode()
    {
        if (!_lowMemory)
            return;

        _lowMemory = false;

        try
        {
            if (_effectWatchdog != null)
                _effectWatchdog.Interval = TimeSpan.FromSeconds(3);

            if (_fullscreenTimer != null)
                _fullscreenTimer.Interval = TimeSpan.FromSeconds(1);

            _darkBoost?.SetIdle(false);

            // Icons were dropped; rebuild the visible list so it is not iconless.
            RefreshGamesUi();
        }
        catch
        {
            // Not fatal.
        }
    }
    // ------------------------------------------------------- small handlers --

    /// <summary>Collapses the "Your looks" list in the Looks tab.</summary>
    private void ToggleLooks_Click(object sender, RoutedEventArgs e)
    {
        bool hide = PresetsListNode.Visibility == Visibility.Visible;
        PresetsListNode.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        ToggleLooksButton.Content = hide ? "Show" : "Hide";
    }

    /// <summary>
    /// Keeps the dark boost applied without holding a key. Turning it on also
    /// switches Dark Boost itself on, because an "always on" boost that is not
    /// enabled would silently do nothing.
    /// </summary>
    private void DarkBoostAlwaysOn_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady)
            return;

        bool alwaysOn = DarkBoostAlwaysOn.IsChecked == true;
        _settings.DarkBoost.AlwaysOn = alwaysOn;
        _settingsService.Save(_settings);

        if (alwaysOn && _settings.DarkBoost.Enabled != true)
            DarkBoostEnable.IsChecked = true;

        _darkBoost?.Configure(_settings.DarkBoost.Enabled, _settings.DarkBoost, () => _settings.Gamma);
        UpdateDarkBoostStatus();
    }

    /// <summary>
    /// Applies a stretched mode whose width is derived from the current height and
    /// the chosen aspect ratio, so each level is visibly wider than the last.
    /// </summary>
    private void StretchLevel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string ratio })
            return;

        var parts = ratio.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out int rw) || !int.TryParse(parts[1], out int rh) || rh == 0)
            return;

        var before = _displayService.GetCurrent();
        if (before.Height <= 0)
        {
            SetStatus(DisplayStatusText, "The current display mode could not be read.", false);
            return;
        }

        int width = (int)Math.Round(before.Height * (double)rw / rh);
        if (width % 2 != 0)
            width++;

        var result = _displayService.Apply(width, before.Height, before.RefreshRate, stretched: true);

        if (result.Success)
        {
            _settings.LastWidth = width;
            _settings.LastHeight = before.Height;
            _settings.LastRefreshRate = before.RefreshRate;
            _settingsService.Save(_settings);

            SetStatus(DisplayStatusText, $"Stretched {width} x {before.Height} ({ratio}) applied.", true);
        }
        else
        {
            _displayService.Apply(before.Width, before.Height, before.RefreshRate, false);
            SetStatus(DisplayStatusText,
                result.Message ?? $"The driver rejected {width} x {before.Height}. That resolution does not exist for this display.",
                false);
        }
    }
    // ---------------------------------------------------- Stretch presets ----

    /// <summary>
    /// Candidate 4:3 modes. Only the ones this display actually accepts are
    /// shown — offering a resolution that the driver refuses would just produce an
    /// error after a black flash.
    /// </summary>
    private static readonly (int Width, int Height)[] StretchPresets =
    {
        (1024, 768),
        (1280, 960),
        (1440, 1080),
        (1600, 1200),
        (1920, 1440)
    };

    private void BuildStretchPresets()
    {
        if (StretchPresetsPanel == null)
            return;

        StretchPresetsPanel.Children.Clear();

        var shown = new List<Button>();

        foreach (var (width, height) in StretchPresets)
        {
            bool supported;

            try
            {
                // A CDS_TEST pass: asks the driver without switching the display.
                supported = _displayService.IsSupported(width, height, 0, stretched: true);
            }
            catch
            {
                supported = false;
            }

            if (!supported)
                continue;

            var button = new Button
            {
                Content = $"{width} × {height}",
                Style = (Style)FindResource("GhostButton"),
                Tag = $"{width}x{height}",
                Padding = new Thickness(12, 7, 12, 7),
                FontSize = 12.5,
                Margin = new Thickness(0, 0, 8, 8)
            };

            button.Click += StretchPreset_Click;
            shown.Add(button);
        }

        if (shown.Count == 0)
        {
            StretchPresetsPanel.Children.Add(new TextBlock
            {
                Text = "This display reports no supported 4:3 mode with stretched scaling. " +
                       "Nothing is listed rather than offering modes your driver would refuse.",
                Style = (Style)FindResource("HintText"),
                MaxWidth = 520
            });

            return;
        }

        var wrap = new WrapPanel();
        foreach (var button in shown)
            wrap.Children.Add(button);

        StretchPresetsPanel.Children.Add(wrap);
    }

    /// <summary>Applies one of the listed 4:3 resolutions with stretched scaling.</summary>
    private void StretchPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
            return;

        var size = tag.Split('x');
        if (size.Length != 2
            || !int.TryParse(size[0], out int width)
            || !int.TryParse(size[1], out int height))
        {
            return;
        }

        var before = _displayService.GetCurrent();
        var result = _displayService.Apply(width, height, 0, stretched: true);

        if (result.Success)
        {
            _settings.LastWidth = width;
            _settings.LastHeight = height;
            _settingsService.Save(_settings);

            SetStatus(DisplayStatusText, $"Stretched {width} × {height} applied.", true);
        }
        else
        {
            if (before.Width > 0)
                _displayService.Apply(before.Width, before.Height, before.RefreshRate, false);

            SetStatus(DisplayStatusText,
                result.Message ?? $"{width} × {height} was refused by the driver.", false);
        }
    }
    // ---------------------------------------------------------- Your games ---

    private List<InstalledGame> _games = new();

    /// <summary>
    /// Scans for installed games in the background. A Steam library on a slow
    /// drive can take a second or two, and blocking the UI thread on start-up
    /// for that would be felt immediately.
    /// </summary>
    private void InitializeGames()
    {
        if (GamesStatusText != null)
            GamesStatusText.Text = "Scanning installed games…";

        Task.Run(() => GameScanner.Scan())
            .ContinueWith(task =>
            {
                var games = task.IsFaulted ? new List<InstalledGame>() : task.Result;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _games = games;
                    RefreshGamesUi();
                }));
            });
    }

    private void RescanGames_Click(object sender, RoutedEventArgs e) => InitializeGames();

    private void RefreshGamesUi()
    {
        if (GamesListNode == null)
            return;

        GamesListNode.Children.Clear();

        if (_games.Count == 0)
        {
            GamesStatusText.Text =
                "No installed games were detected. You can still bind a look to a process name under Looks → Bind a look to a game.";
            return;
        }

        foreach (var game in _games)
            GamesListNode.Children.Add(BuildGameRow(game));

        int bound = _games.Count(g => _settings.PresetForProcess(g.ExecutableName) != null);
        GamesStatusText.Text = $"{_games.Count} game(s) found · {bound} with a saved look.";
    }

    private UIElement BuildGameRow(InstalledGame game)
    {
        var preset = _settings.PresetForProcess(game.ExecutableName);
        bool selected = string.Equals(_selectedGameExe, game.ExecutableName, StringComparison.OrdinalIgnoreCase);

        var border = new Border
        {
            Background = (Brush)FindResource(selected ? "AccentSoftBrush" : "SurfaceAltBrush"),
            BorderBrush = (Brush)FindResource(selected ? "AccentBrush" : "SurfaceAltBrush"),
            BorderThickness = new Thickness(selected ? 1 : 0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // The game's own icon, straight out of its executable.
        var icon = new Image
        {
            Width = 40,
            Height = 40,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Source = LoadGameIcon(game.ExecutablePath)
        };

        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var text = new StackPanel();

        text.Children.Add(new TextBlock
        {
            Text = game.Name,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White
        });

        text.Children.Add(new TextBlock
        {
            Text = $"{game.ExecutableName}  ·  {game.Source}",
            FontSize = 11.5,
            Foreground = (Brush)FindResource("MutedBrush"),
            Margin = new Thickness(0, 3, 0, 0)
        });

        text.Children.Add(new TextBlock
        {
            Text = preset == null ? "No look saved" : $"Look: {preset.Name}",
            FontSize = 12,
            Foreground = (Brush)FindResource(preset == null ? "MutedBrush" : "GoodBrush"),
            Margin = new Thickness(0, 3, 0, 0)
        });

        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        // Actions only on the selected row, so the list stays quiet.
        if (selected)
        {
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (preset != null)
            {
                actions.Children.Add(MakeIconButton(ApplyIconData, "Apply this look to the screen now",
                    game.ExecutableName, ApplyGameLook_Click, "GoodBrush", "Apply", filled: true));
            }

            actions.Children.Add(MakeIconButton(SaveIconData, preset == null ? "Save current look for this game" : "Update this game's look",
                game.ExecutableName, SaveGameLook_Click, "AccentBrush", preset == null ? "Save" : "Update"));

            if (preset != null)
            {
                actions.Children.Add(MakeIconButton(RemoveIconData, "Remove this game's look",
                    game.ExecutableName, RemoveGameLook_Click, "MutedBrush", "Remove"));
            }

            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);
        }

        border.Child = grid;

        // A real Button, not a clickable Border: the row must be reachable with
        // the keyboard and invokable through UI Automation, and a Border is
        // neither.
        var row = new Button
        {
            Content = border,
            Tag = game.ExecutableName,
            Style = (Style)FindResource("GhostButton"),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = System.Windows.Input.Cursors.Hand,
            Margin = new Thickness(0, 0, 0, 2)
        };

        System.Windows.Automation.AutomationProperties.SetName(row, game.Name);
        row.Click += SelectGame_Click;

        return row;
    }

    /// <summary>14x14 floppy disk outline.</summary>
    private const string SaveIconData =
        "M1,1 L10,1 L13,4 L13,13 L1,13 Z M3,1 L3,5 L9,5 L9,1 M3,8 L11,8 L11,12 L3,12 Z";

    /// <summary>14x14 play triangle, used for "apply this look now".</summary>
    private const string ApplyIconData = "M4,2 L13,8 L4,14 Z";

    /// <summary>14x14 cross.</summary>
    private const string RemoveIconData = "M3,3 L11,11 M11,3 L3,11";

    private Button MakeIconButton(string pathData, string tooltip, string tag, RoutedEventHandler handler, string strokeKey, string label, bool filled = false)
    {
        var icon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(pathData),
            Stroke = filled ? null : (Brush)FindResource(strokeKey),
            StrokeThickness = filled ? 0 : 1.6,
            Fill = filled ? (Brush)FindResource(strokeKey) : Brushes.Transparent,
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform
        };

        // Icon only; the tooltip and automation name carry the meaning.
        var button = new Button
        {
            Content = icon,
            Style = (Style)FindResource("GhostButton"),
            Tag = tag,
            Padding = new Thickness(9, 7, 9, 7),
            Margin = new Thickness(6, 0, 0, 0),
            ToolTip = tooltip
        };

        System.Windows.Automation.AutomationProperties.SetName(button, tooltip);
        button.Click += handler;
        return button;
    }

    private static ImageSource? LoadGameIcon(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            return null;

        lock (IconCache)
        {
            if (IconCache.TryGetValue(executablePath!, out var cached))
                return cached;
        }

        ImageSource? source = null;

        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(executablePath!);

            if (icon != null)
            {
                source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                    icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
            }
        }
        catch
        {
            // A missing or unusual icon is not worth an error.
        }

        lock (IconCache)
            IconCache[executablePath!] = source;

        return source;
    }

    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    private string? _selectedGameExe;

    private void SelectGame_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string exe })
            return;

        _selectedGameExe = string.Equals(_selectedGameExe, exe, StringComparison.OrdinalIgnoreCase) ? null : exe;
        RefreshGamesUi();

        if (GamesStatusText != null && _selectedGameExe != null)
            GamesStatusText.Text = "Selected. Use the save icon to store the current look for this game.";
    }

    private InstalledGame? ResolveGame(object sender)
    {
        if (sender is Button { Tag: string exe })
            return _games.FirstOrDefault(g => string.Equals(g.ExecutableName, exe, StringComparison.OrdinalIgnoreCase));

        return null;
    }

    /// <summary>
    /// Stores the current colour settings as the look for this game and binds it,
    /// so the watcher activates it while the game runs and restores the previous
    /// look afterwards.
    /// </summary>
    /// <summary>
    /// Applies a game's saved look right now, without starting the game. The
    /// presets tab has the same action; here it sits where the game is.
    /// </summary>
    private void ApplyGameLook_Click(object sender, RoutedEventArgs e)
    {
        // The action buttons sit inside the row, and the row is a Button itself.
        // Without this the click would bubble up and also toggle the selection.
        e.Handled = true;

        if (sender is not FrameworkElement { Tag: string exe })
            return;

        var preset = _settings.PresetForProcess(exe);

        if (preset == null)
        {
            if (GamesStatusText != null)
                GamesStatusText.Text = "No look is saved for this game yet - use the save icon first.";

            return;
        }

        ApplyLook(preset, markActive: true);

        if (GamesStatusText != null)
        {
            GamesStatusText.Text = string.Equals(_settings.ActivePresetId, preset.Id, StringComparison.Ordinal)
                ? $"Applied \"{preset.Name}\"."
                : $"Applied \"{preset.Name}\".";
        }
    }
    private void SaveGameLook_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;

        if (ResolveGame(sender) is not InstalledGame game || _presetService == null)
            return;

        var existing = _settings.PresetForProcess(game.ExecutableName);
        LookPreset preset;

        if (existing != null && !existing.BuiltIn)
        {
            existing.Saturation = _settings.SaturationPercent;
            existing.Vibrance = _settings.Vibrance;
            existing.Hue = _settings.Hue;
            existing.Contrast = _settings.Contrast;
            existing.Gamma = _settings.Gamma;
            preset = existing;
        }
        else
        {
            preset = _presetService.Create(game.Name);
        }

        _presetService.AssignProcess(preset, game.ExecutableName);

        _settings.ActivePresetId = preset.Id;
        _settingsService.SaveNow(_settings);
        _gameWatcher?.SetWatchList(_presetService.WatchedProcesses);

        RefreshGamesUi();
        RefreshPresetUi();

        SetStatus(GamesStatusText, $"\"{preset.Name}\" saved for {game.Name} ({game.ExecutableName}).", true);
    }

    private void RemoveGameLook_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;

        if (ResolveGame(sender) is not InstalledGame game || _presetService == null)
            return;

        var existing = _settings.PresetForProcess(game.ExecutableName);
        if (existing == null)
            return;

        _presetService.UnassignProcess(existing, game.ExecutableName);
        _gameWatcher?.SetWatchList(_presetService.WatchedProcesses);

        RefreshGamesUi();
        RefreshPresetUi();

        SetStatus(GamesStatusText, $"Look removed from {game.Name}.", true);
    }
    // ------------------------------------------------------------ Crosshair ---

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // The HWND exists from here on, so RegisterHotKey can be called.
        RegisterCrosshairHotkey();
    }

    /// <summary>(Re)binds the crosshair toggle key from the current setting.</summary>
    private void RegisterCrosshairHotkey()
    {
        _crosshairHotkey?.Dispose();
        _crosshairHotkey = null;

        int virtualKey = VirtualKeys.FromName(_settings.Crosshair.Hotkey);
        if (virtualKey == 0)
        {
            CrosshairStatusText.Text += " No hotkey bound.";
            return;
        }

        var hotkey = new GlobalHotkey(this, 0x5748, virtualKey);
        hotkey.Pressed += (_, _) => CrosshairEnable.IsChecked = CrosshairEnable.IsChecked != true;

        _crosshairHotkey = hotkey;

        if (!hotkey.IsRegistered)
        {
            CrosshairStatusText.Text =
                $"The hotkey {VirtualKeys.ToDisplay(_settings.Crosshair.Hotkey)} is already used by another app. " +
                "Use the switch above instead.";
        }
    }

    private void InitializeCrosshair()
    {
        CrosshairStyleCombo.ItemsSource = new[] { "Dot", "Cross", "Circle", "T", "Picture" };
        CrosshairHotkeyCombo.ItemsSource = new[] { "None", "F6", "F7", "F8", "F9", "F10", "F11", "F12" };

        var crosshair = _settings.Crosshair;

        // Suppress handlers while the controls are populated: otherwise every
        // assignment would save the file and rebuild the overlay on start-up.
        _uiReady = false;
        try
        {
            CrosshairEnable.IsChecked = crosshair.Enabled;
            CrosshairStyleCombo.SelectedItem = crosshair.Style;
            CrosshairSizeSlider.Value = crosshair.Size;
            CrosshairOpacitySlider.Value = crosshair.Opacity;
            CrosshairColorBox.Text = crosshair.Color;
            CrosshairOutline.IsChecked = crosshair.Outline;
            CrosshairOffsetXSlider.Value = crosshair.OffsetX;
            CrosshairOffsetYSlider.Value = crosshair.OffsetY;
            CrosshairHotkeyCombo.SelectedItem = crosshair.Hotkey;
        }
        finally
        {
            _uiReady = true;
        }

        CrosshairPictureText.Text = string.IsNullOrWhiteSpace(crosshair.PicturePath)
            ? "No file selected."
            : crosshair.PicturePath!;

        UpdateCrosshairLabels();
        ApplyCrosshair();
    }

    private void CrosshairToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady)
            return;

        _settings.Crosshair.Enabled = CrosshairEnable.IsChecked == true;
        _settings.Crosshair.Outline = CrosshairOutline.IsChecked == true;

        SaveAndApplyCrosshair();
    }

    private void CrosshairSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady)
            return;

        _settings.Crosshair.Size = (int)Math.Round(CrosshairSizeSlider.Value);
        _settings.Crosshair.Opacity = (int)Math.Round(CrosshairOpacitySlider.Value);
        _settings.Crosshair.OffsetX = (int)Math.Round(CrosshairOffsetXSlider.Value);
        _settings.Crosshair.OffsetY = (int)Math.Round(CrosshairOffsetYSlider.Value);

        UpdateCrosshairLabels();
        SaveAndApplyCrosshair();
    }

    private void CrosshairColor_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_uiReady)
            return;

        var text = CrosshairColorBox.Text?.Trim();
        if (string.IsNullOrEmpty(text))
            return;

        _settings.Crosshair.Color = text;
        CrosshairColorSwatch.Background = new SolidColorBrush(ParseColorOrDefault(text, Colors.Lime));

        SaveAndApplyCrosshair();
    }

    private void CrosshairStyle_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady)
            return;

        if (CrosshairStyleCombo.SelectedItem is string style)
        {
            _settings.Crosshair.Style = style;
            SaveAndApplyCrosshair();
        }
    }

    private void CrosshairHotkey_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady)
            return;

        if (CrosshairHotkeyCombo.SelectedItem is string hotkey)
        {
            _settings.Crosshair.Hotkey = hotkey;
            _settingsService.Save(_settings);
            RegisterCrosshairHotkey();
        }
    }

    private void CrosshairBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a crosshair image",
            Filter = "PNG image (*.png)|*.png|Image files (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        _settings.Crosshair.PicturePath = dialog.FileName;
        _settings.Crosshair.Style = "Picture";
        CrosshairStyleCombo.SelectedItem = "Picture";
        CrosshairPictureText.Text = dialog.FileName;

        SaveAndApplyCrosshair();
    }

    private void UpdateCrosshairLabels()
    {
        CrosshairSizeText.Text = $"{CrosshairSizeSlider.Value:0} px";
        CrosshairOpacityText.Text = $"{CrosshairOpacitySlider.Value:0}%";
        CrosshairOffsetXText.Text = CrosshairOffsetXSlider.Value.ToString("0");
        CrosshairOffsetYText.Text = CrosshairOffsetYSlider.Value.ToString("0");
    }

    private void SaveAndApplyCrosshair()
    {
        _settings.Crosshair.EnsureValid();
        _settingsService.Save(_settings);
        ApplyCrosshair();
    }

    private void ApplyCrosshair()
    {
        try
        {
            if (_crosshair == null)
            {
                _crosshair = new CrosshairWindow();
                _crosshair.Closed += (_, _) => _crosshair = null;
            }

            if (_settings.Crosshair.Enabled)
            {
                if (!_crosshair.IsVisible)
                    _crosshair.Show();

                _crosshair.Apply(_settings.Crosshair);

                CrosshairStatusText.Text = "On. Exclusive fullscreen cannot be covered — use Borderless.";
            }
            else
            {
                if (_crosshair.IsVisible)
                    _crosshair.Hide();

                CrosshairStatusText.Text = "Off.";
            }
        }
        catch (Exception ex)
        {
            CrosshairStatusText.Text = "Overlay unavailable: " + ex.Message;
        }
    }

    // ----------------------------------------------------------- Dark Boost ---

    private void InitializeDarkBoost()
    {
        DarkBoostTintCombo.ItemsSource = new[] { "Green", "Clean", "Amber", "Cyan", "White" };
        DarkBoostHotkeyCombo.ItemsSource = VirtualKeys.Names;

        var boost = _settings.DarkBoost;

        // Without this the persisted "enabled" state would pop the ban-risk
        // warning as a modal dialog during start-up, before the user sees the app.
        _uiReady = false;
        try
        {
            DarkBoostEnable.IsChecked = boost.Enabled;
            DarkBoostStrengthSlider.Value = boost.Strength;
            DarkBoostTintCombo.SelectedItem = boost.Tint;
            DarkBoostHotkeyCombo.SelectedItem = boost.Hotkey;
            DarkBoostAlwaysOn.IsChecked = boost.AlwaysOn;
            DarkBoostBlackLevelSlider.Value = boost.BlackLevel;
            DarkBoostSaturationOnTop.IsChecked = boost.SaturationOnTop;
        }
        finally
        {
            _uiReady = true;
        }

        DarkBoostStrengthText.Text = boost.Strength.ToString();
        DarkBoostBlackLevelText.Text = boost.BlackLevel.ToString("0");

        _darkBoost = new DarkBoostService(_engine);
        _darkBoost.Configure(boost.Enabled, boost, () => _settings.Gamma);
        _darkBoost.Start();

        UpdateDarkBoostStatus();
    }

    private void DarkBoostBlackLevel_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady)
            return;

        int value = (int)Math.Round(DarkBoostBlackLevelSlider.Value);
        _settings.DarkBoost.BlackLevel = value;
        DarkBoostBlackLevelText.Text = value.ToString("0");
        _settingsService.Save(_settings);

        ReapplyBoost();
    }

    private void DarkBoostSaturationOnTop_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady)
            return;

        _settings.DarkBoost.SaturationOnTop = DarkBoostSaturationOnTop.IsChecked == true;
        _settingsService.Save(_settings);

        ReapplyBoost();
    }

    /// <summary>Pushes the current Dark Boost look through the engine again.</summary>
    private void ReapplyBoost()
    {
        _darkBoost?.Configure(_settings.DarkBoost.Enabled, _settings.DarkBoost, () => _settings.Gamma);

        if (_darkBoost?.IsActive == true)
        {
            double gamma = _settings.Gamma * _settings.DarkBoost.GammaBoost();
            _engine.SetBoost(_settings.DarkBoost.GainBoost(), gamma, _settings.DarkBoost.Tint);
        }
        else
        {
            ApplyColorSettingsSoon();
        }
    }
    private void DarkBoostToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady)
            return;

        bool enable = DarkBoostEnable.IsChecked == true;

        if (enable && !_settings.DarkBoost.WarningAccepted && !_darkBoostWarningShown)
        {
            // Feature 11: never throw a modal dialog over a fullscreen game.
            // If something is fullscreen, defer the confirmation to the window.
            if (FullscreenDetector.IsExclusiveFullscreenActive())
            {
                DarkBoostEnable.IsChecked = false;
                DarkBoostStatusText.Text =
                    "Dark Boost needs a one-time ban-risk confirmation. Bring Color Optimizer to the front and enable it here.";
                return;
            }

            var answer = MessageBox.Show(
                this,
                "Dark Boost can get you banned.\n\n" +
                "Some games, Rust included, ban players who see in the dark. It mostly happens " +
                "when another player reports you.\n\n" +
                "Color Optimizer never touches the game. The ban risk is yours.\n\n" +
                "Enable Dark Boost?",
                "Dark Boost — read this first",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            _darkBoostWarningShown = true;

            if (answer != MessageBoxResult.Yes)
            {
                DarkBoostEnable.IsChecked = false;
                return;
            }

            _settings.DarkBoost.WarningAccepted = true;
        }

        _settings.DarkBoost.Enabled = enable;
        _settingsService.Save(_settings);

        _darkBoost?.Configure(enable, _settings.DarkBoost, () => _settings.Gamma);
        UpdateDarkBoostStatus();
    }

    private void DarkBoostSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady)
            return;

        _settings.DarkBoost.Strength = (int)Math.Round(DarkBoostStrengthSlider.Value);
        DarkBoostStrengthText.Text = _settings.DarkBoost.Strength.ToString();
        _settingsService.Save(_settings);

        // Live: moving the slider while the boost is on changes it immediately.
        ReapplyBoost();
    }

    private void DarkBoostTint_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady)
            return;

        if (DarkBoostTintCombo.SelectedItem is string tint)
        {
            _settings.DarkBoost.Tint = tint;
            _settingsService.Save(_settings);
            ReapplyBoost();
        }
    }

    private void DarkBoostHotkey_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady)
            return;

        if (DarkBoostHotkeyCombo.SelectedItem is string hotkey)
        {
            _settings.DarkBoost.Hotkey = hotkey;
            _settingsService.Save(_settings);
            UpdateDarkBoostStatus();
        }
    }

    private void UpdateDarkBoostStatus()
    {
        var boost = _settings.DarkBoost;

        if (!boost.Enabled)
        {
            DarkBoostStatusText.Text = "Off. Nothing is applied while it is disabled.";
            return;
        }

        DarkBoostStatusText.Text = boost.AlwaysOn
            ? "On permanently - no key required."
            : $"Armed. Hold {VirtualKeys.ToDisplay(boost.Hotkey)} to brighten, release to restore.";

        // Be explicit when the display will not take a gamma ramp. On HDR panels
        // and virtual displays SetDeviceGammaRamp returns FALSE, and without this
        // line the feature just looks broken.
        if (_engine.RampWritesRefused)
        {
            DarkBoostStatusText.Text +=
                "\nThis display refuses gamma-ramp writes (" + (_engine.RampError ?? "no reason reported") +
                "), so the boost is applied through the colour layer instead. HDR and virtual displays do that.";
        }
    }

    // ------------------------------------------------------ Effect watchdog --

    private void EffectWatchdog_Tick(object? sender, EventArgs e)
    {
        if (_comparing || !_magInitialized || !_settings.EffectEnabled || _suppressSliderApply)
            return;

        try
        {
            if (!_engine.IsEffectIntact())
                ApplyColorSettings();
        }
        catch
        {
            // A watchdog must never take the app down.
        }
    }

    /// <summary>A resolution or refresh-rate change drops the effect; restore it immediately.</summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_magInitialized && _settings.EffectEnabled)
                ApplyColorSettings();
        }));
    }
    // --------------------------------------------------------------- Helper --

    /// <summary>
    /// Stamps the sidebar and About tab with the build time of the assembly that
    /// is actually running. Two stale copies of this app were once mistaken for
    /// each other, and "Phase 1" in the sidebar made a twelve-feature build look
    /// like the first one.
    /// </summary>
    private void ShowBuildStamp()
    {
        try
        {
            // The process image, not Assembly.Location: that is empty in a single-file exe.
            var location = Environment.ProcessPath ?? string.Empty;
            var stamp = File.Exists(location) ? File.GetLastWriteTime(location) : DateTime.Now;
            var version = typeof(MainWindow).Assembly.GetName().Version;

            // The build number is the minor version (1.<build>.0), so the folder
            // in build\ and the number shown inside the app cannot drift apart.
            int build = version?.Minor ?? 0;
            string semver = version?.ToString(3) ?? "1.0.0";

            BuildStampText.Text = $"v{semver} - Build {build}";
            VersionText.Text = $"Color Optimizer {semver} - all features, free forever";
            VersionBuildText.Text = $"Build {build} - {stamp:dd.MM.yyyy HH:mm}";
        }
        catch
        {
            // A timestamp is never worth failing a start-up over.
        }
    }

    /// <summary>
    /// Watches for exclusive fullscreen. The colour layer keeps running there —
    /// per the spec, a fullscreen game must never turn the effect off — but the
    /// UI explains why nothing is visible and stops offering to fix it.
    /// </summary>
    private void FullscreenTimer_Tick(object? sender, EventArgs e)
    {
        FullscreenDiagnosis diagnosis;

        try
        {
            diagnosis = FullscreenReach.Detect();
        }
        catch
        {
            diagnosis = new FullscreenDiagnosis(false, null, false);
        }

        if (diagnosis.ExclusiveFullscreen == _exclusiveFullscreen)
            return;

        _exclusiveFullscreen = diagnosis.ExclusiveFullscreen;

        if (FullscreenHintText != null)
            FullscreenHintText.Text = FullscreenReach.Describe(diagnosis, _engine.LastApplySucceeded);

        if (FullscreenHintBorder != null)
            FullscreenHintBorder.Opacity = diagnosis.ExclusiveFullscreen ? 1.0 : 0.85;
    }

    /// <summary>Loads the embedded .ico so the tray matches the taskbar icon.</summary>
    private static System.Drawing.Icon LoadAppIcon()
    {
        try
        {
            var stream = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/coloroptimizer.ico"))?.Stream;

            if (stream != null)
            {
                using (stream)
                    return new System.Drawing.Icon(stream);
            }
        }
        catch
        {
            // Fall through to the system icon; a missing asset must not kill the tray.
        }

        return System.Drawing.SystemIcons.Application;
    }

    private void SetStatus(TextBlock target, string text, bool ok)
    {
        target.Text = text;
        target.Foreground = (Brush)FindResource(ok ? "GoodBrush" : "BadBrush");
    }
}

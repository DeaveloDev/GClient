using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GClient.Behaviors;
using GClient.Interop;
using GClient.Services;
using WinForms = System.Windows.Forms;
using ClickMode = GClient.Services.ClickMode;

namespace GClient;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ClickEngine _clicker = new();
    private readonly MacroPlayer _macroPlayer = new();
    private readonly MacroRecorder _macroRecorder = new();
    private readonly TypeEngine _typer = new();
    private readonly HolderEngine _holder = new();
    private readonly PowerEngine _power = new();
    private readonly ObservableCollection<string> _messages = new();
    private readonly ObservableCollection<string> _points = new();
    private readonly ObservableCollection<string> _profiles = new();
    private readonly DispatcherTimer _uiTimer;
    private readonly Stopwatch _logoTime = Stopwatch.StartNew();
    private DispatcherTimer? _logoClock;

    private bool _loading = true;
    private bool _themeSyncing;
    private bool _syncing;
    private bool _shutdownSyncing;
    private int _currentTab;
    private int _editorIndex = -1;
    private string _hotkeyNotice = string.Empty;
    private HotkeyService? _hotkeys;
    private bool _capturingHotkey;

    private bool _clickSyncing;
    private bool _macroRecording;
    private bool _profileSyncing;
    private bool _windowPickerOpen;
    private bool _visualPicking;
    private bool _shuttingDown;

    private WinForms.NotifyIcon? _tray;
    private IntPtr _hwnd;
    private HwndSource? _source;

    private const int HotkeyClickToggleId = 1;
    private const int HotkeyTypeToggleId = 2;
    private const int HotkeyTypeResetId = 5;
    private const int HotkeyHolderToggleId = 3;
    private const int HotkeyMacroToggleId = 4;

    // The editor's fixed chrome (padding, title, hint, buttons) plus breathing
    // room at the top and bottom of the window. The input gets the rest.
    private const double EditorMinHeight = 96;
    private const double EditorMaxHeight = 560;
    private const double EditorChromeReserve = 184;

    public MainWindow()
    {
        InitializeComponent();
        _settings = AppSettings.Load();

        BuildThemeSwatches();

        foreach (var m in _settings.Messages) _messages.Add(m);
        MsgList.ItemsSource = _messages;
        PointsList.ItemsSource = _points;
        ProfileList.ItemsSource = _profiles;
        PointsList.SelectionChanged += (_, _) => { if (!_loading) RefreshPointsButtons(); };

        _uiTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _uiTimer.Tick += UiTimer_Tick;

        Loaded += MainWindow_Loaded;
        SourceInitialized += MainWindow_SourceInitialized;
        Closing += MainWindow_Closing;
        StateChanged += (_, _) => UpdateWindowChromeState();

        _typer.Completed += Typer_Completed;
        _holder.Finished += Holder_Finished;
        _power.Completed += Power_Completed;
        _power.Canceled += Power_Canceled;
        _clicker.Completed += Clicker_Completed;
        _macroPlayer.Completed += MacroPlayer_Completed;
        _macroRecorder.StopRequested += MacroRecorder_StopRequested;
    }

    // ------------------------------------------------------------------ startup

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);

        // A layered window still gets a default composition background; clearing
        // it keeps every pixel outside the rounded glass fully transparent.
        if (_source?.CompositionTarget != null)
            _source.CompositionTarget.BackgroundColor = Colors.Transparent;

        _source?.AddHook(WndProc);

        _hotkeys = new HotkeyService(_hwnd);
        _hotkeys.Pressed += OnHotkeyPressed;
        RegisterHotkeys();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ApplySettingsToUi();
        SetPillWithoutAnimation(0);

        ShellContent.SizeChanged += (_, _) => ApplyShellClip();
        ApplyShellClip();
        UpdateWindowChromeState();

        // The window is layered, so it is genuinely see-through: the shell carries
        // only a smoked tint and the desktop behind shows through it. DWM acrylic
        // paints nothing on this display stack, so per-pixel alpha is the only
        // way to show what is really behind the window.
        Native.PrepareCustomChrome(_hwnd);

        StartLogoAnimation();

        ConfigPathText.Text = AppSettings.FilePath;
        EngineInfo.Text = $"Engine: SendInput · {Environment.Version} · {Environment.OSVersion.VersionString}";
        ShowStatus(_hotkeyNotice.Length > 0 ? _hotkeyNotice : "Ready", _hotkeyNotice.Length == 0);

        _loading = false;

        if (_settings.StartMinimized)
        {
            // Tray is the safe default; without it, a normal minimised window
            // still keeps the hotkeys registered in the background.
            if (_settings.MinimizeToTray) HideToTray(showBalloon: false);
            else WindowState = WindowState.Minimized;
        }
    }

    private void ApplySettingsToUi()
    {
        _loading = true;

        TypeDelaySlider.Value = Math.Clamp(_settings.MessageDelayMs, 200, 30000);
        TglEnter.IsChecked = _settings.EnterAfterMessage;
        TglLineBreak.IsChecked = _settings.LineBreakShiftEnter;
        _typer.LineBreakShiftEnter = _settings.LineBreakShiftEnter;
        RefreshLineBreakUi();
        TglTray.IsChecked = _settings.MinimizeToTray;
        TglTopmost.IsChecked = _settings.AlwaysOnTop;
        TglStartMin.IsChecked = _settings.StartMinimized;
        Topmost = _settings.AlwaysOnTop;

        OrderTop.IsChecked = _settings.OrderMode == "Top → Bottom";
        OrderBottom.IsChecked = _settings.OrderMode == "Bottom → Top";
        OrderRandom.IsChecked = _settings.OrderMode == "Random";
        OrderSelected.IsChecked = _settings.OrderMode == "Selected only";

        HkClickToggle.Text = _settings.HotkeyClickToggle;
        HkTypeToggle.Text = _settings.HotkeyTypeToggle;
        HkTypeReset.Text = _settings.HotkeyTypeReset;
        HkHolderToggle.Text = _settings.HotkeyHolderToggle;
        HkMacroToggle.Text = _settings.HotkeyMacroToggle;

        ClickHotkeyChip.Text = _settings.HotkeyClickToggle;
        TypeHotkeyChip.Text = _settings.HotkeyTypeToggle;
        TypeResetHotkeyChip.Text = _settings.HotkeyTypeReset;
        HolderHotkeyChip.Text = _settings.HotkeyHolderToggle;
        MacroHotkeyChip.Text = _settings.HotkeyMacroToggle;

        TypeCharBox.Text = _settings.TypingCharDelayMs.ToString();
        TypeCharSlider.Value = Math.Clamp(_settings.TypingCharDelayMs, 0, 500);
        TypeRepeatBox.Text = Math.Max(1, _settings.TypingRepeatCount).ToString();
        TglInfinite.IsChecked = _settings.TypingInfinite;
        TglTypeJitter.IsChecked = _settings.TypingJitterMs > 0;
        TypeJitterSlider.Value = Math.Clamp(_settings.TypingJitterMs, 0, 1000);
        TypeJitterBox.Text = _settings.TypingJitterMs.ToString();
        TypeJitterRow.IsEnabled = _settings.TypingJitterMs > 0;
        TypeJitterRow.Opacity = _settings.TypingJitterMs > 0 ? 1 : 0.45;
        TypeRepeatBox.IsEnabled = !_settings.TypingInfinite;
        TypeRepeatBox.Opacity = _settings.TypingInfinite ? 0.45 : 1;

        ApplyHolderToUi();

        ApplyShutdownToUi();

        ApplyTheme();

        UpdateToggleLabels();

        ApplyClickerSettingsToUi();
        RefreshDelayLabels();
        UpdateMessageCount();

        _loading = false;
    }

    // ------------------------------------------------------------------ appearance

    /// <summary>Builds one colour swatch per palette preset straight from GlassTheme.</summary>
    private void BuildThemeSwatches()
    {
        if (ThemeRow is null) return;

        foreach (var preset in GlassTheme.Presets)
        {
            var swatch = new RadioButton
            {
                Style = (Style)FindResource("GlassSwatch"),
                GroupName = "glassTheme",
                Tag = preset.Key,
                ToolTip = preset.Name,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new LinearGradientBrush(preset.A, preset.B, new Point(0, 0), new Point(1, 1))
            };

            swatch.Checked += ThemeSwatch_Checked;
            System.Windows.Automation.AutomationProperties.SetName(swatch, preset.Name);
            System.Windows.Automation.AutomationProperties.SetAutomationId(swatch, "theme-" + preset.Key.ToLowerInvariant());
            ThemeRow.Children.Add(swatch);
        }
    }

    /// <summary>Pushes the saved palette into the resource dictionary and the UI.</summary>
    private void ApplyTheme()
    {
        var preset = GlassTheme.Find(_settings.GlassTheme);

        try
        {
            GlassTheme.Apply(preset.Key, _settings.GlassTintStrength);
        }
        catch (Exception ex)
        {
            ShowStatus("Could not apply glass colour: " + ex.Message, false);
        }

        _themeSyncing = true;

        LogoGlow.Color = preset.A;
        GlassTheme.RefreshGlows(this, preset.A);

        ThemeNameText.Text = preset.Name;
        GlassTintValue.Text = $"{_settings.GlassTintStrength}%";
        GlassTintSlider.Value = Math.Clamp(_settings.GlassTintStrength,
                                           GlassTheme.MinTintStrength, GlassTheme.MaxTintStrength);

        if (ThemeRow is not null)
        {
            foreach (var child in ThemeRow.Children)
                if (child is RadioButton rb)
                    rb.IsChecked = string.Equals((string?)rb.Tag, preset.Key, StringComparison.OrdinalIgnoreCase);
        }

        _themeSyncing = false;
    }

    private void ThemeSwatch_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || _themeSyncing) return;
        if (sender is not RadioButton rb || rb.Tag is not string key) return;

        _settings.GlassTheme = GlassTheme.Find(key).Key;
        ApplyTheme();
        Persist();
        ShowStatus($"{_settings.GlassTheme} glass applied", true);
    }

    private void GlassTint_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _themeSyncing) return;

        _settings.GlassTintStrength = (int)Math.Round(e.NewValue);
        ApplyTheme();
        Persist();
    }

    // ------------------------------------------------------------------ logo

    /// <summary>
    /// The one piece of motion the window keeps: the specular glint orbiting the
    /// title-bar badge. It spins whenever the window is on screen, focused or not.
    ///
    /// This window is layered (AllowsTransparency) so WPF renders it in software:
    /// continuous WPF animation clocks burned ~35% of a core. Driving the orbit
    /// from a slow timer costs one frame per tick instead (~4% of a core), and the
    /// 90 ms steps are invisible on a small 14 s revolution.
    /// </summary>
    private void StartLogoAnimation()
    {
        _logoClock = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(90)
        };
        _logoClock.Tick += (_, _) => StepLogoMotion();

        IsVisibleChanged += (_, _) => UpdateLogoClock();
        StateChanged += (_, _) => UpdateLogoClock();

        UpdateLogoClock();
    }

    /// <summary>Spins whenever the badge can be seen, even while unfocused.</summary>
    private void UpdateLogoClock()
    {
        if (_logoClock is null) return;

        bool visible = IsVisible && WindowState != WindowState.Minimized;

        if (visible && !_logoClock.IsEnabled)
        {
            _logoTime.Restart();
            _logoClock.Start();
        }
        else if (!visible && _logoClock.IsEnabled)
        {
            _logoClock.Stop();
            LogoOrbit.Angle = 0;
        }
    }

    private void StepLogoMotion()
    {
        double t = _logoTime.Elapsed.TotalSeconds;
        LogoOrbit.Angle = (t % 14.0) / 14.0 * 360.0;
    }

    // ------------------------------------------------------------------ window chrome

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Double-clicking the title bar toggles the window, like the system frame.
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>Keeps the restore glyph, the rounded shell and the hit area in step with the state.</summary>
    private void UpdateWindowChromeState()
    {
        bool maximized = WindowState == WindowState.Maximized;

        MaxIcon.Text = maximized ? "\uE923" : "\uE922";
        MaxBtn.ToolTip = maximized ? "Restore" : "Maximize";
        System.Windows.Automation.AutomationProperties.SetName(
            MaxBtn, maximized ? "Restore window" : "Maximize window");

        // A maximized window sits flush against the screen edges, so the glass
        // loses its rounding instead of leaving transparent corner notches.
        Shell.CornerRadius = new CornerRadius(maximized ? 0 : 20);
        Shell.BorderThickness = new Thickness(maximized ? 0 : 1);
        ApplyShellClip();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.MinimizeToTray)
        {
            HideToTray();
        }
        else
        {
            WindowState = WindowState.Minimized;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(Native.TrimWorkingSet));
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.MinimizeToTray) HideToTray();
        else Shutdown();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _settings.Save();
        CleanupBeforeExit();
        UnregisterHotkeys();
        _tray?.Dispose();
        _tray = null;
    }

    private void Shutdown()
    {
        _settings.Save();
        CleanupBeforeExit();
        UnregisterHotkeys();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        Application.Current.Shutdown();
    }

    /// <summary>Stops every engine, unhooks the macro recorder and releases held inputs.</summary>
    private void CleanupBeforeExit()
    {
        _shuttingDown = true;

        if (_macroRecording)
        {
            _macroRecording = false;
            _macroRecorder.Dispose();
        }
        _macroPlayer.Stop();
        _clicker.Stop();
        _typer.Reset();
        _holder.ReleaseAll();
        _power.Stop();
        _uiTimer.Stop();
    }

    // ------------------------------------------------------------------ tray

    private void EnsureTray()
    {
        if (_tray is not null) return;

        var icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? string.Empty)
                   ?? System.Drawing.SystemIcons.Application;

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open GClient", null, (_, _) => RestoreFromTray());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Stop everything", null, (_, _) => StopEverything());
        menu.Items.Add("Exit", null, (_, _) => Shutdown());

        _tray = new WinForms.NotifyIcon
        {
            Icon = icon,
            Text = "GClient",
            Visible = true,
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void HideToTray(bool showBalloon = true)
    {
        EnsureTray();
        Hide();
        if (showBalloon && _tray is not null)
        {
            _tray.BalloonTipTitle = "GClient is still running";
            _tray.BalloonTipText = "Hotkeys stay active. Double-click the tray icon to reopen.";
            _tray.ShowBalloonTip(1500);
        }

        // Let the hide settle, then release the window's resident pages.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(Native.TrimWorkingSet));
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    // ------------------------------------------------------------------ tabs

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton rb || rb.Tag is not string tag) return;
        if (!int.TryParse(tag, out int index) || index == _currentTab) return;

        // A focused hotkey field owns the next keystroke; leaving the tab ends
        // the capture so the global hotkeys work again.
        if (_capturingHotkey)
        {
            Keyboard.ClearFocus();
            _capturingHotkey = false;
        }

        _currentTab = index;

        SwitchPage(index);
        SetPillWithoutAnimation(index);
    }

    /// <summary>Shows the selected page and hides the rest; switching is instant.</summary>
    private void SwitchPage(int index)
    {
        var pages = new FrameworkElement[] { ClickPage, HolderPage, TypePage, ShutdownPage, SettingsPage };
        if (index < 0 || index >= pages.Length) return;

        for (int i = 0; i < pages.Length; i++)
            pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;

        if (index == 2) FitMessageList();
        if (index == 3) UpdateShutdownReadouts();

        // Pages build their templates on first show, so the accent glows of the
        // page that has just become visible are painted fresh here.
        GlassTheme.RefreshGlows(pages[index], GlassTheme.Find(_settings.GlassTheme).A);
    }

    private double TabWidth => Math.Max(60, TabStrip.ActualWidth / 5.0);

    private void SetPillWithoutAnimation(int index)
    {
        TabPill.Width = TabWidth;
        PillX.X = index * TabWidth;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_loading) return;
        SetPillWithoutAnimation(_currentTab);
        FitMessageList();
    }

    /// <summary>
    /// Keeps the message list scrolling inside its card instead of forcing the
    /// whole Typer page taller, so the Order card stays reachable when the
    /// window is short.
    /// </summary>
    private void FitMessageList()
    {
        if (MsgList is null || PageHost is null) return;
        double viewport = PageHost.ActualHeight;
        if (viewport <= 0) return;
        MsgList.MaxHeight = Math.Max(64, viewport - 348);
    }

    // ------------------------------------------------------------------ shell

    /// <summary>Rounds the content layer so overlays never spill past the glass edge.</summary>
    private void ApplyShellClip()
    {
        double w = ShellContent.ActualWidth, h = ShellContent.ActualHeight;
        if (w <= 0 || h <= 0) return;
        double radius = WindowState == WindowState.Maximized ? 0 : 19;
        ShellContent.Clip = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius);
    }

        // ------------------------------------------------------------------ auto clicker

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private bool AnyEngineActive =>
        _clicker.IsRunning || _typer.IsRunning || _holder.IsRunning || _macroPlayer.IsRunning || _macroRecording;

    private static string UnitLabel(string unit) => unit switch
    {
        "s" => "s",
        "min" => "min",
        "hr" => "hr",
        _ => "ms"
    };

    private static double UnitToMs(string unit) => unit switch
    {
        "s" => 1000.0,
        "min" => 60_000.0,
        "hr" => 3_600_000.0,
        _ => 1.0
    };

    private static string FormatIntervalValue(int ms, string unit) => unit switch
    {
        "s" => (ms / 1000.0).ToString("0.###", Inv),
        "min" => (ms / 60_000.0).ToString("0.######", Inv),
        "hr" => (ms / 3_600_000.0).ToString("0.########", Inv),
        _ => ms.ToString(Inv)
    };

    private static string FormatSeconds(int ms) => (ms / 1000.0).ToString("0.###", Inv);

    private static string FormatMacroDuration(int ms)
    {
        if (ms < 60_000) return (ms / 1000.0).ToString("0.0", Inv) + " s";
        int minutes = ms / 60_000;
        double seconds = (ms % 60_000) / 1000.0;
        return $"{minutes}:{seconds.ToString("00.0", Inv)}";
    }

    private static bool TryParseNumber(string? text, out double value)
    {
        value = 0;
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0) return false;

        const NumberStyles styles = NumberStyles.Float;
        if (!double.TryParse(trimmed, styles, CultureInfo.CurrentCulture, out value) &&
            !double.TryParse(trimmed, styles, CultureInfo.InvariantCulture, out value))
            return false;

        return !double.IsNaN(value) && !double.IsInfinity(value);
    }

    private static double SliderValueForMs(int ms, string unit) => unit switch
    {
        "s" => Math.Clamp(ms / 1000.0, 0.001, 60.0),
        "min" => Math.Clamp(ms / 60_000.0, 0.001, 60.0),
        "hr" => Math.Clamp(ms / 3_600_000.0, 0.001, 24.0),
        _ => Math.Clamp((double)ms, 1.0, 1000.0)
    };

    private static int MsFromSliderValue(double value, string unit)
    {
        double ms = value * UnitToMs(unit);
        double clamped = Math.Clamp(ms, 1.0, AppSettings.MaxClickIntervalMs);
        return (int)Math.Round(clamped);
    }

    private void NormalizeBox(TextBox box, string text)
    {
        if (box.Text == text) return;

        bool prev = _clickSyncing;
        _clickSyncing = true;
        try
        {
            box.Text = text;
            box.CaretIndex = text.Length;
        }
        finally { _clickSyncing = prev; }
    }

    // ----- apply saved settings ------------------------------------------------

    private void ApplyClickerSettingsToUi()
    {
        bool prev = _clickSyncing;
        _clickSyncing = true;
        try
        {
            var s = _settings;

            ApplyIntervalSliderRange();
            ClickSlider.Value = SliderValueForMs(s.ClickIntervalMs, s.ClickIntervalUnit);
            RefreshIntervalReadouts();

            ClickIntervalBox.Text = FormatIntervalValue(s.ClickIntervalMs, s.ClickIntervalUnit);
            ClickHoldBox.Text = s.ClickDurationMs.ToString(Inv);
            ClickDelayBox.Text = s.ClickStartDelayMs.ToString(Inv);
            ClickStopCountBox.Text = s.ClickStopCount.ToString(Inv);
            ClickStopTimerBox.Text = FormatSeconds(s.ClickStopAfterMs);
            RefreshFixedInputs();

            PosJitterBox.Text = s.ClickPosJitterPx.ToString(Inv);
            HoldJitterBox.Text = s.ClickHoldJitterPct.ToString(Inv);
            TglMacroLoop.IsChecked = s.MacroLoop;

            ApplyClickerSegmentState();
            RefreshJitterUi();
            RefreshVisualInputs();
            RefreshStopPanels();
            RefreshTargetPanels();
            RefreshVisualPanels();
            RefreshPointsUi();
            RefreshProfilesUi();
            RefreshMacroUi();
            RefreshClickPhase();
            UpdateControlAvailability();
        }
        finally { _clickSyncing = prev; }
    }

    private void ApplyIntervalSliderRange()
    {
        double min, max;
        switch (_settings.ClickIntervalUnit)
        {
            case "s": min = 0.001; max = 60; break;
            case "min": min = 0.001; max = 60; break;
            case "hr": min = 0.001; max = 24; break;
            default: min = 1; max = 1000; break;
        }

        ClickSlider.Minimum = min;
        ClickSlider.Maximum = max;
    }

    private void RefreshIntervalReadouts()
    {
        var s = _settings;
        ClickSpeedUnit.Text = UnitLabel(s.ClickIntervalUnit);
        ClickSpeedValue.Text = FormatIntervalValue(s.ClickIntervalMs, s.ClickIntervalUnit);

        double cps = 1000.0 / Math.Max(1, s.ClickIntervalMs);
        string cpsText = cps >= 100 ? cps.ToString("0", Inv)
            : cps >= 1 ? cps.ToString("0.#", Inv)
            : cps >= 0.001 ? cps.ToString("0.###", Inv)
            : "<0.001";
        CpsText.Text = $"{cpsText} clicks / sec";
    }

    private void RefreshFixedInputs()
    {
        bool prev = _clickSyncing;
        _clickSyncing = true;
        try
        {
            FixedXBox.Text = _settings.ClickFixedX.ToString(Inv);
            FixedYBox.Text = _settings.ClickFixedY.ToString(Inv);
        }
        finally { _clickSyncing = prev; }
    }

    private void RefreshVisualInputs()
    {
        var s = _settings;
        bool prev = _clickSyncing;
        _clickSyncing = true;
        try
        {
            VisualToleranceBox.Text = s.VisualTolerancePct.ToString(Inv);
            VisualScanBox.Text = s.VisualScanMs.ToString(Inv);
            VisualColorBox.Text = s.VisualColor;
            VisualXBox.Text = s.VisualX.ToString(Inv);
            VisualYBox.Text = s.VisualY.ToString(Inv);
            VisualImageBox.Text = s.VisualImagePath;
            VisualRegionXBox.Text = s.VisualRegionX.ToString(Inv);
            VisualRegionYBox.Text = s.VisualRegionY.ToString(Inv);
            VisualRegionWBox.Text = s.VisualRegionW.ToString(Inv);
            VisualRegionHBox.Text = s.VisualRegionH.ToString(Inv);
        }
        finally { _clickSyncing = prev; }

        UpdateVisualSwatch();
    }

    private void RefreshJitterUi()
    {
        bool on = _settings.JitterMs > 0;
        bool prev = _clickSyncing;
        _clickSyncing = true;
        try
        {
            TglJitter.IsChecked = on;
            JitterRow.IsEnabled = on;
            JitterRow.Opacity = on ? 1 : 0.45;
            if (on) JitterSlider.Value = Math.Clamp(_settings.JitterMs, 1, 1000);
            JitterValue.Text = on ? $"\u00B1{_settings.JitterMs} ms" : "\u00B10 ms";
        }
        finally { _clickSyncing = prev; }
    }

    private void RefreshStopPanels()
    {
        string mode = _settings.ClickStopMode;
        bool clicks = mode == "Clicks" && _settings.ClickMode != "Hold";
        bool timer = mode == "Timer";

        StopCountPanel.IsEnabled = clicks;
        StopCountPanel.Opacity = clicks ? 1 : 0.5;
        StopTimerPanel.IsEnabled = timer;
        StopTimerPanel.Opacity = timer ? 1 : 0.5;

        ClickLimitHint.Text = _settings.ClickMode == "Hold" && timer
            ? $"Holds the button down, then releases after {FormatSeconds(_settings.ClickStopAfterMs)} s."
            : clicks
                ? $"Runs until {_settings.ClickStopCount:N0} clicks have been sent, then stops by itself."
                : timer
                    ? $"Runs until {FormatSeconds(_settings.ClickStopAfterMs)} s have passed, then stops by itself."
                    : "Runs until you press Stop or the toggle hotkey.";
    }

    private void RefreshTargetPanels()
    {
        FixedTargetPanel.Visibility = _settings.ClickTargetMode == "Fixed"
            ? Visibility.Visible : Visibility.Collapsed;
        SequenceTargetPanel.Visibility = _settings.ClickTargetMode == "Sequence"
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshVisualPanels()
    {
        var s = _settings;
        string mode = s.VisualMode;

        VisualSharedPanel.Visibility = mode == "Off" ? Visibility.Collapsed : Visibility.Visible;
        VisualPixelPanel.Visibility = mode == "Pixel" ? Visibility.Visible : Visibility.Collapsed;
        VisualImagePanel.Visibility = mode == "Image" ? Visibility.Visible : Visibility.Collapsed;

        VisualSummaryText.Text = mode switch
        {
            "Pixel" => $"{s.VisualColor} at {s.VisualX}, {s.VisualY}",
            "Image" => string.IsNullOrWhiteSpace(s.VisualImagePath)
                ? "No image yet" : Path.GetFileName(s.VisualImagePath),
            _ => "Clicks run freely"
        };
    }

    private void UpdateVisualSwatch()
    {
        VisualColorSwatch.Background = VisualProbe.TryParseColor(_settings.VisualColor, out byte r, out byte g, out byte b)
            ? new SolidColorBrush(Color.FromRgb(r, g, b))
            : Brushes.Transparent;
    }

    private void RefreshPointsUi()
    {
        _points.Clear();
        var saved = _settings.ClickPoints;
        for (int i = 0; i < saved.Count; i++)
            _points.Add($"{i + 1}.  ({saved[i].X}, {saved[i].Y})");

        PointsEmptyText.Visibility = saved.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PointsSummaryText.Text = saved.Count == 0
            ? "Clicks visit the numbered targets in order, then repeat."
            : $"Clicks visit the {saved.Count} target{(saved.Count == 1 ? "" : "s")} in order, then repeat.";
        RefreshPointsButtons();
    }

    private void RefreshPointsButtons()
    {
        int count = _settings.ClickPoints.Count;
        PointsEmptyText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RemovePointBtn.IsEnabled = count > 0 && PointsList.SelectedIndex >= 0;
        ClearPointsBtn.IsEnabled = count > 0;
    }

    private void RefreshProfilesUi(string? selectName = null)
    {
        string? keep = selectName ?? ProfileList.SelectedItem as string;
        var names = ClickProfileStore.List();

        bool prev = _profileSyncing;
        _profileSyncing = true;
        try
        {
            _profiles.Clear();
            foreach (var n in names) _profiles.Add(n);

            if (!string.IsNullOrEmpty(keep))
                ProfileList.SelectedItem = names.FirstOrDefault(
                    n => string.Equals(n, keep, StringComparison.OrdinalIgnoreCase));
        }
        finally { _profileSyncing = prev; }

        ProfilesEmptyText.Visibility = names.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProfileCountText.Text = names.Count == 1 ? "1 saved" : $"{names.Count} saved";
        RefreshProfileButtons();
    }

    private void RefreshProfileButtons()
    {
        bool selected = ProfileList.SelectedItem is string;
        ProfileLoadBtn.IsEnabled = selected;
        ProfileDeleteBtn.IsEnabled = selected;
        ProfileExportBtn.IsEnabled = selected;
    }

    private static MacroEvent CloneMacroEvent(MacroEvent e) => new()
    {
        TimeMs = e.TimeMs,
        Kind = e.Kind,
        X = e.X,
        Y = e.Y,
        Button = e.Button,
        WheelDelta = e.WheelDelta,
        Horizontal = e.Horizontal,
        KeyCode = e.KeyCode,
        ScanCode = e.ScanCode,
        Extended = e.Extended
    };

    private string MacroProgressText()
    {
        int total = Math.Max(1, _macroPlayer.EventCount);
        int index = Math.Clamp(_macroPlayer.EventIndex + 1, 1, total);
        long loops = _macroPlayer.Loops;
        string loopText = _settings.MacroLoop ? $"loop {loops + 1}" : "once";
        return $"Event {index} / {total} \u00B7 {loopText}";
    }

    private string MacroSummary(int count)
    {
        if (count == 0) return "No macro recorded";
        int duration = MacroPlayer.DurationOf(_settings.MacroEvents);
        string events = count == 1 ? "1 event" : $"{count:N0} events";
        return $"{events} \u00B7 {FormatMacroDuration(duration)}";
    }

    /// <summary>True when a usable global macro start / stop hotkey is configured.</summary>
    private bool HasMacroHotkey() => !HotkeyBinding.Parse(_settings.HotkeyMacroToggle).IsNone;

    private void RefreshMacroUi()
    {
        int count = _settings.MacroEvents.Count;

        bool prev = _clickSyncing;
        _clickSyncing = true;
        try { TglMacroLoop.IsChecked = _settings.MacroLoop; }
        finally { _clickSyncing = prev; }

        Brush good = (Brush)FindResource("Brush.Good");
        Brush danger = (Brush)FindResource("Brush.Danger");
        Brush muted = (Brush)FindResource("Brush.Muted");

        string macroKey = HotkeyBinding.Parse(_settings.HotkeyMacroToggle).Display;
        bool extraMacroKey = macroKey != "None" && macroKey != "F10";
        TglMacroLoop.ToolTip = macroKey == "None"
            ? "Assign a macro start / stop hotkey in Settings before enabling Loop"
            : "Replay the macro continuously until stopped";

        if (_macroRecording)
        {
            MacroRecordBtn.Content = "Stop (F10)";
            ActionToggle.SetIsActive(MacroPlayBtn, false);
            MacroStateText.Text = "Recording";
            MacroStateText.Foreground = danger;
            MacroInfoText.Text = $"Recording \u00B7 {_macroRecorder.Events.Count:N0} events";
            MacroSubText.Text = extraMacroKey
                ? $"Press F10 or {macroKey} to finish \u00B7 GClient minimizes"
                : "Press F10 to finish \u00B7 GClient minimizes";
        }
        else if (_macroPlayer.IsRunning)
        {
            MacroRecordBtn.Content = "Record";
            ActionToggle.SetIsActive(MacroPlayBtn, true);
            MacroStateText.Text = _macroPlayer.Loops > 0 ? $"Playing \u00B7 loop {_macroPlayer.Loops + 1}" : "Playing";
            MacroStateText.Foreground = good;
            MacroInfoText.Text = MacroSummary(count);
            MacroSubText.Text = MacroProgressText();
        }
        else
        {
            MacroRecordBtn.Content = "Record";
            ActionToggle.SetIsActive(MacroPlayBtn, false);
            MacroStateText.Text = "Idle";
            MacroStateText.Foreground = muted;
            MacroInfoText.Text = MacroSummary(count);
            MacroSubText.Text = macroKey == "None"
                ? "F10 stops recording \u00B7 no macro hotkey \u00B7 Loop unavailable"
                : macroKey == "F10"
                    ? "F10 stops recording \u00B7 F10 starts / stops playback"
                    : $"F10 stops recording \u00B7 {macroKey} starts / stops playback";
        }
    }

    private string BuildClickPhaseText()
    {
        var s = _settings;
        string button = s.ClickButton;
        string interval = FormatIntervalValue(s.ClickIntervalMs, s.ClickIntervalUnit);
        string unit = UnitLabel(s.ClickIntervalUnit);

        string lead = s.ClickMode switch
        {
            "Double" => $"Double {button} click every {interval} {unit}",
            "Triple" => $"Triple {button} click every {interval} {unit}",
            "Hold" => $"Hold {button}",
            _ => $"Single {button} click every {interval} {unit}"
        };

        string target = s.ClickTargetMode switch
        {
            "Fixed" => $"at fixed ({s.ClickFixedX}, {s.ClickFixedY})",
            "Sequence" => s.ClickPoints.Count == 0
                ? "no targets picked yet"
                : $"across {s.ClickPoints.Count} target{(s.ClickPoints.Count == 1 ? "" : "s")}",
            _ => "at the cursor"
        };

        string stop = s.ClickMode == "Hold"
            ? (s.ClickStopMode == "Timer"
                ? $"releases after {FormatSeconds(s.ClickStopAfterMs)} s"
                : "runs until stopped")
            : s.ClickStopMode switch
            {
                "Clicks" => $"stops after {s.ClickStopCount:N0} click{(s.ClickStopCount == 1 ? "" : "s")}",
                "Timer" => $"stops after {FormatSeconds(s.ClickStopAfterMs)} s",
                _ => "runs until stopped"
            };

        var parts = new List<string> { lead, target, stop };
        if (s.ClickMode != "Hold" && s.ClickDurationMs > 0)
            parts.Insert(1, $"hold {s.ClickDurationMs} ms");

        if (s.JitterMs > 0) parts.Add($"\u00B1{s.JitterMs} ms timing jitter");
        if (s.ClickPosJitterPx > 0 && s.ClickTargetMode != "Cursor")
            parts.Add($"\u00B1{s.ClickPosJitterPx} px target jitter");
        if (s.ClickHoldJitterPct > 0 && s.ClickDurationMs > 0 && s.ClickMode != "Hold")
            parts.Add($"\u00B1{s.ClickHoldJitterPct}% hold jitter");

        if (s.VisualMode == "Pixel")
        {
            parts.Add($"waits for {s.VisualColor} at {s.VisualX}, {s.VisualY}");
        }
        else if (s.VisualMode == "Image")
        {
            string name = string.IsNullOrWhiteSpace(s.VisualImagePath)
                ? "no image" : Path.GetFileName(s.VisualImagePath);
            parts.Add($"waits for image {name}");
        }

        return string.Join(" \u00B7 ", parts);
    }

    private void RefreshClickPhase()
    {
        if (ClickPhaseText is null) return;
        ClickPhaseText.Text = BuildClickPhaseText();
    }

    private void ApplyClickerSegmentState()
    {
        if (_loading) return;

        bool prev = _clickSyncing;
        _clickSyncing = true;
        try
        {
            var s = _settings;

            UnitMs.IsChecked = s.ClickIntervalUnit == "ms";
            UnitS.IsChecked = s.ClickIntervalUnit == "s";
            UnitMin.IsChecked = s.ClickIntervalUnit == "min";
            UnitHr.IsChecked = s.ClickIntervalUnit == "hr";

            BtnLeft.IsChecked = s.ClickButton == "Left";
            BtnRight.IsChecked = s.ClickButton == "Right";
            BtnMiddle.IsChecked = s.ClickButton == "Middle";

            ModeSingle.IsChecked = s.ClickMode == "Single";
            ModeDouble.IsChecked = s.ClickMode == "Double";
            ModeTriple.IsChecked = s.ClickMode == "Triple";
            ModeHold.IsChecked = s.ClickMode == "Hold";

            StopInfiniteBtn.IsChecked = s.ClickStopMode == "Infinite";
            StopClicksBtn.IsChecked = s.ClickStopMode == "Clicks";
            StopTimerBtn.IsChecked = s.ClickStopMode == "Timer";

            TargetCursor.IsChecked = s.ClickTargetMode == "Cursor";
            TargetFixed.IsChecked = s.ClickTargetMode == "Fixed";
            TargetSequence.IsChecked = s.ClickTargetMode == "Sequence";

            VisualOffBtn.IsChecked = s.VisualMode == "Off";
            VisualPixelBtn.IsChecked = s.VisualMode == "Pixel";
            VisualImageBtn.IsChecked = s.VisualMode == "Image";
        }
        finally { _clickSyncing = prev; }
    }

    // ----- availability --------------------------------------------------------

    private static void SetPanelEnabled(UIElement panel, bool enabled)
    {
        panel.IsEnabled = enabled;
        panel.Opacity = enabled ? 1 : 0.55;
    }

    private void UpdateControlAvailability()
    {
        if (ClickToggleBtn is null) return;

        bool clicking = _clicker.IsRunning;
        bool recording = _macroRecording;
        bool playing = _macroPlayer.IsRunning;
        bool macroBusy = recording || playing;
        bool overlayBusy = _visualPicking || _windowPickerOpen;
        bool lockedByMacro = macroBusy || overlayBusy;
        bool clickLocked = clicking || lockedByMacro;

        SetPanelEnabled(ClickTimingLivePanel, !lockedByMacro);
        SetPanelEnabled(ClickLimitsPanel, !clickLocked);
        SetPanelEnabled(ClickTargetCard, !clickLocked);
        SetPanelEnabled(ClickProfilesCard, !clickLocked);
        SetPanelEnabled(ClickHumanCard, !lockedByMacro);
        SetPanelEnabled(ClickVisualCard, !clickLocked);

        ClickToggleBtn.IsEnabled = !lockedByMacro;

        MacroRecordBtn.IsEnabled = recording || (!clicking && !playing && !overlayBusy);
        MacroPlayBtn.IsEnabled = playing ||
            (!clicking && !recording && !overlayBusy && _settings.MacroEvents.Count > 0);
        MacroClearBtn.IsEnabled = !clicking && !macroBusy && !overlayBusy && _settings.MacroEvents.Count > 0;
        TglMacroLoop.IsEnabled = !clicking && !macroBusy && !overlayBusy;

        RefreshStopPanels();
        RefreshTargetPanels();
        RefreshPointsButtons();
        RefreshProfileButtons();
    }

    // ----- interval & timing ---------------------------------------------------

    private void SyncClickerLiveTiming()
    {
        if (!_clicker.IsRunning) return;
        int jitter = TglJitter.IsChecked == true ? Math.Max(0, _settings.JitterMs) : 0;
        _clicker.UpdateTiming(_settings.ClickIntervalMs, jitter, _settings.ClickDurationMs,
                              _settings.ClickPosJitterPx, _settings.ClickHoldJitterPct);
    }

    private void ApplyUnitSelection(string rawUnit)
    {
        string unit = AppSettings.NormalizeUnit(rawUnit);
        _settings.ClickIntervalUnit = unit;
        _settings.UseSeconds = unit == "s";

        bool prev = _clickSyncing;
        _clickSyncing = true;
        try
        {
            ApplyIntervalSliderRange();
            ClickSlider.Value = SliderValueForMs(_settings.ClickIntervalMs, unit);
            ClickIntervalBox.Text = FormatIntervalValue(_settings.ClickIntervalMs, unit);
            UnitMs.IsChecked = unit == "ms";
            UnitS.IsChecked = unit == "s";
            UnitMin.IsChecked = unit == "min";
            UnitHr.IsChecked = unit == "hr";
            RefreshIntervalReadouts();
        }
        finally { _clickSyncing = prev; }

        Persist();
    }

    private void ClickSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _clickSyncing) return;

        int ms = MsFromSliderValue(e.NewValue, _settings.ClickIntervalUnit);
        _settings.ClickIntervalMs = ms;

        bool prev = _clickSyncing;
        _clickSyncing = true;
        try
        {
            ClickIntervalBox.Text = FormatIntervalValue(ms, _settings.ClickIntervalUnit);
            RefreshIntervalReadouts();
        }
        finally { _clickSyncing = prev; }

        SyncClickerLiveTiming();
        Persist();
    }

    private void ClickIntervalBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (!TryParseNumber(ClickIntervalBox.Text, out double value)) return;

        double ms = value * UnitToMs(_settings.ClickIntervalUnit);
        double clampedMs = Math.Clamp(ms, 1.0, AppSettings.MaxClickIntervalMs);
        int clamped = (int)Math.Round(clampedMs);
        _settings.ClickIntervalMs = clamped;

        bool prev = _clickSyncing;
        _clickSyncing = true;
        try
        {
            ClickSlider.Value = SliderValueForMs(clamped, _settings.ClickIntervalUnit);
            RefreshIntervalReadouts();
        }
        finally { _clickSyncing = prev; }

        SyncClickerLiveTiming();
        Persist();
    }

    private void ClickHoldBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (!TryParseNumber(ClickHoldBox.Text, out double value)) return;

        _settings.ClickDurationMs = (int)Math.Round(Math.Clamp(value, 0.0, 60_000.0));
        SyncClickerLiveTiming();
        Persist();
    }

    private void ClickDelayBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (!TryParseNumber(ClickDelayBox.Text, out double value)) return;

        _settings.ClickStartDelayMs = (int)Math.Round(Math.Clamp(value, 0.0, AppSettings.MaxClickStartDelayMs));
        Persist();
    }

    private void ClickStopCountBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (!TryParseNumber(ClickStopCountBox.Text, out double value)) return;

        double clamped = Math.Clamp(value, 1.0, (double)AppSettings.MaxClickStopCount);
        _settings.ClickStopCount = (long)Math.Round(clamped);
        RefreshStopPanels();
        Persist();
    }

    private void ClickStopTimerBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (!TryParseNumber(ClickStopTimerBox.Text, out double seconds)) return;

        double ms = seconds * 1000.0;
        double clamped = Math.Clamp(ms, 100.0, AppSettings.MaxClickStopAfterMs);
        _settings.ClickStopAfterMs = (int)Math.Round(clamped);
        RefreshStopPanels();
        Persist();
    }

    /// <summary>Leaving an empty or out-of-range field snaps it back to the stored value.</summary>
    private void ClickIntBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_loading || sender is not TextBox box) return;
        var s = _settings;

        if (ReferenceEquals(box, ClickIntervalBox))
            NormalizeBox(box, FormatIntervalValue(s.ClickIntervalMs, s.ClickIntervalUnit));
        else if (ReferenceEquals(box, ClickHoldBox)) NormalizeBox(box, s.ClickDurationMs.ToString(Inv));
        else if (ReferenceEquals(box, ClickDelayBox)) NormalizeBox(box, s.ClickStartDelayMs.ToString(Inv));
        else if (ReferenceEquals(box, ClickStopCountBox)) NormalizeBox(box, s.ClickStopCount.ToString(Inv));
        else if (ReferenceEquals(box, ClickStopTimerBox)) NormalizeBox(box, FormatSeconds(s.ClickStopAfterMs));
        else if (ReferenceEquals(box, FixedXBox)) NormalizeBox(box, s.ClickFixedX.ToString(Inv));
        else if (ReferenceEquals(box, FixedYBox)) NormalizeBox(box, s.ClickFixedY.ToString(Inv));
        else if (ReferenceEquals(box, PosJitterBox)) NormalizeBox(box, s.ClickPosJitterPx.ToString(Inv));
        else if (ReferenceEquals(box, HoldJitterBox)) NormalizeBox(box, s.ClickHoldJitterPct.ToString(Inv));
        else if (ReferenceEquals(box, VisualToleranceBox)) NormalizeBox(box, s.VisualTolerancePct.ToString(Inv));
        else if (ReferenceEquals(box, VisualScanBox)) NormalizeBox(box, s.VisualScanMs.ToString(Inv));
        else if (ReferenceEquals(box, VisualXBox)) NormalizeBox(box, s.VisualX.ToString(Inv));
        else if (ReferenceEquals(box, VisualYBox)) NormalizeBox(box, s.VisualY.ToString(Inv));
        else if (ReferenceEquals(box, VisualRegionXBox)) NormalizeBox(box, s.VisualRegionX.ToString(Inv));
        else if (ReferenceEquals(box, VisualRegionYBox)) NormalizeBox(box, s.VisualRegionY.ToString(Inv));
        else if (ReferenceEquals(box, VisualRegionWBox)) NormalizeBox(box, s.VisualRegionW.ToString(Inv));
        else if (ReferenceEquals(box, VisualRegionHBox)) NormalizeBox(box, s.VisualRegionH.ToString(Inv));
    }

    // ----- segments ------------------------------------------------------------

    private void ClickSeg_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (sender is not ToggleButton tb || tb.Tag is not string tag) return;

        int split = tag.IndexOf(':');
        if (split <= 0) return;
        string group = tag[..split];
        string value = tag[(split + 1)..];

        switch (group)
        {
            case "unit":
                ApplyUnitSelection(value);
                break;

            case "button":
                _settings.ClickButton = value;
                ApplyClickerSegmentState();
                Persist();
                break;

            case "mode":
                _settings.ClickMode = AppSettings.NormalizeMode(value);
                if (_settings.ClickMode == "Hold" && _settings.ClickStopMode == "Clicks")
                    _settings.ClickStopMode = "Infinite";
                ApplyClickerSegmentState();
                RefreshStopPanels();
                Persist();
                break;

            case "stop":
                if (value == "Clicks" && _settings.ClickMode == "Hold")
                {
                    ShowStatus("Hold mode has no click limit \u2014 use Timer to release it", false);
                    ApplyClickerSegmentState();
                    RefreshStopPanels();
                    return;
                }
                _settings.ClickStopMode = value;
                ApplyClickerSegmentState();
                RefreshStopPanels();
                Persist();
                break;

            case "target":
                _settings.ClickTargetMode = value;
                ApplyClickerSegmentState();
                RefreshTargetPanels();
                Persist();
                break;

            case "visual":
                _settings.VisualMode = value;
                ApplyClickerSegmentState();
                RefreshVisualPanels();
                Persist();
                break;
        }
    }

    /// <summary>Clicking the already-selected segment must never leave a group empty.</summary>
    private void ClickSeg_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        Dispatcher.BeginInvoke(new Action(ApplyClickerSegmentState), DispatcherPriority.Input);
    }

    // ----- targets -------------------------------------------------------------

    private void FixedCoordinateBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (sender is not TextBox box || !TryParseNumber(box.Text, out double value)) return;

        int coordinate = (int)Math.Round(Math.Clamp(value, -100_000.0, 100_000.0));
        if (ReferenceEquals(box, FixedXBox)) _settings.ClickFixedX = coordinate;
        else if (ReferenceEquals(box, FixedYBox)) _settings.ClickFixedY = coordinate;
        else return;

        Persist();
    }

    private void UseCursor_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning || _macroRecording || _macroPlayer.IsRunning || _visualPicking) return;

        if (!Native.GetCursorPosition(out int x, out int y))
        {
            ShowStatus("Could not read the cursor position", false);
            return;
        }

        _settings.ClickFixedX = Math.Clamp(x, -100_000, 100_000);
        _settings.ClickFixedY = Math.Clamp(y, -100_000, 100_000);
        RefreshFixedInputs();
        Persist();
        ShowStatus($"Fixed target set to {_settings.ClickFixedX}, {_settings.ClickFixedY}", true);
    }

    private void PickPoints_Click(object sender, RoutedEventArgs e)
    {
        if (_windowPickerOpen || _visualPicking || _macroRecording || _macroPlayer.IsRunning || _clicker.IsRunning) return;

        var picker = new PointPickerWindow(_settings.ClickPoints) { Owner = this };
        _windowPickerOpen = true;
        UpdateControlAvailability();
        try
        {
            picker.ShowDialog();
        }
        finally
        {
            _windowPickerOpen = false;
        }

        _settings.ClickPoints = picker.Points
            .Take(200)
            .Select(p => new ClickPoint(
                Math.Clamp(p.X, -100_000, 100_000),
                Math.Clamp(p.Y, -100_000, 100_000)))
            .ToList();

        if (_settings.ClickPoints.Count > 0)
            _settings.ClickTargetMode = "Sequence";

        RefreshPointsUi();
        ApplyClickerSegmentState();
        RefreshTargetPanels();
        UpdateControlAvailability();
        Persist();

        if (_settings.ClickPoints.Count > 0)
            ShowStatus($"{_settings.ClickPoints.Count} target{(_settings.ClickPoints.Count == 1 ? "" : "s")} saved \u00B7 sequence ready", true);
        else
            ShowStatus("No targets picked", false);

        Activate();
    }

    private void RemovePoint_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning || _macroRecording || _macroPlayer.IsRunning || _visualPicking) return;

        int index = PointsList.SelectedIndex;
        if (index < 0 || index >= _settings.ClickPoints.Count)
        {
            ShowStatus("Select a target to remove first", false);
            return;
        }

        _settings.ClickPoints.RemoveAt(index);
        RefreshPointsUi();
        Persist();
        ShowStatus("Target removed", false);
    }

    private void ClearPoints_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning || _macroRecording || _macroPlayer.IsRunning || _visualPicking) return;
        if (_settings.ClickPoints.Count == 0) return;

        _settings.ClickPoints.Clear();
        RefreshPointsUi();
        Persist();
        ShowStatus("Targets cleared", false);
    }

    // ----- profiles ------------------------------------------------------------

    private void ProfileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;

        if (!_profileSyncing && ProfileList.SelectedItem is string name)
            ProfileNameBox.Text = name;

        RefreshProfileButtons();
    }

    private void ProfileSave_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning || _macroRecording || _macroPlayer.IsRunning || _visualPicking) return;

        string name = ProfileNameBox.Text.Trim();
        if (ClickProfileStore.SanitizeName(name).Length == 0)
        {
            ShowStatus("Enter a profile name first", false);
            return;
        }

        var profile = ClickProfile.FromSettings(_settings, name);
        if (!ClickProfileStore.Save(profile, out string message))
        {
            ShowStatus(message, false);
            return;
        }

        string savedName = ClickProfileStore.SanitizeName(name);
        RefreshProfilesUi(savedName);
        ProfileNameBox.Text = savedName;
        ShowStatus($"Profile \"{savedName}\" saved", true);
    }

    private void ProfileLoad_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning || _macroRecording || _macroPlayer.IsRunning || _visualPicking) return;
        if (ProfileList.SelectedItem is not string name)
        {
            ShowStatus("Select a profile to load first", false);
            return;
        }

        var profile = ClickProfileStore.Load(name, out string message);
        if (profile is null)
        {
            ShowStatus(message, false);
            RefreshProfilesUi();
            return;
        }

        profile.ApplyTo(_settings);
        ApplyClickerSettingsToUi();
        RefreshProfilesUi(profile.Name);
        Persist();
        ShowStatus($"Profile \"{profile.Name}\" loaded", true);
    }

    private void ProfileDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning || _macroRecording || _macroPlayer.IsRunning || _visualPicking) return;
        if (ProfileList.SelectedItem is not string name)
        {
            ShowStatus("Select a profile to delete first", false);
            return;
        }

        if (!ClickProfileStore.Delete(name, out string message))
        {
            ShowStatus(message, false);
            RefreshProfilesUi();
            return;
        }

        RefreshProfilesUi();
        ShowStatus($"Profile \"{name}\" deleted", false);
    }

    private void ProfileExport_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning || _macroRecording || _macroPlayer.IsRunning || _visualPicking) return;
        if (ProfileList.SelectedItem is not string name)
        {
            ShowStatus("Select a profile to export first", false);
            return;
        }

        var profile = ClickProfileStore.Load(name, out string message);
        if (profile is null)
        {
            ShowStatus(message, false);
            RefreshProfilesUi();
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export clicker profile",
            Filter = "GClient profile (*.json)|*.json",
            FileName = name + ".json",
            DefaultExt = ".json",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;

        if (ClickProfileStore.Export(profile, dialog.FileName, out message))
            ShowStatus($"Profile exported to {Path.GetFileName(dialog.FileName)}", true);
        else
            ShowStatus(message, false);
    }

    private void ProfileImport_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning || _macroRecording || _macroPlayer.IsRunning || _visualPicking) return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import clicker profile",
            Filter = "GClient profile (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;

        var imported = ClickProfileStore.Import(dialog.FileName, out string message);
        if (imported is null)
        {
            ShowStatus(message, false);
            return;
        }

        imported.Name = ClickProfileStore.SanitizeName(imported.Name);
        if (!ClickProfileStore.Save(imported, out message))
        {
            ShowStatus(message, false);
            return;
        }

        imported.ApplyTo(_settings);
        ApplyClickerSettingsToUi();
        RefreshProfilesUi(imported.Name);
        ProfileNameBox.Text = imported.Name;
        Persist();
        ShowStatus($"Profile \"{imported.Name}\" imported and loaded", true);
    }

    // ----- humanization --------------------------------------------------------

    private void Jitter_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _clickSyncing) return;

        bool on = TglJitter.IsChecked == true;
        if (on)
        {
            int ms = (int)Math.Round(JitterSlider.Value);
            _settings.JitterMs = Math.Max(1, ms);
        }
        else
        {
            _settings.JitterMs = 0;
        }

        RefreshJitterUi();
        SyncClickerLiveTiming();
        Persist();
    }

    private void JitterSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _clickSyncing) return;

        int ms = (int)Math.Round(e.NewValue);
        if (TglJitter.IsChecked == true)
        {
            _settings.JitterMs = Math.Max(1, ms);
            JitterValue.Text = $"\u00B1{_settings.JitterMs} ms";
            SyncClickerLiveTiming();
            Persist();
        }
        else
        {
            JitterValue.Text = $"\u00B1{ms} ms";
        }
    }

    private void PosJitterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (!TryParseNumber(PosJitterBox.Text, out double value)) return;

        _settings.ClickPosJitterPx = (int)Math.Round(Math.Clamp(value, 0.0, 500.0));
        SyncClickerLiveTiming();
        Persist();
    }

    private void HoldJitterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (!TryParseNumber(HoldJitterBox.Text, out double value)) return;

        _settings.ClickHoldJitterPct = (int)Math.Round(Math.Clamp(value, 0.0, 80.0));
        SyncClickerLiveTiming();
        Persist();
    }

    // ----- visual trigger ------------------------------------------------------

    private void VisualToleranceBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (!TryParseNumber(VisualToleranceBox.Text, out double value)) return;

        _settings.VisualTolerancePct = (int)Math.Round(Math.Clamp(value, 0.0, 100.0));
        Persist();
    }

    private void VisualScanBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (!TryParseNumber(VisualScanBox.Text, out double value)) return;

        _settings.VisualScanMs = (int)Math.Round(Math.Clamp(value, 50.0, 5000.0));
        Persist();
    }

    private void VisualPixelBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (sender is not TextBox box || !TryParseNumber(box.Text, out double value)) return;

        int coordinate = (int)Math.Round(Math.Clamp(value, -100_000.0, 100_000.0));
        if (ReferenceEquals(box, VisualXBox)) _settings.VisualX = coordinate;
        else if (ReferenceEquals(box, VisualYBox)) _settings.VisualY = coordinate;
        else return;

        RefreshVisualPanels();
        Persist();
    }

    private void VisualColorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (!VisualProbe.TryParseColor(VisualColorBox.Text, out byte r, out byte g, out byte b)) return;

        _settings.VisualColor = $"#{r:X2}{g:X2}{b:X2}";
        UpdateVisualSwatch();
        RefreshVisualPanels();
        Persist();
    }

    private void VisualColorBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        NormalizeBox(VisualColorBox, _settings.VisualColor);
    }

    private void VisualImageBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;

        _settings.VisualImagePath = VisualImageBox.Text.Trim();
        RefreshVisualPanels();
        Persist();
    }

    private void VisualBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning || _macroRecording || _macroPlayer.IsRunning || _visualPicking) return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a template image",
            Filter = "Images (*.png;*.bmp;*.jpg;*.jpeg;*.gif)|*.png;*.bmp;*.jpg;*.jpeg;*.gif|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;

        _settings.VisualImagePath = dialog.FileName;
        bool prev = _clickSyncing;
        _clickSyncing = true;
        try { VisualImageBox.Text = _settings.VisualImagePath; }
        finally { _clickSyncing = prev; }

        RefreshVisualPanels();
        Persist();
        ShowStatus($"Template image set to {Path.GetFileName(dialog.FileName)}", true);
    }

    private void VisualRegionBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _clickSyncing) return;
        if (sender is not TextBox box || !TryParseNumber(box.Text, out double value)) return;

        int coordinate = (int)Math.Round(Math.Clamp(value, -100_000.0, 100_000.0));
        if (ReferenceEquals(box, VisualRegionXBox)) _settings.VisualRegionX = coordinate;
        else if (ReferenceEquals(box, VisualRegionYBox)) _settings.VisualRegionY = coordinate;
        else if (ReferenceEquals(box, VisualRegionWBox)) _settings.VisualRegionW = Math.Clamp(coordinate, 1, 4096);
        else if (ReferenceEquals(box, VisualRegionHBox)) _settings.VisualRegionH = Math.Clamp(coordinate, 1, 4096);
        else return;

        Persist();
    }

    private void VisualRegionFull_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning || _macroRecording || _macroPlayer.IsRunning || _visualPicking) return;

        Native.GetVirtualScreenBounds(out int x, out int y, out int w, out int h);
        _settings.VisualRegionX = x;
        _settings.VisualRegionY = y;
        _settings.VisualRegionW = Math.Clamp(w, 1, 4096);
        _settings.VisualRegionH = Math.Clamp(h, 1, 4096);
        RefreshVisualInputs();
        Persist();
        ShowStatus("Search region set to the full desktop", true);
    }

    private async void VisualPick_Click(object sender, RoutedEventArgs e)
    {
        if (_visualPicking || _windowPickerOpen || _macroRecording || _macroPlayer.IsRunning || _clicker.IsRunning) return;

        _visualPicking = true;
        VisualPickBtn.Content = "Sampling\u2026";
        UpdateControlAvailability();
        StatusDot.Fill = (Brush)FindResource("Brush.Good");
        ShowStatus("Sampling screen colour in 2 seconds \u2014 move the cursor onto the pixel", true);

        bool sampled = false;
        string hex = "";
        int sampleX = 0, sampleY = 0;

        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(2000);

            if (!_shuttingDown &&
                Native.GetCursorPosition(out sampleX, out sampleY) &&
                Native.GetScreenPixel(sampleX, sampleY, out byte r, out byte g, out byte b))
            {
                hex = $"#{r:X2}{g:X2}{b:X2}";
                _settings.VisualColor = hex;
                _settings.VisualX = sampleX;
                _settings.VisualY = sampleY;
                sampled = true;
            }
        }
        catch { }
        finally
        {
            _visualPicking = false;
            VisualPickBtn.Content = "Pick screen";
            if (!_shuttingDown)
            {
                Show();
                WindowState = WindowState.Normal;
                Activate();
            }
        }

        if (_shuttingDown) return;

        RefreshVisualInputs();
        RefreshVisualPanels();
        UpdateControlAvailability();

        if (sampled)
        {
            Persist();
            ShowStatus($"Sampled {hex} at {sampleX}, {sampleY}", true);
        }
        else
        {
            FaintStatusIfIdle();
            ShowStatus("Could not sample the screen pixel", false);
        }
    }

    // ----- macro ---------------------------------------------------------------

    /// <summary>Called from the low-level hook when F10 or the safety limit ends the take.</summary>
    private void MacroRecorder_StopRequested()
    {
        Dispatcher.BeginInvoke(new Action(() => FinishMacroRecording()));
    }

    private void MacroRecord_Click(object sender, RoutedEventArgs e)
    {
        if (_macroRecording)
        {
            FinishMacroRecording();
            return;
        }

        if (_macroPlayer.IsRunning)
        {
            ShowStatus("Stop macro playback before recording", false);
            return;
        }
        if (_clicker.IsRunning)
        {
            ShowStatus("Stop the clicker before recording a macro", false);
            return;
        }
        if (_visualPicking || _windowPickerOpen) return;

        var macroHotkey = HotkeyBinding.Parse(_settings.HotkeyMacroToggle);
        if (_hwnd == IntPtr.Zero || !_macroRecorder.Start(_hwnd, MacroRecorder.DefaultStopVk, macroHotkey))
        {
            ShowStatus("Could not start recording \u2014 the input hook is unavailable", false);
            return;
        }

        _macroRecording = true;
        _uiTimer.Start();
        RefreshMacroUi();
        UpdateControlAvailability();
        StatusDot.Fill = (Brush)FindResource("Brush.Good");
        string macroKey = macroHotkey.Display;
        string stopHint = macroKey != "None" && macroKey != "F10" ? $"F10 or {macroKey}" : "F10";
        ShowStatus($"Recording macro \u00B7 press {stopHint} to stop", true);

        // Get GClient out of the way so it does not cover what is being recorded.
        WindowState = WindowState.Minimized;
    }

    private void FinishMacroRecording(bool restoreWindow = true)
    {
        if (!_macroRecording) return;

        _macroRecording = false;
        var events = _macroRecorder.Stop();
        bool limit = _macroRecorder.LimitReached;
        int durationMs = _macroRecorder.DurationMs;

        _settings.MacroEvents = events.Select(CloneMacroEvent).ToList();
        _settings.NormalizeClickSettings();
        Persist();

        if (restoreWindow && !_shuttingDown)
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }

        RefreshMacroUi();
        UpdateControlAvailability();
        StopUiTimerIfIdle();

        if (_shuttingDown) return;

        if (events.Length == 0)
            ShowStatus("Recording finished \u00B7 no input was captured", false);
        else if (limit)
            ShowStatus($"Recording stopped at the safety limit \u00B7 {events.Length:N0} events kept", true);
        else
            ShowStatus($"Macro recorded \u00B7 {events.Length:N0} events \u00B7 {FormatMacroDuration(durationMs)}", true);
    }

    private void MacroPlay_Click(object sender, RoutedEventArgs e) => ToggleMacroPlayback();

    private void ToggleMacroPlayback()
    {
        if (_macroPlayer.IsRunning)
        {
            StopMacroPlayback();
            return;
        }

        if (_macroRecording)
        {
            ShowStatus("Finish recording before playing the macro", false);
            return;
        }
        if (_clicker.IsRunning)
        {
            ShowStatus("Stop the clicker before playing a macro", false);
            return;
        }
        if (_visualPicking || _windowPickerOpen) return;

        if (_settings.MacroEvents.Count == 0)
        {
            ShowStatus("Record a macro first", false);
            return;
        }

        // Looping needs the global hotkey as an escape hatch. If settings ever
        // arrive here with Loop on and no hotkey, fall back to playing once.
        if (_settings.MacroLoop && !HasMacroHotkey())
        {
            _settings.MacroLoop = false;
            Persist();
            RefreshMacroUi();
        }

        if (!_macroPlayer.Start(_settings.MacroEvents, _settings.MacroLoop))
        {
            ShowStatus("Could not start macro playback", false);
            return;
        }

        _uiTimer.Start();
        RefreshMacroUi();
        UpdateControlAvailability();
        StatusDot.Fill = (Brush)FindResource("Brush.Good");
        ShowStatus(_settings.MacroLoop ? "Playing macro in a loop \u00B7 stop to end" : "Playing macro", true);
    }

    private void StopMacroPlayback()
    {
        if (!_macroPlayer.IsRunning) return;

        long loops = _macroPlayer.Loops;
        _macroPlayer.Stop();

        RefreshMacroUi();
        UpdateControlAvailability();
        StopUiTimerIfIdle();
        FaintStatusIfIdle();

        ShowStatus(loops > 0
            ? $"Macro stopped \u00B7 {loops} loop{(loops == 1 ? "" : "s")} played"
            : "Macro stopped", false);
    }

    private void MacroPlayer_Completed()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(MacroPlayer_Completed));
            return;
        }
        if (_shuttingDown) return;

        long loops = _macroPlayer.Loops;
        RefreshMacroUi();
        UpdateControlAvailability();
        StopUiTimerIfIdle();
        FaintStatusIfIdle();
        ShowStatus($"Macro finished \u00B7 {loops} loop{(loops == 1 ? "" : "s")} played", true);
    }

    private void MacroLoop_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _clickSyncing) return;

        bool on = TglMacroLoop.IsChecked == true;
        if (on && !HasMacroHotkey())
        {
            bool prev = _clickSyncing;
            _clickSyncing = true;
            try { TglMacroLoop.IsChecked = false; }
            finally { _clickSyncing = prev; }

            if (_settings.MacroLoop)
            {
                _settings.MacroLoop = false;
                Persist();
            }
            RefreshMacroUi();
            ShowStatus("Assign a macro hotkey before enabling Loop", false);
            return;
        }

        _settings.MacroLoop = on;
        Persist();
    }

    private void MacroClear_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning || _macroRecording || _macroPlayer.IsRunning || _visualPicking) return;
        if (_settings.MacroEvents.Count == 0) return;

        _settings.MacroEvents.Clear();
        RefreshMacroUi();
        UpdateControlAvailability();
        Persist();
        ShowStatus("Macro cleared", false);
    }

    // ----- start / stop --------------------------------------------------------

    private static ClickMode ParseClickMode(string? value) =>
        Enum.TryParse<ClickMode>(value, true, out var mode) && Enum.IsDefined(typeof(ClickMode), mode)
            ? mode : ClickMode.Single;

    private static ClickStopMode ParseClickStopMode(string? value) =>
        Enum.TryParse<ClickStopMode>(value, true, out var mode) && Enum.IsDefined(typeof(ClickStopMode), mode)
            ? mode : ClickStopMode.Infinite;

    private static ClickTargetMode ParseClickTargetMode(string? value) =>
        Enum.TryParse<ClickTargetMode>(value, true, out var mode) && Enum.IsDefined(typeof(ClickTargetMode), mode)
            ? mode : ClickTargetMode.Cursor;

    private ClickRunConfig BuildClickRunConfig()
    {
        var s = _settings;
        var mode = ParseClickMode(s.ClickMode);
        var stopMode = ParseClickStopMode(s.ClickStopMode);
        if (mode == ClickMode.Hold && stopMode == ClickStopMode.Clicks)
            stopMode = ClickStopMode.Infinite;
        if (mode == ClickMode.Hold)
            stopMode = stopMode == ClickStopMode.Timer ? ClickStopMode.Timer : ClickStopMode.Infinite;

        return new ClickRunConfig
        {
            IntervalMs = s.ClickIntervalMs,
            JitterMs = s.JitterMs,
            HoldMs = s.ClickDurationMs,
            Mode = mode,
            Button = s.ClickButton switch
            {
                "Right" => MouseButtonKind.Right,
                "Middle" => MouseButtonKind.Middle,
                _ => MouseButtonKind.Left
            },
            TargetMode = ParseClickTargetMode(s.ClickTargetMode),
            FixedX = s.ClickFixedX,
            FixedY = s.ClickFixedY,
            Points = s.ClickPoints.Select(p => new ClickPoint(p.X, p.Y)).ToList(),
            StopMode = stopMode,
            StopAfterClicks = s.ClickStopCount,
            StopAfterMs = s.ClickStopAfterMs,
            StartDelayMs = s.ClickStartDelayMs,
            PositionJitterPx = s.ClickPosJitterPx,
            HoldJitterPct = s.ClickHoldJitterPct,
            Visual = new VisualCondition
            {
                Mode = s.VisualMode,
                X = s.VisualX,
                Y = s.VisualY,
                ColorHex = s.VisualColor,
                TolerancePct = s.VisualTolerancePct,
                ImagePath = s.VisualImagePath,
                RegionX = s.VisualRegionX,
                RegionY = s.VisualRegionY,
                RegionW = s.VisualRegionW,
                RegionH = s.VisualRegionH,
                ScanMs = s.VisualScanMs
            }
        };
    }

    private void ClickToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_clicker.IsRunning) StopClicking();
        else StartClicking();
    }

    private void StartClicking()
    {
        if (_clicker.IsRunning || _shuttingDown) return;

        if (_macroRecording || _macroPlayer.IsRunning)
        {
            ShowStatus("Stop the macro before starting the clicker", false);
            return;
        }
        if (_visualPicking)
        {
            ShowStatus("Finish sampling the screen colour first", false);
            return;
        }
        if (_windowPickerOpen) return;

        var s = _settings;

        if (s.ClickTargetMode == "Sequence" && s.ClickPoints.Count == 0)
        {
            ShowStatus("Pick at least one target for Sequence mode", false);
            return;
        }

        if (s.VisualMode == "Pixel" && !VisualProbe.TryParseColor(s.VisualColor, out _, out _, out _))
        {
            ShowStatus("Enter a pixel colour like #FFAA00", false);
            return;
        }

        if (s.VisualMode == "Image")
        {
            if (string.IsNullOrWhiteSpace(s.VisualImagePath) || !File.Exists(s.VisualImagePath))
            {
                ShowStatus("Choose an image file for the visual trigger", false);
                return;
            }

            var probe = new VisualProbe(new VisualCondition
            {
                Mode = "Image",
                ImagePath = s.VisualImagePath,
                RegionW = s.VisualRegionW,
                RegionH = s.VisualRegionH
            });
            if (!probe.IsReady)
            {
                ShowStatus("That image could not be read \u2014 use PNG, JPG or BMP", false);
                return;
            }
        }

        ClickCountText.Text = "0";
        ClickElapsedText.Text = "0.0 s";

        if (!_clicker.Start(BuildClickRunConfig()))
        {
            ShowStatus("The clicker is already running", false);
            return;
        }

        _uiTimer.Start();
        SetClickToggle(true);
        UpdateControlAvailability();
        RefreshClickPhase();
        StatusDot.Fill = (Brush)FindResource("Brush.Good");

        string target = s.ClickTargetMode switch
        {
            "Fixed" => $"at fixed ({s.ClickFixedX}, {s.ClickFixedY})",
            "Sequence" => $"across {s.ClickPoints.Count} target{(s.ClickPoints.Count == 1 ? "" : "s")}",
            _ => "at the cursor"
        };
        string trigger = s.VisualMode == "Off" ? "" : " \u00B7 visual trigger on";

        if (s.ClickMode == "Hold")
            ShowStatus($"Holding {s.ClickButton} {target}{trigger}", true);
        else
            ShowStatus($"Clicking every {FormatIntervalValue(s.ClickIntervalMs, s.ClickIntervalUnit)} {UnitLabel(s.ClickIntervalUnit)} {target}{trigger}", true);
    }

    private void StopClicking()
    {
        if (!_clicker.IsRunning) return;

        _clicker.Stop();
        SetClickToggle(false);
        RefreshClickPhase();
        UpdateControlAvailability();
        StopUiTimerIfIdle();
        FaintStatusIfIdle();

        long count = _clicker.Count;
        ShowStatus($"Stopped after {count:N0} click{(count == 1 ? "" : "s")}", false);
    }

    /// <summary>The engine stopped by itself because a click or time limit was reached.</summary>
    private void Clicker_Completed()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(Clicker_Completed));
            return;
        }
        if (_shuttingDown) return;

        long count = _clicker.Count;
        _clicker.Stop();

        SetClickToggle(false);
        RefreshClickPhase();
        UpdateControlAvailability();
        StopUiTimerIfIdle();
        FaintStatusIfIdle();

        string why;
        if (_settings.ClickMode == "Hold")
            why = $"Hold released \u00B7 {FormatSeconds(_settings.ClickStopAfterMs)} s elapsed";
        else if (_settings.ClickStopMode == "Timer")
            why = $"Time limit reached \u00B7 {count:N0} click{(count == 1 ? "" : "s")} sent";
        else
            why = $"Finished \u00B7 {count:N0} click{(count == 1 ? "" : "s")} sent";
        ShowStatus(why, true);
    }

    private void SetClickToggle(bool running)
    {
        ActionToggle.SetIsActive(ClickToggleBtn, running);
        ClickStateText.Text = running ? "Running" : "Idle";
        ClickStateText.Foreground = (Brush)FindResource(running ? "Brush.Good" : "Brush.Muted");
    }

    private void StopEverything()
    {
        StopClicking();
        PauseTyping(announce: false);
        _holder.Stop();
        if (_macroRecording) FinishMacroRecording(restoreWindow: false);
        StopMacroPlayback();
    }

    private void FaintStatusIfIdle()
    {
        if (!AnyEngineActive) StatusDot.Fill = (Brush)FindResource("Brush.Faint");
    }

    private void StopUiTimerIfIdle()
    {
        if (_clicker.IsRunning || _macroPlayer.IsRunning || _macroRecording ||
            _typer.IsRunning || _holder.IsRunning || _power.IsRunning)
            return;
        _uiTimer.Stop();
    }

    private void UpdateClickerReadouts()
    {
        ClickCountText.Text = _clicker.Count.ToString("N0");
        ClickElapsedText.Text = $"{_clicker.ActiveElapsedMs / 1000.0:0.0} s";

        if (!_clicker.IsRunning) return;

        string text = _clicker.InStartDelay
            ? $"Start delay \u00B7 waiting {FormatSeconds(_settings.ClickStartDelayMs)} s before the first click"
            : _clicker.WaitingForVisual
                ? "Waiting for the visual trigger\u2026"
                : _clicker.IsHolding
                    ? "Holding the button down\u2026"
                    : BuildClickPhaseText();

        if (ClickPhaseText.Text != text) ClickPhaseText.Text = text;
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        UpdateClickerReadouts();
        TypeSentText.Text = $"{_typer.SentCount} sent";
        HolderElapsedText.Text = $"{_holder.HeldMs / 1000.0:0.0} s";
        if (_power.IsRunning) UpdateShutdownReadouts();

        if (_macroRecording)
        {
            MacroInfoText.Text = $"Recording \u00B7 {_macroRecorder.Events.Count:N0} events";
        }
        else if (_macroPlayer.IsRunning)
        {
            MacroStateText.Text = _macroPlayer.Loops > 0
                ? $"Playing \u00B7 loop {_macroPlayer.Loops + 1}" : "Playing";
            MacroSubText.Text = MacroProgressText();
        }

        StopUiTimerIfIdle();
    }


// ------------------------------------------------------------------ auto typer

    private void TypeDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _settings.MessageDelayMs = (int)Math.Round(e.NewValue);
        RefreshDelayLabels();
        Persist();
    }

    private void RefreshDelayLabels()
    {
        int ms = Math.Max(50, _settings.MessageDelayMs);
        TypeDelayValue.Text = (ms / 1000.0).ToString("0.0");
        TypeRateText.Text = $"{(60_000.0 / ms):0.#} / min";

        _syncing = true;
        TypeDelayBox.Text = (ms / 1000.0).ToString("0.###");
        _syncing = false;
    }

    private void TypeDelayBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _syncing) return;
        if (!double.TryParse(TypeDelayBox.Text.Trim(), out double seconds)) return;

        int ms = (int)Math.Clamp(Math.Round(seconds * 1000.0), 200, 30000);
        _settings.MessageDelayMs = ms;

        _syncing = true;
        TypeDelaySlider.Value = ms;
        _syncing = false;

        // Leave the field exactly as typed; only the hero/rate readouts follow.
        TypeDelayValue.Text = (ms / 1000.0).ToString("0.0");
        TypeRateText.Text = $"{(60_000.0 / ms):0.#} / min";
        Persist();
    }

    private void TypeJitter_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = TglTypeJitter.IsChecked == true;
        TypeJitterRow.IsEnabled = on;
        TypeJitterRow.Opacity = on ? 1 : 0.45;

        if (on)
        {
            int ms = TypeJitterSlider.Value < 1 ? 50 : (int)Math.Round(TypeJitterSlider.Value);
            _settings.TypingJitterMs = ms;

            _syncing = true;
            TypeJitterSlider.Value = ms;
            TypeJitterBox.Text = ms.ToString();
            _syncing = false;
        }
        else
        {
            _settings.TypingJitterMs = 0;
        }

        Persist();
    }

    private void TypeJitterSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _syncing) return;
        int ms = (int)Math.Round(e.NewValue);

        _syncing = true;
        TypeJitterBox.Text = ms.ToString();
        _syncing = false;

        if (TglTypeJitter.IsChecked == true)
        {
            _settings.TypingJitterMs = Math.Max(1, ms);
            Persist();
        }
    }

    private void TypeJitterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _syncing) return;
        if (!int.TryParse(TypeJitterBox.Text.Trim(), out int ms)) return;

        ms = Math.Clamp(ms, 0, 1000);

        _syncing = true;
        if (TypeJitterBox.Text.Trim() != ms.ToString()) TypeJitterBox.Text = ms.ToString();
        TypeJitterSlider.Value = ms;
        _syncing = false;

        if (TglTypeJitter.IsChecked == true)
        {
            _settings.TypingJitterMs = Math.Max(1, ms);
            Persist();
        }
    }

    private void TypeCharBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _syncing) return;
        if (!int.TryParse(TypeCharBox.Text.Trim(), out int ms)) return;
        _settings.TypingCharDelayMs = Math.Clamp(ms, 0, 2000);

        _syncing = true;
        TypeCharSlider.Value = Math.Clamp(_settings.TypingCharDelayMs, 0, 500);
        _syncing = false;
        Persist();
    }

    private void TypeCharSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _syncing) return;
        int ms = (int)Math.Round(e.NewValue);
        _settings.TypingCharDelayMs = Math.Clamp(ms, 0, 2000);

        _syncing = true;
        TypeCharBox.Text = ms.ToString();
        _syncing = false;
        Persist();
    }

    private void TypeRepeatBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _syncing) return;
        if (!int.TryParse(TypeRepeatBox.Text.Trim(), out int loops)) return;
        _settings.TypingRepeatCount = Math.Clamp(loops, 1, 100_000);
        Persist();
    }

    private void Infinite_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.TypingInfinite = TglInfinite.IsChecked == true;
        TypeRepeatBox.IsEnabled = !_settings.TypingInfinite;
        TypeRepeatBox.Opacity = _settings.TypingInfinite ? 0.45 : 1;
        Persist();
    }

    private void Typer_Completed()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            RefreshTypeUi();
            if (_typer.IsRunning || _typer.IsPaused) return;
            FaintStatusIfIdle();
            ShowStatus($"Typing finished \u00B7 {_typer.SentCount} sent", true);
        }));
    }

    private void Order_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not System.Windows.Controls.Primitives.ToggleButton tb) return;
        if (tb.Tag is not string mode) return;

        _settings.OrderMode = mode;
        OrderTop.IsChecked = mode == "Top → Bottom";
        OrderBottom.IsChecked = mode == "Bottom → Top";
        OrderRandom.IsChecked = mode == "Random";
        OrderSelected.IsChecked = mode == "Selected only";
        Persist();
    }

    private void Option_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        _settings.EnterAfterMessage = TglEnter.IsChecked == true;
        _settings.MinimizeToTray = TglTray.IsChecked == true;
        _settings.AlwaysOnTop = TglTopmost.IsChecked == true;
        _settings.StartMinimized = TglStartMin.IsChecked == true;

        Topmost = _settings.AlwaysOnTop;
        Persist();
    }

    private void TypeToggle_Click(object sender, RoutedEventArgs e) => ToggleTyping();

    private void TypeReset_Click(object sender, RoutedEventArgs e) => ResetTyping();

    private void LineBreak_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.LineBreakShiftEnter = TglLineBreak.IsChecked == true;
        _typer.LineBreakShiftEnter = _settings.LineBreakShiftEnter;
        RefreshLineBreakUi();
        Persist();
    }

    private void RefreshLineBreakUi()
    {
        if (LineBreakHint is null) return;
        bool shiftEnter = TglLineBreak.IsChecked == true;
        LineBreakHint.Text = shiftEnter
            ? "Shift+Enter = new line (no send)"
            : "Enter = sends message";
        TglLineBreak.ToolTip = shiftEnter
            ? "On: line breaks press Shift+Enter and drop to a new line without sending"
            : "Off: line breaks press Enter and behave like a new message";
    }

    private void ToggleTyping()
    {
        if (_typer.IsRunning) PauseTyping();
        else if (_typer.IsPaused) ResumeTyping();
        else StartTyping();
    }

    private void StartTyping()
    {
        if (_typer.IsRunning || _typer.IsPaused) return;
        if (_messages.Count == 0)
        {
            ShowStatus("Add at least one message first", false);
            return;
        }

        var order = _settings.OrderMode switch
        {
            "Bottom → Top" => TypeOrder.BottomToTop,
            "Random" => TypeOrder.Random,
            "Selected only" => TypeOrder.SelectedOnly,
            _ => TypeOrder.TopToBottom
        };

        bool started = _typer.Start(_messages.ToList(), _settings.TypingCharDelayMs, _settings.MessageDelayMs,
                                    _settings.TypingJitterMs, order,
                                    TglEnter.IsChecked == true, MsgList.SelectedIndex,
                                    _settings.TypingRepeatCount, _settings.TypingInfinite,
                                    TglLineBreak.IsChecked == true);
        if (!started)
        {
            ShowStatus("Add at least one message first", false);
            return;
        }

        _uiTimer.Start();
        RefreshTypeUi();
        StatusDot.Fill = (Brush)FindResource("Brush.Good");
        ShowStatus($"Typing \u00B7 {_settings.OrderMode}", true);
    }

    private void PauseTyping(bool announce = true)
    {
        if (!_typer.IsRunning) return;

        bool paused = _typer.Pause();
        RefreshTypeUi();
        if (!paused)
        {
            // The run finished on its own before Pause could freeze it.
            FaintStatusIfIdle();
            return;
        }

        StopUiTimerIfIdle();
        FaintStatusIfIdle();
        if (announce) ShowStatus($"Paused \u00B7 {_typer.SentCount} sent", false);
    }

    private void ResumeTyping()
    {
        if (!_typer.IsPaused) return;

        if (!_typer.Resume())
        {
            RefreshTypeUi();
            return;
        }

        _uiTimer.Start();
        RefreshTypeUi();
        StatusDot.Fill = (Brush)FindResource("Brush.Good");
        ShowStatus($"Resumed \u00B7 {_typer.SentCount} sent", true);
    }

    private void ResetTyping(bool announce = true)
    {
        bool changed = _typer.Reset();
        RefreshTypeUi();
        StopUiTimerIfIdle();
        FaintStatusIfIdle();
        if (announce && changed) ShowStatus("Reset \u00B7 ready to start from the beginning", false);
    }

    private void RefreshTypeUi()
    {
        if (TypeToggleBtn is null) return;

        bool running = _typer.IsRunning;
        bool paused = _typer.IsPaused;

        string toggleKey = HotkeyBinding.Parse(_settings.HotkeyTypeToggle).Display;
        string resetKey = HotkeyBinding.Parse(_settings.HotkeyTypeReset).Display;
        string suffix = toggleKey == "None" ? "" : $" ({toggleKey})";

        string runningLabel = $"Pause{suffix}";
        ActionToggle.SetIsActive(TypeToggleBtn, running);
        ActionToggle.SetActiveContent(TypeToggleBtn, runningLabel);
        TypeToggleBtn.Content = running ? runningLabel
            : paused ? $"Resume{suffix}"
            : $"Start{suffix}";

        TypeResetBtn.IsEnabled = running || paused;
        TypeResetBtn.ToolTip = resetKey == "None"
            ? "Reset typing to the beginning"
            : $"Reset typing to the beginning ({resetKey})";

        TypeStateText.Text = running ? "Running" : paused ? "Paused" : "Idle";
        TypeStateText.Foreground = (Brush)FindResource(running ? "Brush.Good" : paused ? "Brush.Text" : "Brush.Muted");
        TypeSentText.Text = $"{_typer.SentCount} sent";

        TypeHotkeyChip.Text = toggleKey;
        TypeResetHotkeyChip.Text = resetKey;
        TypeHotkeyHint.Text = toggleKey == "None" ? "no shortcut assigned" : "start / pause / resume";
        TypeResetHint.Text = resetKey == "None" ? "no shortcut assigned" : "clears the saved spot";
    }

    // ------------------------------------------------------------------ holder

    private void ApplyHolderToUi()
    {
        HolderMouseMode.IsChecked = _settings.HolderTargetMode != "Key";
        HolderKeyMode.IsChecked = _settings.HolderTargetMode == "Key";

        HolderBtnLeft.IsChecked = _settings.HolderButton == "Left";
        HolderBtnRight.IsChecked = _settings.HolderButton == "Right";
        HolderBtnMiddle.IsChecked = _settings.HolderButton == "Middle";

        bool timed = _settings.HolderMode == "Timed";
        HolderModeUntil.IsChecked = !timed;
        HolderModeTimed.IsChecked = timed;

        HolderUnitMs.IsChecked = !_settings.HolderUseSeconds;
        HolderUnitS.IsChecked = _settings.HolderUseSeconds;

        HolderKeyBox.Text = string.IsNullOrWhiteSpace(_settings.HolderKey) || _settings.HolderKey == "None"
            ? "None"
            : _settings.HolderKey;

        RefreshHolderPanels();
        RefreshHolderDuration();
        RefreshHolderTargetLabel();
    }

    private void RefreshHolderPanels()
    {
        bool mouse = _settings.HolderTargetMode != "Key";
        HolderMousePanel.Visibility = mouse ? Visibility.Visible : Visibility.Collapsed;
        HolderKeyPanel.Visibility = mouse ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshHolderDuration()
    {
        bool timed = _settings.HolderMode == "Timed";
        HolderDurationPanel.IsEnabled = timed;
        HolderDurationPanel.Opacity = timed ? 1 : 0.45;

        int ms = Math.Clamp(_settings.HolderDurationMs, 100, 30_000);
        _syncing = true;
        HolderDurationBox.Text = _settings.HolderUseSeconds
            ? (ms / 1000.0).ToString("0.###")
            : ms.ToString();
        HolderDurationSlider.Value = Math.Clamp(ms, 100, 30_000);
        _syncing = false;
    }

    private void RefreshHolderTargetLabel()
    {
        HolderTargetText.Text = _settings.HolderTargetMode == "Key"
            ? (string.IsNullOrWhiteSpace(_settings.HolderKey) || _settings.HolderKey == "None"
                ? "No key"
                : _settings.HolderKey)
            : $"{_settings.HolderButton} click";
    }

    private void HolderTarget_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not System.Windows.Controls.Primitives.ToggleButton tb) return;
        if (tb.Tag is not string mode) return;

        _settings.HolderTargetMode = mode;
        HolderMouseMode.IsChecked = mode == "Mouse";
        HolderKeyMode.IsChecked = mode == "Key";
        RefreshHolderPanels();
        RefreshHolderTargetLabel();
        Persist();
    }

    private void HolderButton_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not System.Windows.Controls.Primitives.ToggleButton tb) return;
        if (tb.Tag is not string button) return;

        _settings.HolderButton = button;
        HolderBtnLeft.IsChecked = button == "Left";
        HolderBtnRight.IsChecked = button == "Right";
        HolderBtnMiddle.IsChecked = button == "Middle";
        RefreshHolderTargetLabel();
        Persist();
    }

    private void HolderMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not System.Windows.Controls.Primitives.ToggleButton tb) return;
        if (tb.Tag is not string mode) return;

        _settings.HolderMode = mode;
        HolderModeUntil.IsChecked = mode == "Until stopped";
        HolderModeTimed.IsChecked = mode == "Timed";
        RefreshHolderDuration();
        Persist();
    }

    private void HolderUnit_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not System.Windows.Controls.Primitives.ToggleButton tb) return;
        if (tb.Tag is not string unit) return;

        _settings.HolderUseSeconds = unit == "s";
        HolderUnitMs.IsChecked = !_settings.HolderUseSeconds;
        HolderUnitS.IsChecked = _settings.HolderUseSeconds;
        RefreshHolderDuration();
        Persist();
    }

    private void HolderDurationBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _syncing) return;
        if (!double.TryParse(HolderDurationBox.Text.Trim(), out double value)) return;

        double ms = _settings.HolderUseSeconds ? value * 1000.0 : value;
        int clamped = (int)Math.Clamp(ms, 100, 30_000);
        _settings.HolderDurationMs = clamped;

        _syncing = true;
        HolderDurationSlider.Value = clamped;
        _syncing = false;
        Persist();
    }

    private void HolderDurationSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _syncing) return;
        _settings.HolderDurationMs = (int)Math.Round(e.NewValue);
        RefreshHolderDuration();
        Persist();
    }

    private void HolderToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_holder.IsRunning) _holder.Stop();
        else StartHolder();
    }

    private void StartHolder()
    {
        if (_holder.IsRunning) return;

        bool isMouse = _settings.HolderTargetMode != "Key";
        var button = _settings.HolderButton switch
        {
            "Right" => MouseButtonKind.Right,
            "Middle" => MouseButtonKind.Middle,
            _ => MouseButtonKind.Left
        };

        ushort vk = 0;
        if (!isMouse)
        {
            var key = HotkeyBinding.ParseKey(_settings.HolderKey);
            if (key == Key.None)
            {
                ShowStatus("Pick a key to hold first", false);
                return;
            }

            vk = (ushort)KeyInterop.VirtualKeyFromKey(key);
            if (vk == 0)
            {
                ShowStatus("That key cannot be held", false);
                return;
            }
        }

        int timed = _settings.HolderMode == "Timed"
            ? Math.Clamp(_settings.HolderDurationMs, 100, 30_000)
            : 0;

        _holder.Start(isMouse, button, vk, timed);
        _uiTimer.Start();
        SetHolderToggle(true);
        StatusDot.Fill = (Brush)FindResource("Brush.Good");
        ShowStatus(timed > 0
            ? $"Holding for {timed} ms"
            : "Holding · toggle again to release", true);
    }

    private void SetHolderToggle(bool running)
    {
        ActionToggle.SetIsActive(HolderToggleBtn, running);
        HolderStateText.Text = running ? "Holding" : "Idle";
        HolderStateText.Foreground = (Brush)FindResource(running ? "Brush.Good" : "Brush.Muted");
    }

    private void Holder_Finished()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SetHolderToggle(false);
            FaintStatusIfIdle();
            ShowStatus($"Holder released · {_holder.HeldMs / 1000.0:0.0} s", false);
        }));
    }

    // ------------------------------------------------------------------ shutdown timer

    private static PowerAction ParsePowerAction(string? value) =>
        Enum.TryParse<PowerAction>(value, true, out var action) && Enum.IsDefined(action)
            ? action
            : PowerAction.Shutdown;

    private PowerAction CurrentShutdownAction => ParsePowerAction(_settings.ShutdownAction);

    /// <summary>Total countdown configured by the hours / minutes / seconds fields.</summary>
    private int CurrentShutdownSeconds() =>
        Math.Clamp(_settings.ShutdownHours, 0, 99) * 3600
        + Math.Clamp(_settings.ShutdownMinutes, 0, 59) * 60
        + Math.Clamp(_settings.ShutdownSeconds, 0, 59);

    private static string ShutdownActionLabel(PowerAction action) => action switch
    {
        PowerAction.Restart => "Restart",
        PowerAction.Hibernate => "Hibernate",
        PowerAction.Sleep => "Sleep",
        PowerAction.Logout => "Logout",
        PowerAction.Lock => "Lock",
        _ => "Shutdown"
    };

    private static string ShutdownUntilTextFor(PowerAction action) => action switch
    {
        PowerAction.Restart => "until restart",
        PowerAction.Hibernate => "until hibernation",
        PowerAction.Sleep => "until sleep",
        PowerAction.Logout => "until log out",
        PowerAction.Lock => "until lock",
        _ => "until shutdown"
    };

    private static string FormatCountdown(TimeSpan span)
    {
        long total = (long)Math.Ceiling(Math.Max(0, span.TotalSeconds));
        long h = total / 3600, m = total % 3600 / 60, s = total % 60;
        return $"{h:00}:{m:00}:{s:00}";
    }

    private void ApplyShutdownToUi()
    {
        _shutdownSyncing = true;
        ShutdownHoursBox.Text = Math.Clamp(_settings.ShutdownHours, 0, 99).ToString();
        ShutdownMinutesBox.Text = Math.Clamp(_settings.ShutdownMinutes, 0, 59).ToString();
        ShutdownSecondsBox.Text = Math.Clamp(_settings.ShutdownSeconds, 0, 59).ToString();
        TglShutdownGraceful.IsChecked = _settings.ShutdownGraceful;
        TglShutdownSleep.IsChecked = _settings.ShutdownPreventSleep;
        RefreshShutdownActionChecks();
        _shutdownSyncing = false;

        SetShutdownRunning(false);
        UpdateShutdownReadouts();
    }

    private void RefreshShutdownActionChecks()
    {
        var action = _power.IsRunning ? _power.Action : CurrentShutdownAction;
        ShutdownActShutdown.IsChecked = action == PowerAction.Shutdown;
        ShutdownActRestart.IsChecked = action == PowerAction.Restart;
        ShutdownActHibernate.IsChecked = action == PowerAction.Hibernate;
        ShutdownActSleep.IsChecked = action == PowerAction.Sleep;
        ShutdownActLogout.IsChecked = action == PowerAction.Logout;
        ShutdownActLock.IsChecked = action == PowerAction.Lock;
    }

    /// <summary>Draws the hero countdown, its label and the right-hand summary.</summary>
    private void UpdateShutdownReadouts()
    {
        if (ShutdownCountdownText is null) return;

        bool running = _power.IsRunning;
        var action = running ? _power.Action : CurrentShutdownAction;
        TimeSpan span = running ? _power.Remaining : TimeSpan.FromSeconds(CurrentShutdownSeconds());

        ShutdownCountdownText.Text = FormatCountdown(span);
        ShutdownUntilText.Text = ShutdownUntilTextFor(action);
        ShutdownActionText.Text = ShutdownActionLabel(action);
        ShutdownAtText.Text = running && _power.EndsAt is DateTime endsAt
            ? endsAt.ToString("HH:mm:ss")
            : "—";
    }

    private void SetShutdownRunning(bool running)
    {
        ActionToggle.SetIsActive(ShutdownToggleBtn, running);
        System.Windows.Automation.AutomationProperties.SetName(
            ShutdownToggleBtn, running ? "Cancel countdown" : "Start countdown");
        ShutdownStateText.Text = running ? "Counting down" : "Idle";
        ShutdownStateText.Foreground = (Brush)FindResource(running ? "Brush.Good" : "Brush.Muted");

        // The chosen action and duration lock while the countdown runs; the
        // options stay live so grace mode / sleep prevention can still change.
        ShutdownActionPanel.IsEnabled = !running;
        ShutdownActionPanel.Opacity = running ? 0.5 : 1;
        ShutdownInputPanel.IsEnabled = !running;
        ShutdownInputPanel.Opacity = running ? 0.5 : 1;
    }

    private void ShutdownAction_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || _shutdownSyncing) return;
        if (sender is not ToggleButton tb || tb.Tag is not string tag) return;
        if (!Enum.TryParse<PowerAction>(tag, true, out var action) || !Enum.IsDefined(action)) return;

        _settings.ShutdownAction = action.ToString();
        _shutdownSyncing = true;
        RefreshShutdownActionChecks();
        _shutdownSyncing = false;

        UpdateShutdownReadouts();
        Persist();
    }

    /// <summary>Clicking the already-selected segment must not leave the group empty.</summary>
    private void ShutdownAction_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_loading || _shutdownSyncing) return;
        Dispatcher.BeginInvoke(new Action(RefreshShutdownActionChecks), DispatcherPriority.Input);
    }

    private void ShutdownOptions_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _shutdownSyncing) return;

        _settings.ShutdownGraceful = TglShutdownGraceful.IsChecked == true;
        _settings.ShutdownPreventSleep = TglShutdownSleep.IsChecked == true;

        // Changes apply to a countdown that is already running.
        if (_power.IsRunning)
        {
            _power.SetGraceful(_settings.ShutdownGraceful);
            _power.SetSleepPrevention(_settings.ShutdownPreventSleep);
        }

        Persist();
    }

    private static int ReadShutdownBox(TextBox box, int fallback, int max) =>
        int.TryParse(box.Text.Trim(), out int value) ? Math.Clamp(value, 0, max) : fallback;

    private void ShutdownTimeBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _shutdownSyncing) return;
        if (sender is not TextBox box) return;

        int max = ReferenceEquals(box, ShutdownHoursBox) ? 99 : 59;
        string trimmed = box.Text.Trim();
        if (!int.TryParse(trimmed, out int value)) return;
        value = Math.Clamp(value, 0, max);

        if (trimmed != value.ToString())
        {
            _shutdownSyncing = true;
            box.Text = value.ToString();
            box.CaretIndex = box.Text.Length;
            _shutdownSyncing = false;
        }

        _settings.ShutdownHours = ReadShutdownBox(ShutdownHoursBox, _settings.ShutdownHours, 99);
        _settings.ShutdownMinutes = ReadShutdownBox(ShutdownMinutesBox, _settings.ShutdownMinutes, 59);
        _settings.ShutdownSeconds = ReadShutdownBox(ShutdownSecondsBox, _settings.ShutdownSeconds, 59);

        UpdateShutdownReadouts();
        Persist();
    }

    /// <summary>Leaving an empty or non-numeric time field restores the last valid value.</summary>
    private void ShutdownTimeBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox box) return;

        int max = ReferenceEquals(box, ShutdownHoursBox) ? 99 : 59;
        int fallback = ReferenceEquals(box, ShutdownHoursBox) ? _settings.ShutdownHours
            : ReferenceEquals(box, ShutdownMinutesBox) ? _settings.ShutdownMinutes
            : _settings.ShutdownSeconds;

        int value = int.TryParse(box.Text.Trim(), out int typed) ? Math.Clamp(typed, 0, max) : fallback;
        if (box.Text.Trim() == value.ToString()) return;

        _shutdownSyncing = true;
        box.Text = value.ToString();
        _shutdownSyncing = false;
    }

    private void ShutdownPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _power.IsRunning) return;
        if (sender is not Button button || button.Tag is not string tag || !int.TryParse(tag, out int totalSeconds)) return;

        totalSeconds = Math.Clamp(totalSeconds, 1, 99 * 3600 + 59 * 60 + 59);
        _settings.ShutdownHours = totalSeconds / 3600;
        _settings.ShutdownMinutes = totalSeconds % 3600 / 60;
        _settings.ShutdownSeconds = totalSeconds % 60;

        _shutdownSyncing = true;
        ShutdownHoursBox.Text = _settings.ShutdownHours.ToString();
        ShutdownMinutesBox.Text = _settings.ShutdownMinutes.ToString();
        ShutdownSecondsBox.Text = _settings.ShutdownSeconds.ToString();
        _shutdownSyncing = false;

        UpdateShutdownReadouts();
        Persist();
    }

    private void ShutdownToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_power.IsRunning) StopShutdownCountdown();
        else StartShutdownCountdown();
    }

    private void StartShutdownCountdown()
    {
        if (_power.IsRunning) return;

        int total = CurrentShutdownSeconds();
        if (total <= 0)
        {
            ShowStatus("Set a countdown duration first", false);
            return;
        }

        var action = CurrentShutdownAction;
        _power.Start(action,
                     TimeSpan.FromSeconds(total),
                     TglShutdownGraceful.IsChecked == true,
                     TglShutdownSleep.IsChecked == true);

        _uiTimer.Start();
        SetShutdownRunning(true);
        UpdateShutdownReadouts();
        StatusDot.Fill = (Brush)FindResource("Brush.Good");
        ShowStatus($"{ShutdownActionLabel(action)} in {FormatCountdown(TimeSpan.FromSeconds(total))}", true);
    }

    private void StopShutdownCountdown()
    {
        if (!_power.IsRunning) return;
        _power.Stop(); // Canceled handler restores the idle UI
    }

    private void Power_Canceled()
    {
        SetShutdownRunning(false);
        UpdateShutdownReadouts();
        FaintStatusIfIdle();
        ShowStatus("Countdown cancelled", false);
    }

    private void Power_Completed(PowerAction action, bool ok)
    {
        SetShutdownRunning(false);
        UpdateShutdownReadouts();
        if (!AnyEngineActive) StatusDot.Fill = (Brush)FindResource(ok ? "Brush.Good" : "Brush.Faint");

        if (!ok)
        {
            ShowStatus($"{ShutdownActionLabel(action)} failed — Windows refused it or an app blocked it", false);
            return;
        }

        ShowStatus(action == PowerAction.Lock ? "Workstation locked" : $"{ShutdownActionLabel(action)} requested", true);
    }

    // ------------------------------------------------------------------ messages

    private void UpdateMessageCount()
    {
        MsgCount.Text = _messages.Count == 1 ? "1 message" : $"{_messages.Count} messages";
    }

    private void MsgList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (MsgList.SelectedIndex >= 0) ResetTyping(false);
    }

    private void MsgList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => EditMessage_Click(sender, e);

    private void AddMessage_Click(object sender, RoutedEventArgs e)
    {
        _editorIndex = -1;
        EditorTitle.Text = "Add message";
        EditorInput.Text = string.Empty;
        EditorError.Text = string.Empty;
        UpdateEditorHeightLimit();
        EditorOverlay.Visibility = Visibility.Visible;
        EditorInput.Focus();
    }

    private void EditMessage_Click(object sender, RoutedEventArgs e)
    {
        if (MsgList.SelectedIndex < 0)
        {
            ShowStatus("Select a message to edit first", false);
            return;
        }

        _editorIndex = MsgList.SelectedIndex;
        EditorTitle.Text = "Edit message";
        EditorInput.Text = _messages[_editorIndex];
        EditorError.Text = string.Empty;
        UpdateEditorHeightLimit();
        EditorOverlay.Visibility = Visibility.Visible;
        EditorInput.Focus();
        EditorInput.SelectAll();
    }

    private void EditorOverlay_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (EditorOverlay.Visibility == Visibility.Visible) UpdateEditorHeightLimit();
    }

    /// <summary>
    /// Lets the message box grow with its content up to whatever still leaves
    /// the title, hint and Save/Cancel buttons inside the current window size.
    /// </summary>
    private void UpdateEditorHeightLimit()
    {
        if (EditorInput is null || ShellContent is null) return;
        double overlayHeight = ShellContent.ActualHeight;
        if (overlayHeight <= 0) return;

        double available = Math.Max(EditorMinHeight, overlayHeight - EditorChromeReserve);
        EditorInput.MaxHeight = Math.Min(EditorMaxHeight, available);
    }

    private void DeleteMessage_Click(object sender, RoutedEventArgs e)
    {
        if (MsgList.SelectedIndex < 0)
        {
            ShowStatus("Select a message to delete first", false);
            return;
        }

        int i = MsgList.SelectedIndex;
        ResetTyping(false);
        _messages.RemoveAt(i);
        _settings.Messages = _messages.ToList();
        UpdateMessageCount();
        Persist();
        ShowStatus("Message deleted", false);
    }

    private void ClearMessages_Click(object sender, RoutedEventArgs e)
    {
        if (_messages.Count == 0) return;
        ResetTyping(false);
        _messages.Clear();
        _settings.Messages = _messages.ToList();
        UpdateMessageCount();
        Persist();
        ShowStatus("All messages cleared", false);
    }

    private void EditorCancel_Click(object sender, RoutedEventArgs e)
    {
        EditorOverlay.Visibility = Visibility.Collapsed;
    }

    /// <summary>Enter saves, Shift+Enter inserts a line break, Esc cancels.</summary>
    private void EditorInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            EditorCancel_Click(sender, e);
            return;
        }

        if (e.Key == Key.Enter && (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) == 0)
        {
            e.Handled = true;
            EditorSave_Click(sender, e);
        }
    }

    private void EditorSave_Click(object sender, RoutedEventArgs e)
    {
        string text = EditorInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            EditorError.Text = "The message cannot be blank.";
            return;
        }

        ResetTyping(false);
        if (_editorIndex >= 0) _messages[_editorIndex] = text;
        else _messages.Add(text);

        _settings.Messages = _messages.ToList();
        UpdateMessageCount();
        Persist();
        EditorOverlay.Visibility = Visibility.Collapsed;
        ShowStatus(_editorIndex >= 0 ? "Message updated" : "Message added", true);
    }

    // ------------------------------------------------------------------ settings actions

    private void OpenConfig_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Directory);
            Process.Start(new ProcessStartInfo("explorer.exe", AppSettings.Directory) { UseShellExecute = true });
        }
        catch (Exception ex) { ShowStatus("Could not open folder: " + ex.Message, false); }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        var fresh = new AppSettings();
        StopClicking();
        ResetTyping(false);
        if (_macroRecording) FinishMacroRecording(restoreWindow: false);
        StopMacroPlayback();
        _settings.ResetClickSettings();
        _settings.MessageDelayMs = fresh.MessageDelayMs;
        _settings.TypingJitterMs = fresh.TypingJitterMs;
        _settings.OrderMode = fresh.OrderMode;
        _settings.EnterAfterMessage = fresh.EnterAfterMessage;
        _settings.LineBreakShiftEnter = fresh.LineBreakShiftEnter;
        _settings.TypingCharDelayMs = fresh.TypingCharDelayMs;
        _settings.TypingRepeatCount = fresh.TypingRepeatCount;
        _settings.TypingInfinite = fresh.TypingInfinite;
        _settings.HotkeyClickToggle = fresh.HotkeyClickToggle;
        _settings.HotkeyTypeToggle = fresh.HotkeyTypeToggle;
        _settings.HotkeyTypeReset = fresh.HotkeyTypeReset;
        _settings.HotkeyHolderToggle = fresh.HotkeyHolderToggle;
        _settings.HotkeyMacroToggle = fresh.HotkeyMacroToggle;
        _settings.HolderTargetMode = fresh.HolderTargetMode;
        _settings.HolderButton = fresh.HolderButton;
        _settings.HolderKey = fresh.HolderKey;
        _settings.HolderMode = fresh.HolderMode;
        _settings.HolderDurationMs = fresh.HolderDurationMs;
        _settings.HolderUseSeconds = fresh.HolderUseSeconds;
        _settings.MinimizeToTray = fresh.MinimizeToTray;
        _settings.AlwaysOnTop = fresh.AlwaysOnTop;
        _settings.StartMinimized = fresh.StartMinimized;
        _settings.ShutdownAction = fresh.ShutdownAction;
        _settings.ShutdownHours = fresh.ShutdownHours;
        _settings.ShutdownMinutes = fresh.ShutdownMinutes;
        _settings.ShutdownSeconds = fresh.ShutdownSeconds;
        _settings.ShutdownGraceful = fresh.ShutdownGraceful;
        _settings.ShutdownPreventSleep = fresh.ShutdownPreventSleep;
        _settings.GlassTheme = fresh.GlassTheme;
        _settings.GlassTintStrength = fresh.GlassTintStrength;

        if (_power.IsRunning) _power.Stop();
        ApplySettingsToUi();
        RegisterHotkeys();
        Persist();
        ShowStatus("Settings reset to defaults", true);
    }

    // ------------------------------------------------------------------ hotkeys

    private void HotkeyBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _capturingHotkey = true;
    }

    private void HotkeyBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _capturingHotkey = e.NewFocus is TextBox box && box.Tag is string tag
                           && (tag == "clickToggle" || tag == "typeToggle" || tag == "typeReset"
                               || tag == "holderToggle" || tag == "macroToggle" || tag == "holderKey");
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.Tag is not string slot) return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.None) return;

        // The Holder target is a single key, not a chord: bare modifiers and
        // Escape included.
        if (slot == "holderKey")
        {
            e.Handled = true;
            AssignHolderKey(key == Key.Escape ? "None" : HotkeyBinding.KeyName(key));
            return;
        }

        // A bare modifier only arms the chord; wait for the real key.
        if (key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;

        e.Handled = true;

        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            AssignHotkey(slot, "None");
            return;
        }

        var binding = HotkeyBinding.FromKey(key, Keyboard.Modifiers);
        if (binding.IsNone) return;

        AssignHotkey(slot, binding.Display);
    }

    private void HotkeyBox_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox box || box.Tag is not string slot) return;

        var pointer = e.ChangedButton switch
        {
            MouseButton.Middle => HotkeyPointer.Middle,
            MouseButton.XButton1 => HotkeyPointer.XButton1,
            MouseButton.XButton2 => HotkeyPointer.XButton2,
            _ => HotkeyPointer.None
        };

        if (pointer == HotkeyPointer.None) return;

        e.Handled = true;
        AssignHotkey(slot, pointer.ToString());
    }

    private void AssignHotkey(string slot, string value)
    {
        bool disabledLoop = false;
        bool stoppedLoop = false;

        switch (slot)
        {
            case "clickToggle": _settings.HotkeyClickToggle = value; break;
            case "typeToggle": _settings.HotkeyTypeToggle = value; break;
            case "typeReset": _settings.HotkeyTypeReset = value; break;
            case "holderToggle": _settings.HotkeyHolderToggle = value; break;
            case "macroToggle":
                _settings.HotkeyMacroToggle = value;

                // A loop must always have its stop hotkey. Clearing the macro
                // hotkey therefore disables Loop, and stops a running looping
                // playback right away instead of leaving it without an escape.
                if (HotkeyBinding.Parse(value).IsNone && _settings.MacroLoop)
                {
                    if (_macroPlayer.IsRunning)
                    {
                        StopMacroPlayback();
                        stoppedLoop = true;
                    }
                    _settings.MacroLoop = false;
                    disabledLoop = true;
                }
                break;
            default: return;
        }

        RegisterHotkeys();
        Persist();

        // End the capture so the freshly bound key is live immediately.
        _capturingHotkey = false;
        Keyboard.ClearFocus();

        string label = slot switch
        {
            "clickToggle" => "Clicker",
            "typeToggle" => "Typer",
            "typeReset" => "Typer reset",
            "holderToggle" => "Holder",
            _ => "Macro"
        };
        string display = HotkeyBinding.Parse(value).Display;

        if (display == "None")
        {
            ShowStatus(stoppedLoop
                ? "Loop stopped \u00B7 macro hotkey cleared \u00B7 Loop disabled"
                : disabledLoop
                    ? "Macro hotkey cleared \u00B7 Loop disabled"
                    : $"{label} hotkey cleared", true);
        }
        else if (_hotkeyNotice.Length == 0)
        {
            ShowStatus(slot == "typeReset" ? $"Typer reset on {display}" : $"{label} toggles on {display}", true);
        }
    }

    private void AssignHolderKey(string key)
    {
        _settings.HolderKey = key;
        HolderKeyBox.Text = string.IsNullOrWhiteSpace(key) ? "None" : key;
        RefreshHolderTargetLabel();
        Persist();

        _capturingHotkey = false;
        Keyboard.ClearFocus();

        ShowStatus(key == "None" ? "Holder key cleared" : $"Holder will hold {key}", true);
    }

    private bool RegisterHotkeys()
    {
        if (_hwnd == IntPtr.Zero || _hotkeys is null) return false;

        _hotkeys.UnregisterAll();
        var issues = new List<string>();

        if (!_hotkeys.TryRegister(HotkeyClickToggleId, _settings.HotkeyClickToggle,
                                  out _, out string clickError))
            issues.Add($"Clicker: {clickError}");

        if (!_hotkeys.TryRegister(HotkeyTypeToggleId, _settings.HotkeyTypeToggle,
                                  out _, out string typeError))
            issues.Add($"Typer: {typeError}");

        if (!_hotkeys.TryRegister(HotkeyTypeResetId, _settings.HotkeyTypeReset,
                                  out _, out string typeResetError))
            issues.Add($"Typer reset: {typeResetError}");

        if (!_hotkeys.TryRegister(HotkeyHolderToggleId, _settings.HotkeyHolderToggle,
                                  out _, out string holderError))
            issues.Add($"Holder: {holderError}");

        if (!_hotkeys.TryRegister(HotkeyMacroToggleId, _settings.HotkeyMacroToggle,
                                  out _, out string macroError))
            issues.Add($"Macro: {macroError}");

        RefreshHotkeyUi();

        _hotkeyNotice = string.Join("  ·  ", issues);
        if (_hotkeyNotice.Length > 0) ShowStatus(_hotkeyNotice, false);
        return issues.Count == 0;
    }

    private void RefreshHotkeyUi()
    {
        if (HkClickToggle is null) return;

        HkClickToggle.Text = HotkeyBinding.Parse(_settings.HotkeyClickToggle).Display;
        HkTypeToggle.Text = HotkeyBinding.Parse(_settings.HotkeyTypeToggle).Display;
        HkTypeReset.Text = HotkeyBinding.Parse(_settings.HotkeyTypeReset).Display;
        HkHolderToggle.Text = HotkeyBinding.Parse(_settings.HotkeyHolderToggle).Display;
        HkMacroToggle.Text = HotkeyBinding.Parse(_settings.HotkeyMacroToggle).Display;

        ClickHotkeyChip.Text = HkClickToggle.Text;
        TypeHotkeyChip.Text = HkTypeToggle.Text;
        TypeResetHotkeyChip.Text = HkTypeReset.Text;
        HolderHotkeyChip.Text = HkHolderToggle.Text;
        MacroHotkeyChip.Text = HkMacroToggle.Text;

        UpdateToggleLabels();
        RefreshMacroUi();
    }

    private void UpdateToggleLabels()
    {
        string click = HotkeyBinding.Parse(_settings.HotkeyClickToggle).Display;
        string holder = HotkeyBinding.Parse(_settings.HotkeyHolderToggle).Display;

        ClickToggleBtn.Content = click == "None" ? "Start" : $"Start ({click})";
        ActionToggle.SetActiveContent(ClickToggleBtn, click == "None" ? "Stop" : $"Stop ({click})");

        HolderToggleBtn.Content = holder == "None" ? "Start" : $"Start ({holder})";
        ActionToggle.SetActiveContent(HolderToggleBtn, holder == "None" ? "Stop" : $"Stop ({holder})");

        // The macro card is half-width, so the binding lives in its chip and
        // hint text rather than inside the button label (which would clip).
        MacroPlayBtn.Content = "Play";
        ActionToggle.SetActiveContent(MacroPlayBtn, "Stop");

        RefreshTypeUi();
    }

    private void OnHotkeyPressed(int id)
    {
        // While a hotkey field is focused the keystroke belongs to the capture
        // UI, not to the action it is currently bound to.
        if (_capturingHotkey) return;

        switch (id)
        {
            case HotkeyClickToggleId:
                if (_clicker.IsRunning) StopClicking();
                else StartClicking();
                break;

            case HotkeyTypeToggleId:
                ToggleTyping();
                break;

            case HotkeyTypeResetId:
                ResetTyping();
                break;

            case HotkeyHolderToggleId:
                if (_holder.IsRunning) _holder.Stop();
                else StartHolder();
                break;

            case HotkeyMacroToggleId:
                if (_macroRecording) FinishMacroRecording();
                else if (_macroPlayer.IsRunning) StopMacroPlayback();
                else ToggleMacroPlayback();
                break;
        }
    }

    private void UnregisterHotkeys()
    {
        _hotkeys?.Dispose();
        _hotkeys = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_HOTKEY = 0x0312;
        const int WM_GETMINMAXINFO = 0x0024;

        if (msg == WM_GETMINMAXINFO)
        {
            handled = Native.ConstrainToWorkArea(hwnd, lParam, MinWidth, MinHeight);
            return IntPtr.Zero;
        }

        if (msg == WM_HOTKEY)
        {
            _hotkeys?.Raise(wParam.ToInt32());
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ------------------------------------------------------------------ misc

    private void ShowStatus(string text, bool good)
    {
        StatusText.Text = text;
        if (good) StatusDot.Fill = (Brush)FindResource("Brush.Good");
        else if (!AnyEngineActive)
            StatusDot.Fill = (Brush)FindResource("Brush.Faint");
    }

    private void Persist()
    {
        if (_loading) return;
        _settings.Save();
        RefreshClickPhase();
    }
}

using System.Windows;
using System.Windows.Controls;
using ReLight.Core;
using ReLight.Services;

namespace ReLight;

/// <summary>
/// Program settings. Every change works at once (the main window reacts to <see cref="Applied"/>);
/// Save keeps it, Cancel or closing puts back what was there. Hotkeys are the exception: they are
/// switched off while the window is open (a new one could not be recorded otherwise) and count on closing.
/// </summary>
public partial class SettingsWindow : Window
{
    static readonly int[] BaudRates = [57600, 115200, 230400, 250000, 460800, 500000, 921600, 1000000];

    readonly AppSettings _settings;
    readonly (string language, bool autostart, bool startMin, bool closeTray, bool autoUpdate, string theme, int baud, string order, int fps, int depth, bool wled, string? wledHost) _before;
    bool _loading = true, _saved;

    /// <summary>Called after every change.</summary>
    public event Action? Applied;

    /// <summary>The "Layout" link in the WLED explanation: the main window opens its layout setup over the given window.</summary>
    public event Action<Window>? LayoutRequested;

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();

        LanguageBox.Items.Add("Русский");
        LanguageBox.Items.Add("English");
        LanguageBox.SelectedIndex = Loc.Language == "ru" ? 0 : 1; // an old "auto" shows as the language in use

        AutostartBox.IsChecked = AutostartService.IsEnabled();
        StartMinBox.IsChecked = settings.StartMinimized;
        CloseTrayBox.IsChecked = settings.CloseToTray;
        AutoUpdateBox.IsChecked = settings.AutoUpdate;

        ThemeSystem.IsChecked = settings.Theme is not ("dark" or "light");
        ThemeDark.IsChecked = settings.Theme == "dark";
        ThemeLight.IsChecked = settings.Theme == "light";

        foreach (var b in BaudRates) BaudBox.Items.Add(b);
        BaudBox.SelectedItem = BaudRates.Contains(settings.BaudRate) ? settings.BaudRate : 115200;
        foreach (var o in ColorOutput.Orders) OrderBox.Items.Add(o);
        OrderBox.SelectedItem = ColorOutput.Orders.Contains(settings.ColorOrder) ? settings.ColorOrder : "RGB";

        FpsBox.Value = settings.ScreenFps;
        DepthBox.Value = settings.CaptureDepth;
        ToggleKeyBox.Shortcut = settings.HotkeyToggle;
        ModeKeyBox.Shortcut = settings.HotkeyNextMode;

        _before = (settings.Language, AutostartBox.IsChecked == true, settings.StartMinimized, settings.CloseToTray, settings.AutoUpdate,
            settings.Theme, settings.BaudRate, settings.ColorOrder, settings.ScreenFps, settings.CaptureDepth,
            settings.WledEnabled, settings.WledHost);
        WledBox.IsChecked = settings.WledEnabled;
        WledHostBox.Text = settings.WledHost ?? "";
        ShowWled();
        _loading = false;

        LanguageBox.SelectionChanged += (_, _) => Apply();
        BaudBox.SelectionChanged += (_, _) => Apply();
        OrderBox.SelectionChanged += (_, _) => Apply();
        foreach (var box in new[] { AutostartBox, StartMinBox, CloseTrayBox, AutoUpdateBox }) box.Click += (_, _) => Apply();
        foreach (var radio in new[] { ThemeSystem, ThemeDark, ThemeLight }) radio.Checked += (_, _) => Apply();
        FpsBox.ValueChanged += (_, _) => Apply();
        DepthBox.ValueChanged += (_, _) => Apply();
        void WledToggled(object sender, RoutedEventArgs e)
        {
            Apply();
            ShowWled();
            if (WledBox.IsChecked == true && WledHostBox.Text.Trim().Length > 0) WledCheck_Click(this, new RoutedEventArgs());
        }
        WledBox.Checked += WledToggled;
        WledBox.Unchecked += WledToggled;
        // The address counts once typing pauses, not on every key.
        var hostPause = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        hostPause.Tick += (_, _) => { hostPause.Stop(); Apply(); };
        WledHostBox.TextChanged += (_, _) => { hostPause.Stop(); hostPause.Start(); WledStatus.Text = ""; };
        Closing += (_, _) => hostPause.Stop(); // Cancel right after typing must not bring the address back
        Loaded += (_, _) => { if (WledBox.IsChecked == true && WledHostBox.Text.Trim().Length > 0) WledCheck_Click(this, new RoutedEventArgs()); };
        Closing += (_, _) => { if (!_saved) Restore(); };
    }

    void Apply()
    {
        if (_loading) return;
        _settings.Language = LanguageBox.SelectedIndex == 0 ? "ru" : "en";
        bool autostart = AutostartBox.IsChecked == true;
        if (autostart != AutostartService.IsEnabled()) AutostartService.SetEnabled(autostart);
        _settings.StartMinimized = StartMinBox.IsChecked == true;
        _settings.CloseToTray = CloseTrayBox.IsChecked == true;
        _settings.AutoUpdate = AutoUpdateBox.IsChecked == true;
        _settings.Theme = ThemeDark.IsChecked == true ? "dark" : ThemeLight.IsChecked == true ? "light" : "system";
        if (BaudBox.SelectedItem is int baud) _settings.BaudRate = baud;
        if (OrderBox.SelectedItem is string order) _settings.ColorOrder = order;
        _settings.ScreenFps = FpsBox.Value;
        _settings.CaptureDepth = DepthBox.Value;
        _settings.WledEnabled = WledBox.IsChecked == true;
        _settings.WledHost = WledHostBox.Text.Trim();
        Applied?.Invoke();
    }

    void Restore()
    {
        var b = _before;
        _settings.Language = b.language;
        if (b.autostart != AutostartService.IsEnabled()) AutostartService.SetEnabled(b.autostart);
        _settings.StartMinimized = b.startMin;
        _settings.CloseToTray = b.closeTray;
        _settings.AutoUpdate = b.autoUpdate;
        _settings.Theme = b.theme;
        _settings.BaudRate = b.baud;
        _settings.ColorOrder = b.order;
        _settings.ScreenFps = b.fps;
        _settings.CaptureDepth = b.depth;
        _settings.WledEnabled = b.wled;
        _settings.WledHost = b.wledHost;
        Applied?.Invoke();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        Apply();
        _settings.HotkeyToggle = ToggleKeyBox.Shortcut;
        _settings.HotkeyNextMode = ModeKeyBox.Shortcut;
        _saved = true;
        DialogResult = true;
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    void About_Click(object sender, RoutedEventArgs e) => AboutWindow.ShowFor(this);

    // ---------- WLED (beta) ----------

    /// <summary>Address and status show only with the option switched on.</summary>
    void ShowWled() => WledPanel.Visibility = WledHowLink.Visibility =
        WledBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    void WledHow_Click(object sender, RoutedEventArgs e) =>
        WledInfoWindow.ShowFor(this, owner => LayoutRequested?.Invoke(owner));

    void SetWledStatus(string text, string brush)
    {
        WledStatus.Text = text;
        WledStatus.SetResourceReference(TextBlock.ForegroundProperty, brush);
    }

    void ShowInfo(WledOutput.WledInfo info)
    {
        int layout = _settings.Layout.Total;
        if (info.LedCount == layout)
            SetWledStatus("● " + Loc.T("wled.ok", info.Name, info.LedCount), "Rl.Status.Good");
        else
            SetWledStatus("● " + Loc.T("wled.mismatch", info.Name, info.LedCount, layout), "Rl.Status.Warn");
    }

    async void WledCheck_Click(object sender, RoutedEventArgs e)
    {
        var host = WledHostBox.Text.Trim();
        if (host.Length == 0) return;
        WledCheckButton.IsEnabled = false;
        SetWledStatus(Loc.T("wled.checking"), "Rl.Text.Muted");
        var info = await WledOutput.AskAsync(host);
        WledCheckButton.IsEnabled = true;
        if (WledHostBox.Text.Trim() != host) return; // the address changed meanwhile
        if (info != null) ShowInfo(info);
        else SetWledStatus("● " + Loc.T("wled.noanswer"), "Rl.Status.Bad");
    }

    async void WledFind_Click(object sender, RoutedEventArgs e)
    {
        WledFindButton.IsEnabled = false;
        SetWledStatus(Loc.T("wled.finding"), "Rl.Text.Muted");
        var found = await WledOutput.FindAsync();
        WledFindButton.IsEnabled = true;
        if (found.Count == 0)
        {
            SetWledStatus(Loc.T("wled.notfound"), "Rl.Status.Warn");
            return;
        }
        WledHostBox.Text = found[0].Host; // with several controllers, the first; the others are typed by hand
        ShowInfo(found[0]);
    }
}

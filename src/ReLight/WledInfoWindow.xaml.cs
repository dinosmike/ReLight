using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Navigation;

namespace ReLight;

/// <summary>How the WLED output works, opened from the settings. The "Layout" link opens the layout setup.</summary>
public partial class WledInfoWindow : Window
{
    readonly Action<Window> _openLayout;

    WledInfoWindow(Action<Window> openLayout)
    {
        _openLayout = openLayout;
        InitializeComponent();
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
    }

    public static void ShowFor(Window owner, Action<Window> openLayout) =>
        new WledInfoWindow(openLayout) { Owner = owner }.ShowDialog();

    void Layout_Click(object sender, RoutedEventArgs e) => _openLayout(this);

    void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}

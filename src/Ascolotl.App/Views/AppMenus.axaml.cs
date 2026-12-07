using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;

namespace Ascolotl.App.Views;

/// <summary>
/// The application menus, built once per menu layout (hamburger and menu bar)
/// so switching layouts only changes which set is visible, and once for the
/// toolbar, whose Style, Import and Export buttons open its menus' items.
/// </summary>
public partial class AppMenus : MenuItem
{
    // Styled exactly like a MenuItem (Fluent picks control themes by type).
    protected override Type StyleKeyOverride => typeof(MenuItem);

    public AppMenus()
    {
        InitializeComponent();
    }

    /// <summary>The menus' keys are written with Ctrl: on a Mac, they show Cmd.</summary>
    internal static void ShowPlatformKeys(IEnumerable<MenuItem> menus)
    {
        if (CommandKey.Modifier == KeyModifiers.Control) return;
        foreach (var item in menus.SelectMany(m => m.GetLogicalDescendants().Prepend(m)).OfType<MenuItem>())
            if (item.InputGesture is { } written) item.InputGesture = CommandKey.OnPlatform(written);
    }

    // The menu-bar set's items live in the window's Menu, not under this
    // object, so find the window from the clicked item.
    private void OnExitClick(object? sender, RoutedEventArgs e)
        => (TopLevel.GetTopLevel(sender as Visual) as Window)?.Close();

    // Help links: each item carries its address in Tag.
    private async void OnLinkClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.Tag is Uri uri
            && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
            await window.Launcher.LaunchUriAsync(uri);
    }
}

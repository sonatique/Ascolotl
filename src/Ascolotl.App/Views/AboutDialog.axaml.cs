using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using Ascolotl.App.Services;
using Ascolotl.Core.Resources;

namespace Ascolotl.App.Views;

/// <summary>Where Ascolotl lives on the web.</summary>
public static class AppLinks
{
    public static readonly Uri Source = new("https://github.com/sonatique/Ascolotl");
    public static readonly Uri License = new("https://github.com/sonatique/Ascolotl/blob/main/LICENSE");
    /// <summary>Buy Me a Coffee: tips by card or PayPal, no account needed (GitHub Sponsors needs one).</summary>
    public static readonly Uri Sponsor = new("https://buymeacoffee.com/sonatique");
    public static readonly Uri Issues = new("https://github.com/sonatique/Ascolotl/issues");
    public static readonly Uri Store = new("https://apps.microsoft.com/detail/9P7D87ZZK47D");
}

/// <summary>Name, version, links, the sponsor page, and the GPL's legal notice.</summary>
public partial class AboutDialog : Window
{
    private readonly UpdateCheck? _updates;

    public AboutDialog() : this(null)
    {
    }

    internal AboutDialog(UpdateCheck? updates)
    {
        InitializeComponent();
        _updates = updates;
        UpdateCheckBox.IsVisible = updates?.Offered == true;
        UpdateCheckBox.IsChecked = updates?.Enabled == true;
        UpdateCheckBox.IsCheckedChanged += OnUpdateCheckChanged; // after the first value: only the user's changes
        ShowUpdate();
        Opened += async (_, _) => await CheckForUpdateAsync(); // a day may have passed since the app started
        var assembly = typeof(AboutDialog).Assembly;
        VersionText.Text = string.Format(Strings.AboutVersion,
            VersionLabel(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion));
        LegalText.Text = $"{assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright}\n{Strings.AboutLicenseNotice}";
    }

    /// <summary>"0.0.1+&lt;commit&gt;" (the build appends the commit) as "0.0.1 (abc1234)".</summary>
    internal static string VersionLabel(string? informational)
    {
        if (string.IsNullOrEmpty(informational)) return "?";
        var plus = informational.IndexOf('+');
        if (plus < 0) return informational;
        var commit = informational[(plus + 1)..];
        return $"{informational[..plus]} ({commit[..Math.Min(7, commit.Length)]})";
    }

    /// <summary>The licenses of the components Ascolotl ships (tools/notices/make_notices.py).</summary>
    internal static string ThirdPartyNotices()
    {
        using var reader = new StreamReader(AssetLoader.Open(new Uri("avares://Ascolotl/Assets/THIRD-PARTY-NOTICES.txt")));
        return reader.ReadToEnd();
    }

    private async void OnNoticesClick(object? sender, RoutedEventArgs e)
        => await new Window
        {
            Title = Strings.AboutNoticesLink,
            Width = 760,
            Height = 600,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new AccessibleTextEditor(Strings.AboutNoticesLink)
            {
                Document = new TextDocument(ThirdPartyNotices()),
                IsReadOnly = true,
                WordWrap = true,
                FontFamily = "Cascadia Code,Consolas,monospace",
                FontSize = 12,
                Padding = new Avalonia.Thickness(12),
            },
        }.ShowDialog(this);

    private void ShowUpdate()
    {
        var tag = _updates?.NewerRelease;
        UpdateLink.IsVisible = tag is not null;
        if (tag is null) return;
        UpdateLink.Content = string.Format(Strings.AboutUpdateAvailable, tag[1..]);
        UpdateLink.NavigateUri = UpdateCheck.ReleasePage(tag);
    }

    private async Task CheckForUpdateAsync()
    {
        if (_updates is null) return;
        await _updates.CheckIfDueAsync();
        ShowUpdate();
    }

    private async void OnUpdateCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_updates is null) return;
        _updates.Enabled = UpdateCheckBox.IsChecked == true;
        ShowUpdate();
        await CheckForUpdateAsync();
    }

    private async void OnSponsorClick(object? sender, RoutedEventArgs e)
        => await Launcher.LaunchUriAsync(AppLinks.Sponsor);

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}

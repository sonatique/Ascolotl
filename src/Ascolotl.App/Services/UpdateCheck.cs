using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ascolotl.App.Views;
using Ascolotl.Core.Models;
using Avalonia.Threading;

namespace Ascolotl.App.Services;

/// <summary>
/// Tells the GitHub builds of a newer release: at most one anonymous request a day to GitHub's
/// latest-release API, off the UI thread, silent when offline or refused. The Microsoft Store and
/// Flathub builds are updated by their stores, so they show no switch and never ask.
/// </summary>
internal sealed partial class UpdateCheck(AppSettings settings, Action save, bool updatedByStore)
{
    private static readonly Uri LatestApi = new("https://api.github.com/repos/sonatique/Ascolotl/releases/latest");

    /// <summary>This build's version, as three parts like a release tag's.</summary>
    internal static Version Current { get; } = typeof(UpdateCheck).Assembly.GetName().Version is { } v
        ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0))
        : new Version(0, 0, 0);

    /// <summary>False in the Store and Flathub builds.</summary>
    public bool Offered => !updatedByStore;

    public bool Enabled
    {
        get => settings.CheckForUpdates;
        set
        {
            settings.CheckForUpdates = value;
            save();
        }
    }

    /// <summary>The newer release's tag, or null: none known, checking off, or a store's build.</summary>
    public string? NewerRelease => Offered && Enabled && IsNewer(settings.LatestRelease, Current) ? settings.LatestRelease : null;

    public static Uri ReleasePage(string tag) => new($"{AppLinks.Source}/releases/tag/{tag}");

    /// <summary>Sends the day's request when one is due. Call on the UI thread, which owns the settings.</summary>
    public async Task CheckIfDueAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!IsDue(settings, updatedByStore, DateTime.UtcNow)) return;
        // Counted when sent: a failed check waits a day too, so a refusing server is not asked at every start.
        settings.LastUpdateCheck = DateTime.UtcNow;
        save();
        if (await Task.Run(FetchLatestTagAsync) is { } tag)
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                settings.LatestRelease = tag;
                save();
            });
    }

    internal static bool IsDue(AppSettings settings, bool updatedByStore, DateTime nowUtc)
        => settings.CheckForUpdates && !updatedByStore
           // A last check in the future: the clock was set back; waiting for it could take years.
           && (settings.LastUpdateCheck is not { } last || nowUtc - last >= TimeSpan.FromDays(1) || last > nowUtc);

    internal static bool IsNewer(string? tag, Version current) => ReleaseVersion(tag) is { } release && release > current;

    /// <summary>"v1.2.3" as 1.2.3; null for anything else, such as a pre-release.</summary>
    internal static Version? ReleaseVersion(string? tag)
        => tag is not null && ReleaseTag().IsMatch(tag) ? Version.Parse(tag.AsSpan(1)) : null;

    // [0-9], not \d (which takes any script's digits); \z, not $ (which also matches before a final newline).
    [GeneratedRegex(@"^v[0-9]{1,9}\.[0-9]{1,9}\.[0-9]{1,9}\z")]
    private static partial Regex ReleaseTag();

    /// <summary>The latest release's tag, or null on any failure: offline, rate-limited, an unexpected answer.</summary>
    private static async Task<string?> FetchLatestTagAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1 << 20 };
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestApi);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Ascolotl", Current.ToString())); // GitHub requires one
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request);
            if (!response.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.ValueKind == JsonValueKind.Object
                   && json.RootElement.TryGetProperty("tag_name", out var name)
                   && name.ValueKind == JsonValueKind.String
                   && ReleaseVersion(name.GetString()) is not null
                ? name.GetString()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Installed from the Microsoft Store or Flathub, which update the app themselves.</summary>
    internal static bool UpdatedByStore() => IsPackaged() || IsFlatpak();

    /// <summary>Running in a flatpak: <c>flatpak run</c> names the app in FLATPAK_ID.</summary>
    internal static bool IsFlatpak() => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLATPAK_ID"));

    /// <summary>Installed from an MSIX package (the Store build): Windows gave the process a package identity.</summary>
    internal static bool IsPackaged()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var length = 0;
            return GetCurrentPackageFullName(ref length, IntPtr.Zero) != AppModelErrorNoPackage;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    private const int AppModelErrorNoPackage = 15700;

    [DllImport("kernel32.dll")]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, IntPtr packageFullName);
}

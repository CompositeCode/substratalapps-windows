using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Substratal.Hub.Core.Api;
using Substratal.Hub.Core.Auth;
using Substratal.Hub.Core.Capabilities;
using Substratal.Hub.Core.Navigation;

namespace Substratal.Hub.Core.ViewModels;

/// <summary>The GLB-03 conditions, in the order their banners stack (most severe first).</summary>
public enum BannerKind { UpdateRequired, TwoStepRequired, Offline, Unavailable, ReadOnly, Announcement, UpdateAvailable }

public enum BannerSeverity { Informational, Warning, Error }

/// <summary>
/// A GLB-03 app-wide banner. A <paramref name="Blocking"/> one replaces the page: Update required stops all API
/// traffic, and Two-step required leaves only the account, password and sign-out (CLIENT-ARCHITECTURE §4.2).
/// </summary>
public sealed record Banner(BannerKind Kind, string Message, string? ActionLabel, BannerSeverity Severity, bool Blocking, bool Dismissible);

/// <summary>
/// The signed-in shell: which NavigationView items show (INFORMATION-ARCHITECTURE §2), who's signed in, and the
/// GLB-03 banners from <see cref="ApiVersionStatus"/> and <see cref="SystemStatus"/>.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject
{
    /// <summary>What a staff account without two-step verification may still open (GLB-03 Two-step required).</summary>
    public static readonly IReadOnlySet<string> TwoStepAllowedScreens = new HashSet<string> { "ACC-01", "ACC-03", "ACC-04", "ACC-05", "SET-01" };

    readonly SessionManager session;
    readonly CapabilitiesService capabilities;
    readonly FeatureFlags flags;
    readonly ApiVersionStatus version;
    readonly SystemStatus system;
    readonly TimeProvider clock;
    readonly HashSet<string> dismissed = new(StringComparer.Ordinal);

    public ShellViewModel(SessionManager session, CapabilitiesService capabilities, FeatureFlags flags, ApiVersionStatus version, SystemStatus system, TimeProvider clock)
    {
        (this.session, this.capabilities, this.flags, this.version, this.system, this.clock) = (session, capabilities, flags, version, system, clock);
        capabilities.Changed += (_, _) => Refresh();
        flags.Changed += (_, _) => Refresh();
        version.Changed += (_, _) => RefreshBanners();
        system.Changed += (_, _) => RefreshBanners();
        Refresh();
    }

    [ObservableProperty] public partial IReadOnlyList<NavItem> Personal { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<NavItem> Administration { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<NavItem> Developer { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<NavItem> Footer { get; set; } = [];
    [ObservableProperty] public partial string AccountEmail { get; set; } = "";
    [ObservableProperty] public partial string EnvironmentName { get; set; } = "";
    [ObservableProperty] public partial bool IsProduction { get; set; } = true;
    [ObservableProperty] public partial bool IsTestMode { get; set; }

    /// <summary>Every active GLB-03 banner, most severe first. Dismissed ones are left out.</summary>
    [ObservableProperty] public partial IReadOnlyList<Banner> Banners { get; set; } = [];

    /// <summary>
    /// A staff account without two-step verification: the API reported <c>403 mfa_enrollment_required</c>, or the
    /// account holds a permission-granting platform role with MFA off. Only <see cref="TwoStepAllowedScreens"/> open.
    /// </summary>
    [ObservableProperty] public partial bool RequiresTwoFactorSetup { get; set; }

    /// <summary>False while offline, in maintenance or read-only: pages disable write actions with an explanation.</summary>
    public bool CanWrite => system.CanWrite;

    public Capabilities.Capabilities Capabilities => capabilities.Current;

    /// <summary>Loads Capabilities after sign-in or restore. Failures leave the member-only shell in place.</summary>
    [RelayCommand]
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await capabilities.RefreshAsync(cancellationToken);
    }

    [RelayCommand]
    public Task SignOutAsync() => session.SignOutAsync();

    public bool CanOpen(string screenId)
    {
        if (RequiresTwoFactorSetup && !TwoStepAllowedScreens.Contains(screenId)) return false;
        return NavigationModel.Items.FirstOrDefault(i => i.ScreenId == screenId) is not { } item || item.IsVisible(capabilities.Current, flags);
    }

    /// <summary>Hides a dismissible banner. An announcement stays hidden until its text changes.</summary>
    public void Dismiss(Banner banner)
    {
        if (!banner.Dismissible) return;
        dismissed.Add(DismissKey(banner));
        RefreshBanners();
    }

    /// <summary>Called every second by the view while a countdown banner shows, so "Retrying in {n}s" counts down.</summary>
    public void Tick()
    {
        if (Banners.Any(b => b.Kind is BannerKind.Unavailable or BannerKind.ReadOnly)) RefreshBanners();
    }

    void Refresh()
    {
        var c = capabilities.Current;
        RequiresTwoFactorSetup = system.TwoStepRequired || (c.IsStaff && !c.MfaEnabled);
        var twoStep = RequiresTwoFactorSetup;
        bool Allowed(NavItem i) => !twoStep || TwoStepAllowedScreens.Contains(i.ScreenId);
        Personal = [.. NavigationModel.Visible(c, flags, NavSection.Personal).Where(Allowed)];
        Administration = [.. NavigationModel.Visible(c, flags, NavSection.Administration).Where(Allowed)];
        Developer = [.. NavigationModel.Visible(c, flags, NavSection.Developer).Where(Allowed)];
        Footer = [.. NavigationModel.Visible(c, flags, NavSection.Footer).Where(Allowed)];
        AccountEmail = c.Email;
        EnvironmentName = session.Environment.Name;
        IsProduction = session.Environment.IsProduction;
        IsTestMode = c.TestMode;
        RefreshBanners();
    }

    void RefreshBanners()
    {
        if (RequiresTwoFactorSetup != (system.TwoStepRequired || (Capabilities.IsStaff && !Capabilities.MfaEnabled)))
        {
            Refresh(); // the API just reported mfa_enrollment_required: rebuild the navigation too
            return;
        }
        Banners = [.. BannersFor(version, system, RequiresTwoFactorSetup, clock).Where(b => !dismissed.Contains(DismissKey(b)))];
        OnPropertyChanged(nameof(CanWrite));
    }

    static string DismissKey(Banner b) => $"{b.Kind}:{b.Message}";

    /// <summary>GLB-03, with the copy from SCREEN-SPECS and COPY-AND-STATES.</summary>
    internal static IEnumerable<Banner> BannersFor(ApiVersionStatus version, SystemStatus system, bool twoStepRequired, TimeProvider clock)
    {
        var now = clock.GetUtcNow();
        if (version.State == ApiVersionState.UpdateRequired)
            yield return new(BannerKind.UpdateRequired, "Update Substratal to continue. This version can no longer connect.", "Update", BannerSeverity.Error, Blocking: true, Dismissible: false);
        if (twoStepRequired)
            yield return new(BannerKind.TwoStepRequired, "Your staff role needs two-step verification. Turn it on to keep using admin features.", "Turn on two-step verification", BannerSeverity.Warning, Blocking: true, Dismissible: false);
        if (system.Offline)
            yield return new(BannerKind.Offline, "You're offline. Showing what was already loaded; changes are paused until you reconnect.", null, BannerSeverity.Warning, Blocking: false, Dismissible: false);
        if (system.UnavailableUntil is { } until)
            yield return new(BannerKind.Unavailable, $"Substratal is briefly unavailable. Retrying in {Seconds(until - now)}s.", null, BannerSeverity.Warning, Blocking: false, Dismissible: false);
        if (system.ReadOnly)
            yield return new(BannerKind.ReadOnly, "Substratal is in read-only maintenance. You can sign in and use your apps; changes are paused.", null, BannerSeverity.Informational, Blocking: false, Dismissible: false);
        if (system.Announcement is { } a)
            yield return new(BannerKind.Announcement, a.Text, null,
                a.Level switch { AnnouncementLevel.Critical => BannerSeverity.Error, AnnouncementLevel.Warning => BannerSeverity.Warning, _ => BannerSeverity.Informational },
                Blocking: false, Dismissible: true);
        if (version.State == ApiVersionState.UpdateAvailable)
        {
            // Dismissible until 14 days before Sunset (GLB-03 Update available).
            var dismissible = version.SunsetAt is not { } sunset || sunset - now > TimeSpan.FromDays(14);
            yield return new(BannerKind.UpdateAvailable,
                version.SunsetAt is { } s
                    ? $"A new version of Substratal is available. This version stops working on {s.LocalDateTime:D}."
                    : "A new version of Substratal is available.",
                "Update", BannerSeverity.Informational, Blocking: false, dismissible);
        }
    }

    static int Seconds(TimeSpan span) => Math.Max(0, (int)Math.Ceiling(span.TotalSeconds));
}

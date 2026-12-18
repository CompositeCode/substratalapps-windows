using System.Net.Http.Json;
using Substratal.Hub.Core.Auth;
using Substratal.Hub.Core.Navigation;

namespace Substratal.Hub.Core.Api;

internal sealed record PlatformSettingsResponse(
    bool? SignupOpen,
    PlatformAnnouncementBody? Announcement,
    Dictionary<string, bool>? ClientFlags,
    bool? ReadOnly);

internal sealed record PlatformAnnouncementBody(string? Text, string? Level);

/// <summary>
/// <c>GET /platform/settings</c> on launch, after sign-in and on foreground (GLB-03 Announcement). It works signed
/// out (announcement only); signed in, it also returns <c>client_flags</c>, which replace the compiled-in
/// <see cref="FeatureFlags"/> defaults (CLIENT-ARCHITECTURE §10). It's called on the auth client, not the API
/// client, so asking while signed out never triggers a refresh or ends a session.
/// </summary>
public sealed class PlatformSettingsService(HttpClient http, SessionManager session, SystemStatus status, FeatureFlags flags)
{
    public bool SignupOpen { get; private set; } = true;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "platform/settings");
        if (session.IsSignedIn && await session.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false) is { } token)
            request.Headers.Authorization = new("Bearer", token);

        PlatformSettingsResponse? settings;
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return; // 404/501 on an older API: keep the defaults
            settings = await response.Content.ReadFromJsonAsync(ApiJson.Default.PlatformSettingsResponse, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return;
        }
        if (settings is null) return;

        SignupOpen = settings.SignupOpen ?? true;
        status.ReportAnnouncement(settings.Announcement is { Text: { Length: > 0 } text } a
            ? new Announcement(text, a.Level switch { "critical" => AnnouncementLevel.Critical, "warning" => AnnouncementLevel.Warning, _ => AnnouncementLevel.Info })
            : null);
        if (settings.ClientFlags is { } remote) flags.Apply(remote);
    }
}

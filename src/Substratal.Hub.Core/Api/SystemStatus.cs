using System.Net;
using System.Text.Json;

namespace Substratal.Hub.Core.Api;

/// <summary>Severity of a platform announcement (<c>PlatformAnnouncement.level</c>).</summary>
public enum AnnouncementLevel { Info, Warning, Critical }

public sealed record Announcement(string Text, AnnouncementLevel Level);

/// <summary>
/// The app-wide conditions GLB-03 shows as banners and blocking screens, fed by <see cref="SystemStateHandler"/>
/// from every response, and by <see cref="PlatformSettingsService"/> for the announcement.
/// One instance per app; <see cref="Changed"/> may fire on any thread.
/// </summary>
public sealed class SystemStatus(TimeProvider clock)
{
    readonly Lock gate = new();

    /// <summary>The last request failed to reach the API at all. Reads show cached data; writes are disabled.</summary>
    public bool Offline { get; private set; }

    /// <summary><c>503 service_unavailable</c>: reads retry after this time. Null when the API is answering.</summary>
    public DateTimeOffset? UnavailableUntil { get; private set; }

    /// <summary>
    /// Read-only maintenance (<c>503</c> with <c>details.reason: read_only</c>): writes are paused until this time
    /// (the API sends <c>Retry-After: 300</c>), reads and sign-in still work. Reads succeeding says nothing about it, so
    /// only a successful write, or the window passing, clears it.
    /// </summary>
    public DateTimeOffset? ReadOnlyUntil { get; private set; }

    public bool ReadOnly => ReadOnlyUntil is { } until && until > clock.GetUtcNow();

    /// <summary>
    /// <c>403 mfa_enrollment_required</c>: a staff account without two-step verification. Only the account, password
    /// and sign-out stay available until they enroll (CLIENT-ARCHITECTURE §4.2).
    /// </summary>
    public bool TwoStepRequired { get; private set; }

    public Announcement? Announcement { get; private set; }

    /// <summary>False while offline, unavailable or read-only: screens disable write actions with an explanation.</summary>
    public bool CanWrite => !Offline && !ReadOnly && UnavailableUntil is null;

    public event EventHandler? Changed;

    /// <summary>A response arrived. A success clears the 503 state; a successful write also ends read-only maintenance.</summary>
    internal void ReportReachable(bool success, bool write = false) => Update(() =>
    {
        var changed = Offline;
        Offline = false;
        if (success && UnavailableUntil is not null)
        {
            UnavailableUntil = null;
            changed = true;
        }
        if (success && write && ReadOnlyUntil is not null)
        {
            ReadOnlyUntil = null;
            changed = true;
        }
        return changed;
    });

    internal void ReportOffline() => Update(() =>
    {
        if (Offline) return false;
        Offline = true;
        return true;
    });

    internal void ReportUnavailable(TimeSpan? retryAfter, bool readOnly) => Update(() =>
    {
        Offline = false;
        if (readOnly) ReadOnlyUntil = clock.GetUtcNow() + (retryAfter ?? TimeSpan.FromMinutes(5));
        else UnavailableUntil = clock.GetUtcNow() + (retryAfter ?? TimeSpan.FromSeconds(30));
        return true;
    });

    public void ReportTwoStepRequired(bool required) => Update(() =>
    {
        if (TwoStepRequired == required) return false;
        TwoStepRequired = required;
        return true;
    });

    public void ReportAnnouncement(Announcement? announcement) => Update(() =>
    {
        if (Announcement == announcement) return false;
        Announcement = announcement;
        return true;
    });

    /// <summary>Signing out or switching environments clears every condition.</summary>
    public void Reset() => Update(() =>
    {
        (Offline, UnavailableUntil, ReadOnlyUntil, TwoStepRequired, Announcement) = (false, null, null, false, null);
        return true;
    });

    void Update(Func<bool> change)
    {
        bool changed;
        lock (gate) changed = change();
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// Watches every response for the GLB-03 conditions. It sits outermost in the pipeline, so it sees each request's
/// final outcome after retries. It never changes a response, only reports on it.
/// </summary>
public sealed class SystemStateHandler(SystemStatus status) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            status.ReportOffline();
            throw;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            status.ReportOffline(); // a timeout, not the caller cancelling
            throw;
        }

        // Keep every error body by request id: the generated client only parses declared statuses (ApiError.Of).
        var error = response.IsSuccessStatusCode ? null : await ApiError.TryReadAsync(response, cancellationToken).ConfigureAwait(false);
        if (error is not null) ApiError.Remember(error);

        switch (response.StatusCode)
        {
            case HttpStatusCode.ServiceUnavailable:
                status.ReportUnavailable(RetryAfter(response), IsReadOnly(error));
                break;
            case HttpStatusCode.Forbidden:
                if (error?.Code == "mfa_enrollment_required") status.ReportTwoStepRequired(true);
                status.ReportReachable(success: false);
                break;
            default:
                status.ReportReachable(response.IsSuccessStatusCode, write: request.Method != HttpMethod.Get && request.Method != HttpMethod.Head);
                break;
        }
        return response;
    }

    internal static TimeSpan? RetryAfter(HttpResponseMessage response) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } => delta,
        { Date: { } date } => date - DateTimeOffset.UtcNow,
        _ => null,
    };

    static bool IsReadOnly(ApiError? error) =>
        error?.Details is { ValueKind: JsonValueKind.Object } d
        && d.TryGetProperty("reason", out var reason)
        && reason.ValueKind == JsonValueKind.String
        && reason.GetString() == "read_only";
}

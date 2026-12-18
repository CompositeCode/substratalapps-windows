namespace Substratal.Hub.Core.Api;

/// <summary>
/// GLB-03 "Connectivity probe": while the app is offline or the API answers <c>503</c>, poll <c>GET /health</c>
/// (exempt from <c>Substratal-Version</c>) to decide when to clear the banner. It waits for <c>Retry-After</c>
/// when the API gave one, and polls every <see cref="Interval"/> otherwise.
/// </summary>
public sealed class ConnectivityMonitor : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    readonly HttpClient http;
    readonly SystemStatus status;
    readonly TimeProvider clock;
    readonly CancellationTokenSource stop = new();
    int probing;

    public ConnectivityMonitor(HttpClient http, SystemStatus status, TimeProvider clock)
    {
        (this.http, this.status, this.clock) = (http, status, clock);
        status.Changed += (_, _) => StartIfNeeded();
    }

    void StartIfNeeded()
    {
        if (!(status.Offline || status.UnavailableUntil is not null)) return;
        if (Interlocked.Exchange(ref probing, 1) == 1) return;
        _ = ProbeAsync();
    }

    async Task ProbeAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested && (status.Offline || status.UnavailableUntil is not null))
            {
                var wait = status.UnavailableUntil is { } until && until > clock.GetUtcNow() ? until - clock.GetUtcNow() : Interval;
                await Task.Delay(wait, clock, stop.Token).ConfigureAwait(false);
                if (await HealthyAsync().ConfigureAwait(false)) status.ReportReachable(success: true);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Interlocked.Exchange(ref probing, 0);
        }
    }

    async Task<bool> HealthyAsync()
    {
        try
        {
            using var response = await http.GetAsync("health", stop.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}

using System.Net;
using Substratal.Hub.Core.Api;

namespace Substratal.Hub.Core.Auth;

/// <summary>A second factor offered for step-up: a TOTP code, or a single-use recovery code.</summary>
public sealed record StepUpProof(string? Code, string? RecoveryCode)
{
    public static StepUpProof Totp(string code) => new(code.Trim(), null);
    public static StepUpProof Recovery(string code) => new(null, code.Trim());
}

/// <summary>What happened when a proof was checked. The dialog shows <see cref="Message"/> and lets the person retry.</summary>
public sealed record StepUpOutcome(bool Succeeded, string? Message, TimeSpan? RetryAfter = null)
{
    public static StepUpOutcome Success { get; } = new(true, null);
}

/// <summary>
/// The UI for GLB-03 <b>Confirm it's you</b>. It shows the prompt and calls <paramref name="verify"/> for each attempt
/// until one succeeds or the person cancels. Returns true when a proof was accepted.
/// </summary>
public interface IStepUpPrompt
{
    Task<bool> ConfirmAsync(Func<StepUpProof, CancellationToken, Task<StepUpOutcome>> verify, CancellationToken cancellationToken);
}

/// <summary>
/// On <c>403 reauthentication_required</c>, asks the person to confirm it's them, records a fresh MFA check with
/// <c>POST /auth/reauthenticate</c>, and replays the request once (CLIENT-ARCHITECTURE §4.2). Concurrent failures
/// share one prompt. It sits outside <see cref="BearerHandler"/>, so the replay carries the new access token.
/// </summary>
public sealed class StepUpHandler(SessionManager session, IStepUpPrompt? prompt) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var replay = await HttpRequestCloner.SnapshotAsync(request, cancellationToken).ConfigureAwait(false);
        var startedAt = session.Clock.GetUtcNow();
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (prompt is null || response.StatusCode != HttpStatusCode.Forbidden) return response;

        var error = await ApiError.TryReadAsync(response, cancellationToken).ConfigureAwait(false);
        if (error?.Code != "reauthentication_required") return response;

        bool confirmed;
        await session.StepUpGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another request confirmed while this one waited for the prompt: just replay.
            confirmed = session.MfaVerifiedAt > startedAt
                || await prompt.ConfirmAsync((proof, ct) => VerifyAsync(proof, ct), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            session.StepUpGate.Release();
        }
        if (!confirmed) return response;

        response.Dispose();
        using var retry = replay.Create();
        return await base.SendAsync(retry, cancellationToken).ConfigureAwait(false);
    }

    async Task<StepUpOutcome> VerifyAsync(StepUpProof proof, CancellationToken cancellationToken)
    {
        try
        {
            await session.ReauthenticateAsync(proof, cancellationToken).ConfigureAwait(false);
            return StepUpOutcome.Success;
        }
        catch (HubApiException e)
        {
            return e.Error.Code switch
            {
                "too_many_attempts" or "rate_limited" => new(false, "Too many attempts. Wait a few minutes, then try again.", TimeSpan.FromMinutes(15)),
                "mfa_not_enabled" => new(false, "Turn on two-step verification first, under Account → Security."),
                _ when e.Error.Status is 400 or 401 => new(false, "That code didn't work. Check it and try again."),
                _ => new(false, ErrorCopy.For(e.Error)?.Message ?? "Something went wrong. Try again."),
            };
        }
        catch (HttpRequestException)
        {
            return new(false, "You're offline. Check your connection and try again.");
        }
    }
}

/// <summary>Copies a request so a handler can send it again (after a token refresh or a step-up).</summary>
internal static class HttpRequestCloner
{
    public static async Task<Snapshot> SnapshotAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        byte[]? body = null;
        KeyValuePair<string, IEnumerable<string>>[] contentHeaders = [];
        if (request.Content is not null)
        {
            body = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            contentHeaders = [.. request.Content.Headers];
            // Reading consumed a non-buffered stream: put an equivalent body back so the first send still works.
            var original = new ByteArrayContent(body);
            foreach (var h in contentHeaders) original.Headers.TryAddWithoutValidation(h.Key, h.Value);
            request.Content = original;
        }
        return new Snapshot(request, body, contentHeaders);
    }

    public sealed class Snapshot(HttpRequestMessage request, byte[]? body, KeyValuePair<string, IEnumerable<string>>[] contentHeaders)
    {
        readonly HttpMethod method = request.Method;
        readonly Uri? uri = request.RequestUri;
        readonly Version version = request.Version;
        readonly HttpVersionPolicy policy = request.VersionPolicy;
        readonly KeyValuePair<string, IEnumerable<string>>[] headers = [.. request.Headers.Where(h => h.Key != "Authorization")];
        readonly KeyValuePair<string, object?>[] options = [.. request.Options];

        /// <summary>A fresh copy, without <c>Authorization</c>: the bearer handler attaches the current token.</summary>
        public HttpRequestMessage Create()
        {
            var clone = new HttpRequestMessage(method, uri) { Version = version, VersionPolicy = policy };
            foreach (var h in headers) clone.Headers.TryAddWithoutValidation(h.Key, h.Value);
            if (body is not null)
            {
                clone.Content = new ByteArrayContent(body);
                foreach (var h in contentHeaders) clone.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
            foreach (var o in options) clone.Options.Set(new HttpRequestOptionsKey<object?>(o.Key), o.Value);
            return clone;
        }
    }
}

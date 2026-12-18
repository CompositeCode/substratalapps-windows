using System.Text.Json;
using System.Text.Json.Serialization;

namespace Substratal.Hub.Core.Api;

/// <summary>
/// The API's error envelope, <c>{"error":{"code","message","details"}}</c> (Conventions → Errors).
/// Screens map <see cref="Code"/> to copy from COPY-AND-STATES and show <see cref="Message"/> only inside a
/// "Details" disclosure, next to <see cref="RequestId"/>.
/// </summary>
public sealed record ApiError(int Status, string Code, string Message, string? RequestId, JsonElement? Details)
{
    /// <summary>Field-level validation messages from <c>details.fields</c>, keyed by field name.</summary>
    public IReadOnlyDictionary<string, string> FieldErrors
    {
        get
        {
            if (Details is not { ValueKind: JsonValueKind.Object } d || !d.TryGetProperty("fields", out var fields)) return Empty;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (fields.ValueKind == JsonValueKind.Object)
                foreach (var f in fields.EnumerateObject())
                    result[f.Name] = f.Value.ValueKind == JsonValueKind.String ? f.Value.GetString()! : f.Value.ToString();
            else if (fields.ValueKind == JsonValueKind.Array)
                foreach (var f in fields.EnumerateArray())
                    if (f.TryGetProperty("field", out var name))
                        result[name.GetString() ?? ""] = f.TryGetProperty("code", out var c) ? c.GetString() ?? "" : f.ToString();
            return result;
        }
    }

    static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();

    /// <summary>
    /// The API error behind any exception a call can throw, or null for one that isn't an API error. The generated
    /// client parses error bodies only for status codes an operation declares, and most don't list the cross-cutting
    /// ones (401, 403, 429, 503: Conventions defines them once). For those it throws a bare Kiota
    /// <c>ApiException</c>; the body was recorded by <see cref="SystemStateHandler"/>, keyed by <c>X-Request-Id</c>,
    /// so it's recovered here, falling back to the status code alone.
    /// </summary>
    public static ApiError? Of(Exception exception) => exception switch
    {
        Generated.Models.Error e => From(e),
        HubApiException e => e.Error,
        Microsoft.Kiota.Abstractions.ApiException e => Recall(RequestIdOf(e)) ?? FromStatus(e.ResponseStatusCode, RequestIdOf(e)),
        _ => null,
    };

    static string? RequestIdOf(Microsoft.Kiota.Abstractions.ApiException e) =>
        e.ResponseHeaders.TryGetValue("X-Request-Id", out var ids) ? ids.FirstOrDefault() : null;

    /// <summary>When nothing but the status is known: the code Conventions uses for it.</summary>
    static ApiError FromStatus(int status, string? requestId) => new(status, status switch
    {
        401 => "unauthenticated",
        403 => "forbidden",
        404 => "not_found",
        429 => "rate_limited",
        503 => "service_unavailable",
        >= 500 => "internal_error",
        _ => "http_error",
    }, "", requestId, null);

    // Recent error bodies by request id, so Of() can recover what Kiota didn't parse. Small and bounded: an error is
    // looked up right after its response, on the same call.
    const int Remembered = 64;
    static readonly Lock RecentGate = new();
    static readonly Dictionary<string, ApiError> Recent = new(StringComparer.Ordinal);
    static readonly Queue<string> RecentOrder = new();

    internal static void Remember(ApiError error)
    {
        if (error.RequestId is not { } id) return;
        lock (RecentGate)
        {
            if (Recent.TryAdd(id, error)) RecentOrder.Enqueue(id);
            while (RecentOrder.Count > Remembered) Recent.Remove(RecentOrder.Dequeue());
        }
    }

    static ApiError? Recall(string? requestId)
    {
        if (requestId is null) return null;
        lock (RecentGate) return Recent.GetValueOrDefault(requestId);
    }

    /// <summary>From the generated client's exception, keeping the request id from the response headers.</summary>
    public static ApiError From(Generated.Models.Error e)
    {
        var requestId = e.ResponseHeaders.TryGetValue("X-Request-Id", out var ids) ? ids.FirstOrDefault() : null;
        return new ApiError(e.ResponseStatusCode, e.ErrorProp?.Code ?? "unknown", e.ErrorProp?.Message ?? "", requestId, null);
    }

    /// <summary>Reads the envelope from a failed response without consuming it for later readers.</summary>
    public static async Task<ApiError?> TryReadAsync(HttpResponseMessage response, CancellationToken cancellationToken = default)
    {
        if (response.IsSuccessStatusCode || response.Content is null) return null;
        try
        {
            // Read the buffered bytes, never the content stream: HttpContent hands every later reader (Kiota, the
            // caller) the same cached stream, so reading or disposing it here would break them.
            await response.Content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var envelope = JsonSerializer.Deserialize(bytes, ApiJson.Default.ErrorEnvelope);
            if (envelope?.Error is not { } e) return null;
            var requestId = response.Headers.TryGetValues("X-Request-Id", out var ids) ? ids.FirstOrDefault() : null;
            return new ApiError((int)response.StatusCode, e.Code ?? "unknown", e.Message ?? "", requestId, e.Details);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Thrown by the hand-written auth calls. Generated calls throw Kiota's <c>Error</c> model instead.</summary>
public sealed class HubApiException(ApiError error) : Exception($"{error.Status} {error.Code}: {error.Message}")
{
    public ApiError Error { get; } = error;
}

internal sealed record ErrorEnvelope(ErrorBody? Error);
internal sealed record ErrorBody(string? Code, string? Message, JsonElement? Details);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ErrorEnvelope))]
[JsonSerializable(typeof(Auth.LoginRequest))]
[JsonSerializable(typeof(Auth.MfaVerifyRequest))]
[JsonSerializable(typeof(Auth.RefreshRequest))]
[JsonSerializable(typeof(Auth.LogoutRequest))]
[JsonSerializable(typeof(Auth.AuthResponse))]
[JsonSerializable(typeof(Auth.ReauthenticateRequest))]
[JsonSerializable(typeof(Auth.ReauthenticateResponse))]
[JsonSerializable(typeof(PlatformSettingsResponse))]
internal sealed partial class ApiJson : JsonSerializerContext;

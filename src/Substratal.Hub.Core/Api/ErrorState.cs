namespace Substratal.Hub.Core.Api;

/// <summary>How a screen should present a failure (GLB-03 Forbidden / not found, and COPY-AND-STATES).</summary>
public enum ErrorKind
{
    /// <summary>An inline error with Retry.</summary>
    General,
    /// <summary>No connection: the GLB-03 Offline banner covers it, the screen keeps what it has.</summary>
    Offline,
    /// <summary>403: an inline state with the spec's copy, and no Retry.</summary>
    Forbidden,
    /// <summary>404: "This item doesn't exist or was removed."</summary>
    NotFound,
    /// <summary>409 version_conflict: offer Reload and Re-apply.</summary>
    Conflict,
    /// <summary>422 validation_failed: show <see cref="ErrorState.FieldErrors"/> on the form, not a banner.</summary>
    Validation,
}

/// <summary>
/// One shape for every failure a screen can hit, so all of them present errors the same way: the spec's sentence,
/// its action labels, and the request ID under "Details".
/// </summary>
public sealed record ErrorState(
    ErrorKind Kind,
    string Message,
    IReadOnlyList<string> Actions,
    string? RequestId,
    string? Code,
    string? Technical,
    IReadOnlyDictionary<string, string> FieldErrors)
{
    static readonly IReadOnlyDictionary<string, string> NoFields = new Dictionary<string, string>();

    public bool CanRetry => Kind is ErrorKind.General or ErrorKind.Offline;

    /// <summary>Null for an exception that isn't a failure to show (the caller cancelling).</summary>
    public static ErrorState? From(Exception exception) => exception switch
    {
        OperationCanceledException when exception is not TaskCanceledException { InnerException: TimeoutException } => null,
        Generated.Models.Error e => From(ApiError.From(e)),
        HubApiException e => From(e.Error),
        HttpRequestException or TaskCanceledException or TimeoutException =>
            new(ErrorKind.Offline, "You're offline. Check your connection and try again.", [], null, null, exception.Message, NoFields),
        _ => new(ErrorKind.General, "Something went wrong on our side.", [], null, null, exception.Message, NoFields),
    };

    public static ErrorState From(ApiError error)
    {
        var kind = (error.Status, error.Code) switch
        {
            (_, "validation_failed") => ErrorKind.Validation,
            (_, "version_conflict") => ErrorKind.Conflict,
            (403, _) => ErrorKind.Forbidden,
            (404, _) => ErrorKind.NotFound,
            _ => ErrorKind.General,
        };
        var text = ErrorCopy.For(error);
        var message = text?.Message ?? kind switch
        {
            ErrorKind.Validation => "Check the highlighted fields.",
            _ => $"Something went wrong on our side. Request ID {error.RequestId ?? "unavailable"}",
        };
        return new(kind, message, text?.Actions ?? [], error.RequestId, error.Code,
            string.IsNullOrEmpty(error.Message) ? null : error.Message, error.FieldErrors);
    }
}

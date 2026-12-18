using System.Collections.ObjectModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Substratal.Hub.Core.Api;
using Substratal.Hub.Core.Api.Generated;
using Substratal.Hub.Core.Api.Generated.Models;
using Substratal.Hub.Core.Api.Generated.Users.Item.Mfa.Totp.Confirm;
using Substratal.Hub.Core.Api.Generated.Users.Item.Mfa.Totp.Disable;
using Substratal.Hub.Core.Api.Generated.Users.Item.Sessions.RevokeAll;
using Substratal.Hub.Core.Capabilities;

namespace Substratal.Hub.Core.ViewModels;

/// <summary>One row of ACC-04 Sessions.</summary>
public sealed record SessionRow(string Id, string Device, string? IpAddress, DateTimeOffset? LastSeenAt, bool Current)
{
    public string LastSeen => Current ? "This device" : LastSeenAt?.LocalDateTime.ToString("g") ?? "";

    /// <summary>This device's session isn't revocable here; signing out does that (ACC-04).</summary>
    public bool CanRevoke => !Current;
}

/// <summary>Turns a session's user agent into a name a person recognizes ("Chrome on macOS", "Substratal for Windows").</summary>
public static class DeviceName
{
    public static string FromUserAgent(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return "Unknown device";
        var ua = userAgent;
        foreach (var (token, app) in HubApps)
            if (ua.Contains(token, StringComparison.OrdinalIgnoreCase)) return app;

        var browser =
            ua.Contains("Edg/", StringComparison.Ordinal) ? "Edge" :
            ua.Contains("Firefox/", StringComparison.Ordinal) ? "Firefox" :
            ua.Contains("Chrome/", StringComparison.Ordinal) ? "Chrome" :
            ua.Contains("Safari/", StringComparison.Ordinal) ? "Safari" :
            ua.Contains("curl/", StringComparison.Ordinal) ? "curl" : null;
        var os =
            ua.Contains("Windows", StringComparison.Ordinal) ? "Windows" :
            ua.Contains("iPhone", StringComparison.Ordinal) ? "iPhone" :
            ua.Contains("iPad", StringComparison.Ordinal) ? "iPad" :
            ua.Contains("Mac OS X", StringComparison.Ordinal) || ua.Contains("Macintosh", StringComparison.Ordinal) ? "macOS" :
            ua.Contains("Android", StringComparison.Ordinal) ? "Android" :
            ua.Contains("Linux", StringComparison.Ordinal) ? "Linux" : null;
        return (browser, os) switch
        {
            ({ } b, { } o) => $"{b} on {o}",
            ({ } b, null) => b,
            (null, { } o) => o,
            _ => ua.Length > 40 ? ua[..40] + "…" : ua,
        };
    }

    // The Hub apps send "Substratal-{Platform}/{version} (…)" (CLIENT-ARCHITECTURE §4).
    static readonly (string Token, string App)[] HubApps =
    [
        ("Substratal-Windows", "Substratal for Windows"), ("Substratal-macOS", "Substratal for Mac"),
        ("Substratal-iOS", "Substratal for iPhone and iPad"), ("Substratal-Android", "Substratal for Android"),
        ("Substratal-Linux", "Substratal for Linux"), ("Substratal-Web", "Substratal on the web"),
    ];
}

/// <summary>ACC-04 Security: two-step status, and the sessions signed in to this account.</summary>
public sealed partial class SecurityViewModel(SubstratalApiClient api, CapabilitiesService capabilities, SystemStatus system) : ObservableObject
{
    public ObservableCollection<SessionRow> Sessions { get; } = [];

    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial bool MfaEnabled { get; set; }
    [ObservableProperty] public partial bool HasOtherSessions { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial ErrorState? Failure { get; set; }

    public bool HasError => Failure is not null;

    /// <summary>A short confirmation after an action ("Signed out of 2 other sessions"); the view shows it as a toast.</summary>
    [ObservableProperty] public partial string? Notice { get; set; }

    /// <summary>The ACC-04 staff banner: shown while two-step verification is required and off.</summary>
    public bool EnrollmentRequired => !MfaEnabled && (system.TwoStepRequired || capabilities.Current.IsStaff);

    partial void OnMfaEnabledChanged(bool value) => OnPropertyChanged(nameof(EnrollmentRequired));

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsLoading = true;
        Failure = null;
        try
        {
            var meTask = api.Users["me"].GetAsync();
            var sessionsTask = api.Users["me"].Sessions.GetAsync();
            await Task.WhenAll(meTask, sessionsTask);
            MfaEnabled = (await meTask)?.MfaEnabled ?? false;
            Sessions.Clear();
            foreach (var s in ((await sessionsTask)?.Data ?? []).OrderByDescending(s => s.Current == true).ThenByDescending(s => s.LastSeenAt))
                Sessions.Add(new SessionRow(s.Id ?? "", DeviceName.FromUserAgent(s.UserAgent), s.IpAddress, s.LastSeenAt, s.Current == true));
            HasOtherSessions = Sessions.Any(s => !s.Current);
        }
        catch (Exception e) when (ErrorState.From(e) is { } state)
        {
            Failure = state;
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Signs out one other session. Optimistic: the row goes first, and a 404 means it was already gone.</summary>
    [RelayCommand]
    public async Task RevokeAsync(SessionRow session)
    {
        if (session.Current) return;
        Sessions.Remove(session);
        HasOtherSessions = Sessions.Any(s => !s.Current);
        try
        {
            await api.Users["me"].Sessions[session.Id].DeleteAsync();
        }
        catch (Exception e) when (ApiError.Of(e)?.Status == (int)HttpStatusCode.NotFound)
        {
        }
        catch (Exception e) when (ErrorState.From(e) is { } state)
        {
            Failure = state;
            await LoadAsync();
        }
    }

    /// <summary>"Sign out of all other sessions": <c>POST /users/me/sessions/revoke-all {keep_current: true}</c>. The view confirms first.</summary>
    [RelayCommand]
    public async Task SignOutOthersAsync()
    {
        try
        {
            var result = await api.Users["me"].Sessions.RevokeAll.PostAsync(new RevokeAllPostRequestBody { KeepCurrent = true });
            var n = result?.Revoked ?? 0;
            Notice = n == 1 ? "Signed out of 1 other session." : $"Signed out of {n} other sessions.";
            await LoadAsync();
        }
        catch (Exception e) when (ErrorState.From(e) is { } state)
        {
            Failure = state;
        }
    }
}

public enum EnableTwoFactorStep { Start, Scan, RecoveryCodes, Done }

/// <summary>
/// ACC-05 Turn on two-step verification with an authenticator app: start (secret + QR), confirm with the first
/// code, then show the 10 recovery codes once. Cancelling before confirming leaves it off, with nothing to clean up.
/// </summary>
public sealed partial class EnableTwoFactorViewModel(SubstratalApiClient api, CapabilitiesService capabilities, SystemStatus system) : ObservableObject
{
    [ObservableProperty] public partial EnableTwoFactorStep Step { get; set; } = EnableTwoFactorStep.Start;
    [ObservableProperty] public partial bool IsBusy { get; set; }

    /// <summary>The <c>otpauth://</c> URI the QR code encodes.</summary>
    [ObservableProperty] public partial string? OtpauthUri { get; set; }

    /// <summary>The setup key, for typing into an authenticator by hand. Shown grouped in fours for reading.</summary>
    [ObservableProperty] public partial string? Secret { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string Code { get; set; } = "";

    [ObservableProperty] public partial string? Message { get; set; }

    /// <summary>The 10 single-use recovery codes. Held only in memory, and shown only on this step.</summary>
    public ObservableCollection<string> RecoveryCodes { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FinishCommand))]
    public partial bool SavedRecoveryCodes { get; set; }

    /// <summary>A first method needs a password sign-in in the last 10 minutes (<c>403 recent_sign_in_required</c>).</summary>
    [ObservableProperty] public partial bool NeedsFreshSignIn { get; set; }

    public string GroupedSecret => Secret is null ? "" : string.Join(' ', Secret.Chunk(4).Select(c => new string(c)));

    partial void OnSecretChanged(string? value) => OnPropertyChanged(nameof(GroupedSecret));

    [RelayCommand]
    public async Task StartAsync()
    {
        IsBusy = true;
        Message = null;
        NeedsFreshSignIn = false;
        try
        {
            var enrollment = await api.Users["me"].Mfa.Totp.PostAsync();
            (OtpauthUri, Secret) = (enrollment?.OtpauthUri, enrollment?.Secret);
            Step = EnableTwoFactorStep.Scan;
        }
        catch (Exception e) when (ApiError.Of(e)?.Status == (int)HttpStatusCode.Conflict)
        {
            Message = "Two-step verification is already on.";
            Step = EnableTwoFactorStep.Done;
        }
        catch (Exception e) when (ApiError.Of(e)?.Code == "recent_sign_in_required")
        {
            NeedsFreshSignIn = true;
            Message = "Sign in again to turn on two-step verification.";
        }
        catch (Exception e) when (ErrorState.From(e) is { } state)
        {
            Message = state.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    bool CanConfirm() => Code.Trim().Length == 6 && Code.Trim().All(char.IsAsciiDigit);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    public async Task ConfirmAsync()
    {
        IsBusy = true;
        Message = null;
        try
        {
            var result = await api.Users["me"].Mfa.Totp.Confirm.PostAsync(new ConfirmPostRequestBody { Code = Code.Trim() });
            RecoveryCodes.Clear();
            foreach (var code in result?.RecoveryCodes ?? []) RecoveryCodes.Add(code);
            Code = "";
            Step = EnableTwoFactorStep.RecoveryCodes;
            // Staff two-step is satisfied now: lift the block and recompute what this account may open.
            system.ReportTwoStepRequired(false);
            _ = capabilities.RefreshAsync();
        }
        catch (Exception e) when (ApiError.Of(e)?.Status is 400 or 401 or 422)
        {
            Message = "That code didn't work. Check the time on your phone, then try the next code.";
        }
        catch (Exception e) when (ErrorState.From(e) is { } state)
        {
            Message = state.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(SavedRecoveryCodes))]
    public void Finish()
    {
        RecoveryCodes.Clear(); // they were shown once; don't keep them around
        Secret = null;
        OtpauthUri = null;
        Step = EnableTwoFactorStep.Done;
    }

    /// <summary>"Copy all" and "Save as file": the codes as plain text, one per line, with a heading.</summary>
    public string RecoveryCodesText() =>
        "Substratal recovery codes. Each works once. Keep them somewhere safe." + Environment.NewLine + Environment.NewLine
        + string.Join(Environment.NewLine, RecoveryCodes);
}

/// <summary>ACC-06 Turn off two-step verification, with a current code or a recovery code. It needs step-up too.</summary>
public sealed partial class DisableTwoFactorViewModel(SubstratalApiClient api, CapabilitiesService capabilities) : ObservableObject
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DisableCommand))]
    public partial string Code { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DisableCommand))]
    public partial bool UseRecoveryCode { get; set; }

    [ObservableProperty] public partial string? Message { get; set; }
    [ObservableProperty] public partial bool Succeeded { get; set; }

    bool CanDisable() => UseRecoveryCode ? Code.Trim().Length > 0 : Code.Trim().Length == 6 && Code.Trim().All(char.IsAsciiDigit);

    [RelayCommand(CanExecute = nameof(CanDisable))]
    public async Task DisableAsync()
    {
        Message = null;
        try
        {
            var code = Code.Trim();
            await api.Users["me"].Mfa.Totp.Disable.PostAsync(UseRecoveryCode
                ? new DisablePostRequestBody { RecoveryCode = code }
                : new DisablePostRequestBody { Code = code });
            Succeeded = true;
            _ = capabilities.RefreshAsync();
        }
        catch (Exception e) when (ApiError.Of(e)?.Status == (int)HttpStatusCode.Unauthorized)
        {
            Message = "That code didn't work. Check it and try again.";
        }
        catch (Exception e) when (ApiError.Of(e)?.Status == (int)HttpStatusCode.TooManyRequests)
        {
            Message = "Too many attempts. Wait a few minutes, then try again.";
        }
        catch (Exception e) when (ErrorState.From(e) is { } state)
        {
            Message = state.Message;
        }
    }
}

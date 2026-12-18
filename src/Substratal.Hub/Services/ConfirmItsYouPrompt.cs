using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Substratal.Hub.Core.Auth;

namespace Substratal.Hub.Services;

/// <summary>
/// GLB-03 <b>Confirm it's you</b>: a ContentDialog asking for a TOTP code (or a recovery code) when an operation
/// needs step-up. Wrong codes keep the dialog open with the reason; Cancel returns the original
/// <c>403 reauthentication_required</c> to the caller.
/// It offers TOTP and recovery codes; passkeys follow once the app registers them (Windows WebAuthn).
/// <para>
/// WinUI allows one open ContentDialog per window. A screen must not make a step-up call (suspend, delete, a platform
/// role change, turning off two-step…) while its own ContentDialog is still open: close it, call, and reopen on
/// failure, as <see cref="Views.DisableTwoFactorDialog"/> does.
/// </para>
/// </summary>
public sealed class ConfirmItsYouPrompt : IStepUpPrompt
{
    public Task<bool> ConfirmAsync(Func<StepUpProof, CancellationToken, Task<StepUpOutcome>> verify, CancellationToken cancellationToken)
    {
        // Called from a network handler, so possibly off the UI thread: show the dialog on the window's dispatcher.
        var window = App.MainWindow;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!window.DispatcherQueue.TryEnqueue(async () =>
            {
                try { done.TrySetResult(await ShowAsync(window, verify, cancellationToken)); }
                catch (Exception e) { done.TrySetException(e); }
            }))
            done.TrySetResult(false);
        return done.Task;
    }

    static async Task<bool> ShowAsync(MainWindow window, Func<StepUpProof, CancellationToken, Task<StepUpOutcome>> verify, CancellationToken cancellationToken)
    {
        var code = new TextBox
        {
            Header = "Code from your authenticator app",
            InputScope = new Microsoft.UI.Xaml.Input.InputScope { Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.NumericPin) } },
            IsSpellCheckEnabled = false,
            MaxLength = 6,
        };
        var useRecovery = new ToggleSwitch { Header = "Use a recovery code instead" };
        useRecovery.Toggled += (_, _) =>
        {
            code.Header = useRecovery.IsOn ? "Recovery code" : "Code from your authenticator app";
            code.MaxLength = useRecovery.IsOn ? 64 : 6;
            code.Text = "";
        };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = false };

        var dialog = new ContentDialog
        {
            XamlRoot = window.Content.XamlRoot,
            Title = "Confirm it's you",
            PrimaryButtonText = "Confirm",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel
            {
                Spacing = 12,
                MinWidth = 360,
                Children =
                {
                    new TextBlock { Text = "This change needs a recent check of your second factor.", TextWrapping = TextWrapping.Wrap },
                    code,
                    useRecovery,
                    error,
                },
            },
        };

        var confirmed = false;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var value = code.Text.Trim();
            if (value.Length == 0 || (!useRecovery.IsOn && (value.Length != 6 || !value.All(char.IsAsciiDigit))))
            {
                args.Cancel = true;
                (error.Message, error.IsOpen) = (useRecovery.IsOn ? "Enter a recovery code." : "Enter the 6-digit code.", true);
                return;
            }

            var deferral = args.GetDeferral();
            try
            {
                var outcome = await verify(useRecovery.IsOn ? StepUpProof.Recovery(value) : StepUpProof.Totp(value), cancellationToken);
                if (outcome.Succeeded)
                {
                    confirmed = true;
                    return;
                }
                args.Cancel = true;
                (error.Message, error.IsOpen) = (outcome.Message ?? "That didn't work. Try again.", true);
                code.Text = "";
                if (outcome.RetryAfter is not null) dialog.IsPrimaryButtonEnabled = false; // too many attempts: wait it out
            }
            finally
            {
                deferral.Complete();
            }
        };

        using var cancel = cancellationToken.Register(() => window.DispatcherQueue.TryEnqueue(dialog.Hide));
        await dialog.ShowAsync();
        return confirmed;
    }
}

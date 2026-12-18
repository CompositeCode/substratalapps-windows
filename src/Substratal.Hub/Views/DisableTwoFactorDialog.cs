using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Substratal.Hub.Core.ViewModels;

namespace Substratal.Hub.Views;

/// <summary>
/// ACC-06 Turn off two-step verification. Windows container: ContentDialog, DefaultButton = Close. The API also asks
/// for step-up, which <see cref="Services.ConfirmItsYouPrompt"/> handles before this call completes.
/// </summary>
public static class DisableTwoFactorDialog
{
    /// <summary>Returns true when two-step verification was turned off.</summary>
    public static async Task<bool> ShowAsync(XamlRoot root)
    {
        var vm = App.Services.GetRequiredService<DisableTwoFactorViewModel>();
        var code = new TextBox
        {
            Header = "Code from your authenticator app",
            InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } },
            MaxLength = 6,
            IsSpellCheckEnabled = false,
        };
        code.TextChanged += (_, _) => vm.Code = code.Text;
        var useRecovery = new ToggleSwitch { Header = "Use a recovery code instead" };
        useRecovery.Toggled += (_, _) =>
        {
            vm.UseRecoveryCode = useRecovery.IsOn;
            code.Header = useRecovery.IsOn ? "Recovery code" : "Code from your authenticator app";
            code.MaxLength = useRecovery.IsOn ? 64 : 6;
            code.Text = "";
        };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Turn off two-step verification?",
            Content = new StackPanel
            {
                Spacing = 12,
                MinWidth = 360,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Signing in will need only your password. Staff accounts can't use admin features without it.",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    code,
                    useRecovery,
                    error,
                },
            },
            PrimaryButtonText = "Turn off",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        // Only one ContentDialog can be open at a time, and the call below may need GLB-03 "Confirm it's you". So the
        // dialog closes before the call, and reopens with the reason if it fails.
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (vm.DisableCommand.CanExecute(null)) return;
            (error.Message, error.IsOpen) = (useRecovery.IsOn ? "Enter a recovery code." : "Enter the 6-digit code.", true);
            args.Cancel = true;
        };

        while (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await vm.DisableAsync();
            if (vm.Succeeded) break;
            (error.Message, error.IsOpen) = (vm.Message ?? "That didn't work. Try again.", true);
            code.Text = "";
        }
        return vm.Succeeded;
    }
}

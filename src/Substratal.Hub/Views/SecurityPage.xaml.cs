using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Substratal.Hub.Core.ViewModels;

namespace Substratal.Hub.Views;

/// <summary>ACC-04 Security: password, two-step verification, and where you're signed in.</summary>
public sealed partial class SecurityPage : Page, IScreenPage, IRefreshable
{
    public SecurityViewModel ViewModel { get; } = App.Services.GetRequiredService<SecurityViewModel>();
    public ScreenTarget? Target { get; private set; }

    bool syncingSwitch;

    public SecurityPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        Target = e.Parameter as ScreenTarget;
        await ViewModel.LoadAsync();
    }

    public void Refresh() => ViewModel.LoadCommand.Execute(null);

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SecurityViewModel.MfaEnabled):
                SetSwitch(ViewModel.MfaEnabled);
                break;
            case nameof(SecurityViewModel.Notice):
                NoticeBar.Message = ViewModel.Notice ?? "";
                NoticeBar.IsOpen = ViewModel.Notice is not null;
                break;
        }
    }

    void SetSwitch(bool on)
    {
        syncingSwitch = true;
        TwoStepSwitch.IsOn = on;
        syncingSwitch = false;
    }

    // On → ACC-05 (the wizard). Off → ACC-06 (a confirm dialog), which needs step-up as well.
    async void OnTwoStepToggled(object sender, RoutedEventArgs e)
    {
        if (syncingSwitch || TwoStepSwitch.IsOn == ViewModel.MfaEnabled) return;
        if (TwoStepSwitch.IsOn)
        {
            SetSwitch(false);
            this.Shell()?.Open("ACC-05", null);
            return;
        }

        var turnedOff = await DisableTwoFactorDialog.ShowAsync(XamlRoot);
        if (turnedOff)
        {
            ViewModel.Notice = "Two-step verification is off.";
            await ViewModel.LoadAsync();
        }
        else
        {
            SetSwitch(true);
        }
    }

    async void OnSignOutOthers(object sender, RoutedEventArgs e)
    {
        // COPY-AND-STATES → "Sign out everywhere".
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Sign out of all other sessions?",
            Content = new TextBlock
            {
                Text = "Every other device will need to sign in again and will stop receiving push notifications until then.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Sign out",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.SignOutOthersAsync();
    }

    async void OnRevoke(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is SessionRow session) await ViewModel.RevokeAsync(session);
    }

    void OnChangePassword(object sender, RoutedEventArgs e) => this.Shell()?.Open("ACC-03", null);
}

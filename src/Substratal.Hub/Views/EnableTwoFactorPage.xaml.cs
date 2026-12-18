using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using QRCoder;
using Substratal.Hub.Core.Auth;
using Substratal.Hub.Core.ViewModels;
using Substratal.Hub.Services;
using Windows.Storage.Pickers;

namespace Substratal.Hub.Views;

/// <summary>ACC-05 Turn on two-step verification with an authenticator app.</summary>
public sealed partial class EnableTwoFactorPage : Page, IScreenPage
{
    public EnableTwoFactorViewModel ViewModel { get; } = App.Services.GetRequiredService<EnableTwoFactorViewModel>();
    public ScreenTarget? Target { get; private set; }

    IDisposable? captureExclusion;

    public EnableTwoFactorPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
        Unloaded += (_, _) => EndSecretDisplay();
        Show();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Target = e.Parameter as ScreenTarget;

    // Leaving mid-way: cancelling before confirming leaves two-step off, with nothing to clean up on the server.
    protected override void OnNavigatedFrom(NavigationEventArgs e) => EndSecretDisplay();

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EnableTwoFactorViewModel.Step) or nameof(EnableTwoFactorViewModel.Message) or nameof(EnableTwoFactorViewModel.IsBusy) or nameof(EnableTwoFactorViewModel.NeedsFreshSignIn):
                Show();
                break;
            case nameof(EnableTwoFactorViewModel.OtpauthUri):
                QrImage.Source = ViewModel.OtpauthUri is { } uri ? RenderQr(uri) : null;
                break;
        }
    }

    void Show()
    {
        var step = ViewModel.Step;
        StartPanel.Visibility = step == EnableTwoFactorStep.Start ? Visibility.Visible : Visibility.Collapsed;
        ScanPanel.Visibility = step == EnableTwoFactorStep.Scan ? Visibility.Visible : Visibility.Collapsed;
        RecoveryPanel.Visibility = step == EnableTwoFactorStep.RecoveryCodes ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = !ViewModel.IsBusy;
        StartProgress.IsActive = ViewModel.IsBusy && step == EnableTwoFactorStep.Start;
        SignInAgainButton.Visibility = ViewModel.NeedsFreshSignIn ? Visibility.Visible : Visibility.Collapsed;

        MessageBar.Message = ViewModel.Message ?? "";
        MessageBar.IsOpen = ViewModel.Message is not null;
        MessageBar.Severity = step == EnableTwoFactorStep.Done ? InfoBarSeverity.Informational : InfoBarSeverity.Error;

        // The setup key and the recovery codes are secrets: keep the window out of screenshots while they show.
        if (step is EnableTwoFactorStep.Scan or EnableTwoFactorStep.RecoveryCodes) captureExclusion ??= Secrets.ExcludeFromCapture(App.MainWindow);
        else EndSecretDisplay();

        if (step == EnableTwoFactorStep.Scan) CodeBox.Focus(FocusState.Programmatic);
        if (step == EnableTwoFactorStep.Done) this.Shell()?.Open("ACC-04", null);
    }

    void EndSecretDisplay()
    {
        captureExclusion?.Dispose();
        captureExclusion = null;
    }

    static BitmapImage RenderQr(string uri)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(uri, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(pixelsPerModule: 8);
        var image = new BitmapImage();
        using var stream = new MemoryStream(png);
        image.SetSource(stream.AsRandomAccessStream());
        return image;
    }

    async void OnStart(object sender, RoutedEventArgs e) => await ViewModel.StartAsync();

    // 403 recent_sign_in_required: a first method needs a password sign-in within 10 minutes. Sign out and back in.
    async void OnSignInAgain(object sender, RoutedEventArgs e) =>
        await App.Services.GetRequiredService<SessionManager>().SignOutAsync();

    void OnCopySetupKey(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Secret is { } secret) Secrets.Copy(secret);
    }

    void OnCopyCodes(object sender, RoutedEventArgs e) => Secrets.Copy(ViewModel.RecoveryCodesText());

    async void OnSaveCodes(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker { SuggestedFileName = "Substratal recovery codes", SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeChoices.Add("Text", [".txt"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        if (await picker.PickSaveFileAsync() is { } file)
            await Windows.Storage.FileIO.WriteTextAsync(file, ViewModel.RecoveryCodesText());
    }
}

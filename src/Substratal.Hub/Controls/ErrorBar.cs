using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Substratal.Hub.Core.Api;
using Windows.ApplicationModel.DataTransfer;

namespace Substratal.Hub.Controls;

/// <summary>
/// The one way a screen shows a failure (GLB-03, COPY-AND-STATES): the spec's sentence, Retry where retrying makes
/// sense, and "Details" with the request ID support needs. Bind <see cref="State"/> to a view model's
/// <see cref="ErrorState"/>; null hides it. Offline failures are left to the GLB-03 Offline banner.
/// </summary>
public sealed partial class ErrorBar : UserControl
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(ErrorState), typeof(ErrorBar), new PropertyMetadata(null, (d, _) => ((ErrorBar)d).Update()));

    public static readonly DependencyProperty RetryCommandProperty = DependencyProperty.Register(
        nameof(RetryCommand), typeof(ICommand), typeof(ErrorBar), new PropertyMetadata(null, (d, _) => ((ErrorBar)d).Update()));

    readonly InfoBar bar = new() { IsClosable = false, IsOpen = false };
    readonly Button retry = new() { Content = "Retry" };
    readonly Expander details = new() { Header = "Details", HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBlock detailText = new() { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };
    readonly Button copy = new() { Content = "Copy request ID" };

    public ErrorBar()
    {
        retry.Click += (_, _) => RetryCommand?.Execute(null);
        copy.Click += (_, _) =>
        {
            if (State?.RequestId is not { } id) return;
            var package = new DataPackage();
            package.SetText(id);
            Clipboard.SetContent(package);
        };
        details.Content = new StackPanel { Spacing = 8, Children = { detailText, copy } };
        bar.Content = details;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(bar, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        Content = bar;
        Update();
    }

    public ErrorState? State
    {
        get => (ErrorState?)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public ICommand? RetryCommand
    {
        get => (ICommand?)GetValue(RetryCommandProperty);
        set => SetValue(RetryCommandProperty, value);
    }

    void Update()
    {
        var state = State;
        // Offline has its own app-wide banner; validation errors belong next to their fields.
        var show = state is { Kind: not (ErrorKind.Offline or ErrorKind.Validation) };
        Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        bar.IsOpen = show;
        if (state is null || !show) return;

        bar.Severity = state.Kind is ErrorKind.Forbidden or ErrorKind.NotFound ? InfoBarSeverity.Warning : InfoBarSeverity.Error;
        bar.Message = state.Message;
        bar.ActionButton = state.CanRetry && RetryCommand is not null ? retry : null;

        var lines = new List<string>();
        if (state.Code is { } code) lines.Add($"Code: {code}");
        if (state.RequestId is { } id) lines.Add($"Request ID: {id}");
        if (state.Technical is { } technical) lines.Add(technical);
        detailText.Text = string.Join(Environment.NewLine, lines);
        details.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        copy.Visibility = state.RequestId is null ? Visibility.Collapsed : Visibility.Visible;
    }
}

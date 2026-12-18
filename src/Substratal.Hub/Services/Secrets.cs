using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;

namespace Substratal.Hub.Services;

/// <summary>
/// Handling for secrets on screen and on the clipboard (CLIENT-ARCHITECTURE §11, PLATFORM-SPEC §3–4): recovery codes,
/// setup keys and API key secrets are kept out of clipboard history and roaming, cleared after 60 seconds, and the
/// window is excluded from screen capture while one is visible.
/// </summary>
public static partial class Secrets
{
    static readonly TimeSpan ClipboardLifetime = TimeSpan.FromSeconds(60);
    static int copyGeneration;

    /// <summary>Copies a secret: not in clipboard history, not roamed, and cleared after 60 s unless replaced.</summary>
    public static void Copy(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContentWithOptions(package, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });

        var generation = Interlocked.Increment(ref copyGeneration);
        var queue = DispatcherQueue.GetForCurrentThread();
        var timer = queue?.CreateTimer();
        if (timer is null) return;
        timer.Interval = ClipboardLifetime;
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            // Clear only if nothing newer was copied by us since.
            if (generation == copyGeneration) Clipboard.Clear();
        };
        timer.Start();
    }

    /// <summary>
    /// Excludes the window from screenshots and screen sharing while the returned scope is alive
    /// (<c>WDA_EXCLUDEFROMCAPTURE</c>; on older Windows it falls back to a black window in captures).
    /// </summary>
    public static IDisposable ExcludeFromCapture(Window window)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture);
        return new Scope(() => SetWindowDisplayAffinity(hwnd, WdaNone));
    }

    const uint WdaNone = 0x00;
    const uint WdaExcludeFromCapture = 0x11;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    sealed class Scope(Action dispose) : IDisposable
    {
        int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) dispose();
        }
    }
}

using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

/// <summary>
/// Observe retirement of an already identified browser. Create and dispose on the
/// WebView dispatcher, and subscribe before releasing its controllers. This watch
/// neither closes controllers nor proves the caller has blocked new ones.
/// </summary>
internal sealed class BrowserProcessExitWatch : IDisposable
{
    private readonly CoreWebView2Environment environment;
    private readonly uint processId;
    private readonly TaskCompletionSource<CoreWebView2BrowserProcessExitKind> exit =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal BrowserProcessExitWatch(CoreWebView2Environment environment, uint processId)
    {
        ArgumentOutOfRangeException.ThrowIfZero(processId);
        this.environment = environment;
        this.processId = processId;
        environment.BrowserProcessExited += OnBrowserProcessExited;
    }

    internal bool HasExited => exit.Task.IsCompletedSuccessfully;

    internal async Task WaitForNormalExitAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var kind = await exit.Task.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (kind != CoreWebView2BrowserProcessExitKind.Normal)
            throw new InvalidOperationException($"WebView2 browser PID {processId} exited abnormally ({kind}).");
    }

    private void OnBrowserProcessExited(object? sender, CoreWebView2BrowserProcessExitedEventArgs args)
    {
        if (args.BrowserProcessId == processId)
            exit.TrySetResult(args.BrowserProcessExitKind);
    }

    public void Dispose()
    {
        environment.BrowserProcessExited -= OnBrowserProcessExited;
        exit.TrySetCanceled();
    }
}

namespace WinPEExplorer.App;

/// <summary>
/// Runs an asynchronous UI action from an event handler. An event handler cannot await, so an
/// exception would otherwise end up in the application-wide handler; here a cancelled action is
/// ignored and any other failure is shown to the examiner, and the window stays usable.
/// </summary>
internal static class UiTask
{
    public static async void Run(IWin32Window? owner, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // The examiner cancelled; the action reports that itself where it matters.
        }
#pragma warning disable CA1031 // The last line of defence for UI actions: every failure is shown, none is swallowed.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            MessageBox.Show(owner, exception.Message, "WinPEExplorer - operation failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

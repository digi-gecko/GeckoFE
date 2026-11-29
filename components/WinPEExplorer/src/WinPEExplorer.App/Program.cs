namespace WinPEExplorer.App;

internal static class Program
{
    /// <summary>Arguments: an optional folder to open, either bare or as "--path folder".</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // An unexpected error in an event handler is reported and the window stays open.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, eventArgs) => MessageBox.Show(
            eventArgs.Exception.Message, "File Explorer - unexpected error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        var initialPath = GetOptionValue(args, "--path") ?? args.FirstOrDefault(static argument => !argument.StartsWith("--", StringComparison.Ordinal));
        Application.Run(new ExplorerForm(initialPath));
    }

    private static string? GetOptionValue(string[] args, string option)
    {
        for (var index = 0; index < args.Length - 1; index++)
        {
            if (args[index].Equals(option, StringComparison.OrdinalIgnoreCase))
            {
                return args[index + 1];
            }
        }

        return null;
    }
}

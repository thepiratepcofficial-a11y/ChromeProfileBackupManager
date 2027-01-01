namespace ChromeProfileBackup.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // Optional: a .cpb file passed on the command line (file association) opens on Restore.
        var packageArg = args.FirstOrDefault(a => a.EndsWith(".cpb", StringComparison.OrdinalIgnoreCase));
        Application.Run(new MainForm(packageArg));
    }
}

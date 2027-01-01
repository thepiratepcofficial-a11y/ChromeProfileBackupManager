namespace ChromeProfileBackup.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Elevated live-backup helper: same exe, relaunched with the runas verb
        // for the VSS snapshot. No UI; job file carries no password (named pipe).
        int helperIndex = Array.FindIndex(args,
            a => a.Equals("--elevated-backup", StringComparison.OrdinalIgnoreCase));
        if (helperIndex >= 0 && helperIndex + 1 < args.Length)
            return ElevatedBackup.RunHelper(args[helperIndex + 1]);

        ApplicationConfiguration.Initialize();
        // Optional: a .cpb file passed on the command line (file association) opens on Restore.
        var packageArg = args.FirstOrDefault(a => a.EndsWith(".cpb", StringComparison.OrdinalIgnoreCase));
        Application.Run(new MainForm(packageArg));
        return 0;
    }
}

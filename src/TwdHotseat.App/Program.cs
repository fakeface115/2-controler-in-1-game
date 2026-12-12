using TwdHotseat.Core.Services;

namespace TwdHotseat.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0].Equals("--watchdog", StringComparison.OrdinalIgnoreCase))
        {
            return CloakWatchdog.RunAsync(args).GetAwaiter().GetResult();
        }

        // The watchdog must be able to run alongside its parent.
        using var instance = new Mutex(false, @"Local\TwdHotseat.GamepadMerger", out bool created);
        if (!created) return 0;

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}

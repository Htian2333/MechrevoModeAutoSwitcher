using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MechrevoModeSwitcher.Core;
using MechrevoModeSwitcher.Gcu;
using MechrevoModeSwitcher.UI;

namespace MechrevoModeSwitcher;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--probe", StringComparison.OrdinalIgnoreCase)))
        {
            return ProbeRunner.RunAsync().GetAwaiter().GetResult();
        }

        CpuPlacement.Apply();

        using var single = new SingleInstance();
        if (!single.IsFirstInstance)
        {
            single.SignalShow();
            return 0;
        }

        var lifetime = new ClassicDesktopStyleApplicationLifetime
        {
            Args = args,
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };

        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace()
            .SetupWithLifetime(lifetime);

        single.StartShowListener(() =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (Application.Current is App app)
                {
                    app.ShowMainWindowFromOtherInstance();
                }
            });
        });

        return lifetime.Start(args);
    }
}

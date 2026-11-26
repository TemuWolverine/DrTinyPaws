using System;
using Avalonia;
using Avalonia.ReactiveUI;

namespace DrTinyPaws.Desktop;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        try
        {
            DrTinyPaws.Services.ServiceLocator.NotificationService = new DrTinyPaws.Desktop.Services.WindowsNotificationService();
            DrTinyPaws.Services.ServiceLocator.SecureStorage = new DrTinyPaws.Desktop.Services.DesktopSecureStorage();
            DrTinyPaws.Services.ServiceLocator.OAuthLauncher = new DrTinyPaws.Desktop.Services.DesktopOAuthLauncher();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex.ToString());
            throw;
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .UseReactiveUI()
            .LogToTrace();
}

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DrTinyPaws.ViewModels;
using DrTinyPaws.Views;
using ReactiveUI;
using Splat;
using System;

namespace DrTinyPaws;

public partial class App : Application
{
    public override void Initialize()
    {
        RegisterViews();
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS())
        {
            this.AttachDeveloperTools();
        }
#endif
    }

    private static void RegisterViews()
    {
        var locator = new RxViewLocator();
        Locator.CurrentMutable.RegisterConstant<IViewLocator>(locator);
        Locator.CurrentMutable.Register(() => new DashboardView(), typeof(IViewFor<DashboardViewModel>));
        Locator.CurrentMutable.Register(() => new TakeMedicationView(), typeof(IViewFor<TakeMedicationViewModel>));
        Locator.CurrentMutable.Register(() => new MedicationManagementView(), typeof(IViewFor<MedicationManagementViewModel>));
        Locator.CurrentMutable.Register(() => new MedicationEditView(), typeof(IViewFor<MedicationEditViewModel>));
        Locator.CurrentMutable.Register(() => new DoseGroupManagementView(), typeof(IViewFor<DoseGroupManagementViewModel>));
        Locator.CurrentMutable.Register(() => new SettingsView(), typeof(IViewFor<SettingsViewModel>));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        try
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.MainWindow = new MainWindow
                {
                    DataContext = new MainViewModel()
                };
            }
            else if (ApplicationLifetime is IActivityApplicationLifetime singleViewFactoryApplicationLifetime)
            {
                singleViewFactoryApplicationLifetime.MainViewFactory = () => new MainView { DataContext = new MainViewModel() };
            }
            else if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
            {
                singleViewPlatform.MainView = new MainView
                {
                    DataContext = new MainViewModel()
                };
            }

            base.OnFrameworkInitializationCompleted();
            _ = DrTinyPaws.Services.ServiceLocator.SyncService.InitializeAsync();
            if (DrTinyPaws.Services.ServiceLocator.UpdateService.IsSupported)
            {
                _ = DrTinyPaws.Services.ServiceLocator.UpdateService.CheckForUpdatesAsync();
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            try
            {
                var logDir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DrTinyPaws");
                System.IO.Directory.CreateDirectory(logDir);
                System.IO.File.WriteAllText(System.IO.Path.Combine(logDir, "error.txt"), ex.ToString());
            }
            catch
            {
                // Best-effort crash log
            }
            throw;
        }
    }
}
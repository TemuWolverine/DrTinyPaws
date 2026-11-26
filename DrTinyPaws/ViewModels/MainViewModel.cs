using DrTinyPaws.Services;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.Threading.Tasks;

namespace DrTinyPaws.ViewModels;

public partial class MainViewModel : ReactiveObject
{
    private readonly IDataStore _dataStore;
    private readonly INavigationService _navigationService;
    private readonly INotificationService _notificationService;
    private NavDestination _activeDestination = NavDestination.Dashboard;

    public DashboardViewModel Dashboard { get; }

    public NavDestination ActiveDestination
    {
        get => _activeDestination;
        set
        {
            if (_activeDestination == value) return;
            this.RaiseAndSetIfChanged(ref _activeDestination, value);
            this.RaisePropertyChanged(nameof(IsDashboardActive));
            this.RaisePropertyChanged(nameof(IsLogIntakeActive));
            this.RaisePropertyChanged(nameof(IsMedicationsActive));
            this.RaisePropertyChanged(nameof(IsGroupPresetsActive));
            this.RaisePropertyChanged(nameof(IsSettingsActive));
        }
    }

    public bool IsDashboardActive => ActiveDestination == NavDestination.Dashboard;
    public bool IsLogIntakeActive => ActiveDestination == NavDestination.LogIntake;
    public bool IsMedicationsActive => ActiveDestination == NavDestination.Medications;
    public bool IsGroupPresetsActive => ActiveDestination == NavDestination.GroupPresets;
    public bool IsSettingsActive => ActiveDestination == NavDestination.Settings;

    [Reactive] public partial bool IsRailExpanded { get; set; }

    public MainViewModel() :
        this(ServiceLocator.DataStore, ServiceLocator.NotificationService, ServiceLocator.NavigationService)
    {
    }

    public MainViewModel(IDataStore dataStore, INotificationService notificationService, INavigationService? navigationService = null)
    {
        _dataStore = dataStore;
        _notificationService = notificationService;
        _navigationService = navigationService ?? ServiceLocator.NavigationService;

        if (_navigationService is NavigationService navService)
        {
            navService.SectionResetToDashboard += () => ActiveDestination = NavDestination.Dashboard;
        }

        Dashboard = new DashboardViewModel(_navigationService, _dataStore, _notificationService);
    }

    [ReactiveCommand]
    public void ToggleRail()
    {
        IsRailExpanded = !IsRailExpanded;
    }

    [ReactiveCommand]
    public Task NavigateToDashboardAsync() => NavigateToPageAsync(NavDestination.Dashboard);

    [ReactiveCommand]
    public Task NavigateToGroupPresetsAsync()
    {
        var vm = new DoseGroupManagementViewModel(_dataStore, _navigationService);
        return NavigateToPageAsync(NavDestination.GroupPresets, vm, vm.InitializeAsync);
    }

    [ReactiveCommand]
    public Task NavigateToMedicationsAsync()
    {
        var vm = new MedicationManagementViewModel(_dataStore, _navigationService);
        return NavigateToPageAsync(NavDestination.Medications, vm, vm.InitializeAsync);
    }

    [ReactiveCommand]
    public Task NavigateToSettingsAsync() => NavigateToPageAsync(NavDestination.Settings, new SettingsViewModel(_dataStore, _navigationService));

    [ReactiveCommand]
    public Task NavigateToTakeMedicationAsync()
    {
        var vm = new TakeMedicationViewModel(_dataStore, _navigationService);
        return NavigateToPageAsync(NavDestination.LogIntake, vm, () => vm.InitializeAsync());
    }

    private async Task NavigateToPageAsync(NavDestination destination, ViewModelBase? vm = null, Func<Task>? initialize = null)
    {
        ActiveDestination = destination;
        if (initialize != null)
        {
            await initialize();
        }

        await _navigationService.SwitchSectionAsync(vm);
    }
}
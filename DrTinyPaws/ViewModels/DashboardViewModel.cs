using DrTinyPaws.Models;
using DrTinyPaws.Services;
using DrTinyPaws.Services.Updates;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.ViewModels;

public partial class DashboardViewModel : ViewModelBase
{
    private readonly IDataStore _dataStore;
    private readonly INotificationService _notificationService;
    private readonly IUpdateService _updateService;
    private MedicationIntake? _editingIntake;
    private MedicationIntake? _lastDeletedIntake;
    private CancellationTokenSource? _undoCts;
    private bool _updateBannerDismissed;
    [Reactive] public partial WeeklyChartViewModel ChartViewModel { get; set; }
    public ObservableCollection<DoseGroup> DoseGroups { get; } = [];
    [Reactive] public partial DateTimeOffset EditingIntakeDate { get; set; } = DateTimeOffset.Now;
    [Reactive] public partial int EditingIntakeQuantity { get; set; } = 1;
    [Reactive] public partial TimeSpan EditingIntakeTime { get; set; } = DateTime.Now.TimeOfDay;
    [Reactive] public partial string EditingIntakeTitle { get; set; } = string.Empty;
    [Reactive] public partial bool IsEditingIntakeTime { get; set; }
    public ObservableCollection<Medication> LastAddedMedications { get; } = [];
    public ObservableCollection<Medication> Medications { get; } = [];
    [Reactive] public partial string NotificationBanner { get; set; } = string.Empty;
    public ObservableCollection<MedicationIntake> RecentIntakes { get; } = [];
    [Reactive] public partial bool ShowNotificationBanner { get; set; }
    [Reactive] public partial bool ShowUndoBanner { get; set; }
    [Reactive] public partial int TotalDosesThisWeek { get; set; }
    [Reactive] public partial int TotalDosesToday { get; set; }
    [Reactive] public partial string UndoBannerMessage { get; set; } = string.Empty;
    [Reactive] public partial bool IsQuickAddMenuOpen { get; set; }
    [Reactive] public partial bool ShowUpdateBanner { get; set; }
    [Reactive] public partial string UpdateBannerMessage { get; set; } = string.Empty;
    [Reactive] public partial bool CanDownloadUpdate { get; set; }
    [Reactive] public partial bool IsDownloadingUpdate { get; set; }
    [Reactive] public partial bool IsUpdateReadyToRestart { get; set; }
    [Reactive] public partial int UpdateDownloadProgress { get; set; }

    public DashboardViewModel(
        INavigationService? navigationService,
        IDataStore dataStore,
        INotificationService notificationService,
        IUpdateService? updateService = null)
        : base(navigationService)
    {
        _dataStore = dataStore;
        _notificationService = notificationService;
        _updateService = updateService ?? ServiceLocator.UpdateService;
        ChartViewModel = new WeeklyChartViewModel(navigationService);

        ChartViewModel.WeekChanged += () =>
        {
            _ = LoadChartAndIntakesAsync();
        };

        _dataStore.DataChanged += (s, e) =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _ = RefreshDataAsync();
            });
        };

        if (_notificationService is DefaultNotificationService defaultNotif)
        {
            defaultNotif.NotificationReceived += (title, message) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    NotificationBanner = $"{title}: {message}";
                    ShowNotificationBanner = true;
                });
            };
        }

        _updateService.StatusChanged += (_, status) => ApplyUpdateStatus(status);
        ApplyUpdateStatus(_updateService.CurrentStatus);

        _ = InitializeAsync();
    }

    [ReactiveCommand]
    public void BeginEditIntakeTime(MedicationIntake intake)
    {
        if (intake == null)
            return;

        IsQuickAddMenuOpen = false;
        _editingIntake = intake;
        EditingIntakeTitle = string.IsNullOrWhiteSpace(intake.MedicationDosage)
            ? intake.MedicationName
            : $"{intake.MedicationName} · {intake.MedicationDosage}";
        EditingIntakeQuantity = Math.Max(1, intake.Quantity);
        EditingIntakeDate = new DateTimeOffset(DateTime.SpecifyKind(intake.TakenAt.Date, DateTimeKind.Local));
        EditingIntakeTime = intake.TakenAt.TimeOfDay;
        IsEditingIntakeTime = true;
    }

    [ReactiveCommand]
    public void IncrementEditingIntakeQuantity()
    {
        if (EditingIntakeQuantity < 50)
        {
            EditingIntakeQuantity++;
        }
    }

    [ReactiveCommand]
    public void DecrementEditingIntakeQuantity()
    {
        if (EditingIntakeQuantity > 1)
        {
            EditingIntakeQuantity--;
        }
    }

    [ReactiveCommand]
    public void CancelEditIntakeTime()
    {
        _editingIntake = null;
        IsEditingIntakeTime = false;
        EditingIntakeTitle = string.Empty;
    }

    [ReactiveCommand]
    public async Task SaveEditIntakeTimeAsync()
    {
        var intake = _editingIntake;
        _editingIntake = null;
        IsEditingIntakeTime = false;
        EditingIntakeTitle = string.Empty;

        if (intake == null)
            return;

        var updatedTakenAt = EditingIntakeDate.Date.Add(EditingIntakeTime);
        await _dataStore.UpdateIntakeAsync(intake.Id, Math.Max(1, EditingIntakeQuantity), updatedTakenAt);
        await RefreshDataAsync();
    }

    [ReactiveCommand]
    public async Task DeleteEditingIntakeAsync()
    {
        var intake = _editingIntake;
        _editingIntake = null;
        IsEditingIntakeTime = false;
        EditingIntakeTitle = string.Empty;

        if (intake != null)
        {
            await DeleteIntakeAsync(intake);
        }
    }

    [ReactiveCommand]
    public async Task DeleteIntakeAsync(MedicationIntake intake)
    {
        if (intake == null)
            return;

        await _dataStore.DeleteIntakeAsync(intake.Id);
        _lastDeletedIntake = intake;
        UndoBannerMessage = $"Deleted {intake.Quantity}× {intake.MedicationName}";
        ShowUndoBanner = true;

        _undoCts?.Cancel();
        _undoCts?.Dispose();
        var cts = new CancellationTokenSource();
        _undoCts = cts;
        _ = AutoDismissUndoAsync(cts.Token);

        await RefreshDataAsync();
    }

    [ReactiveCommand]
    public async Task UndoDeleteIntakeAsync()
    {
        _undoCts?.Cancel();
        _undoCts?.Dispose();
        _undoCts = null;

        var intake = _lastDeletedIntake;
        _lastDeletedIntake = null;
        ShowUndoBanner = false;
        UndoBannerMessage = string.Empty;

        if (intake == null)
            return;

        await _dataStore.RestoreIntakeAsync(intake.Id);
        await RefreshDataAsync();
    }

    [ReactiveCommand]
    public void DismissUndoBanner()
    {
        _undoCts?.Cancel();
        _undoCts?.Dispose();
        _undoCts = null;
        _lastDeletedIntake = null;
        ShowUndoBanner = false;
        UndoBannerMessage = string.Empty;
    }

    private async Task AutoDismissUndoAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            if (token.IsCancellationRequested)
                return;

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (token.IsCancellationRequested)
                    return;

                _lastDeletedIntake = null;
                ShowUndoBanner = false;
                UndoBannerMessage = string.Empty;
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    [ReactiveCommand]
    public void DismissNotificationBanner()
    {
        ShowNotificationBanner = false;
        NotificationBanner = string.Empty;
    }

    [ReactiveCommand]
    public async Task DownloadUpdateAsync()
    {
        await _updateService.DownloadUpdatesAsync();
    }

    [ReactiveCommand]
    public void RestartToUpdate()
    {
        _updateService.ApplyUpdatesAndRestart();
    }

    [ReactiveCommand]
    public void DismissUpdateBanner()
    {
        _updateBannerDismissed = true;
        ShowUpdateBanner = false;
    }

    private void ApplyUpdateStatus(UpdateStatus status)
    {
        if (Avalonia.Application.Current != null && !Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyUpdateStatus(status));
            return;
        }

        CanDownloadUpdate = status.State == UpdateState.UpdateAvailable;
        IsDownloadingUpdate = status.State == UpdateState.Downloading;
        IsUpdateReadyToRestart = status.State == UpdateState.ReadyToRestart;
        UpdateDownloadProgress = status.DownloadProgress ?? 0;

        if (status.State == UpdateState.ReadyToRestart)
        {
            _updateBannerDismissed = false;
        }

        if (status.State is UpdateState.UpdateAvailable or UpdateState.Downloading or UpdateState.ReadyToRestart)
        {
            UpdateBannerMessage = status.Message;
            ShowUpdateBanner = !_updateBannerDismissed;
        }
        else
        {
            ShowUpdateBanner = false;
        }
    }

    public async Task InitializeAsync()
    {
        await _dataStore.InitializeAsync();
        await _notificationService.InitializeAsync();
        await RefreshDataAsync();
    }

    [ReactiveCommand]
    public async Task OpenManageGroupsAsync()
    {
        if (NavigationService == null)
            return;

        var vm = new DoseGroupManagementViewModel(_dataStore, NavigationService);
        await vm.InitializeAsync();
        await NavigationService.NavigateToAsync(vm);
    }

    [ReactiveCommand]
    public async Task OpenManageMedicationsAsync()
    {
        if (NavigationService == null)
            return;

        var vm = new MedicationManagementViewModel(_dataStore, NavigationService);
        await vm.InitializeAsync();
        await NavigationService.NavigateToAsync(vm);
    }

    [ReactiveCommand]
    public async Task OpenSettingsAsync()
    {
        if (NavigationService == null)
            return;

        var vm = new SettingsViewModel(_dataStore, NavigationService);
        await NavigationService.NavigateToAsync(vm);
    }

    [ReactiveCommand]
    public void ToggleQuickAddMenu()
    {
        IsQuickAddMenuOpen = !IsQuickAddMenuOpen;
    }

    [ReactiveCommand]
    public void CloseQuickAddMenu()
    {
        IsQuickAddMenuOpen = false;
    }

    [ReactiveCommand]
    public async Task OpenTakeMedicationAsync()
    {
        IsQuickAddMenuOpen = false;
        if (NavigationService == null)
            return;

        var vm = new TakeMedicationViewModel(_dataStore, NavigationService);
        await vm.InitializeAsync();
        await NavigationService.NavigateToAsync(vm);
    }

    [ReactiveCommand]
    public async Task QuickAddMedicationAsync(Medication medication)
    {
        IsQuickAddMenuOpen = false;
        Console.WriteLine($"[DashboardViewModel] QuickAddMedicationAsync TRIGGERED for {medication?.Name} ({medication?.Id})");
        if (medication == null || NavigationService == null)
            return;

        var vm = new TakeMedicationViewModel(_dataStore, NavigationService);
        await vm.InitializeAsync(medication.Id);
        await NavigationService.NavigateToAsync(vm);
    }

    [ReactiveCommand]
    public async Task QuickAddOtherAsync()
    {
        IsQuickAddMenuOpen = false;
        Console.WriteLine("[DashboardViewModel] QuickAddOtherAsync TRIGGERED");
        await OpenTakeMedicationAsync();
    }

    [ReactiveCommand]
    public async Task QuickTakeGroupAsync(DoseGroup group)
    {
        if (group.Items.Count == 0)
            return;

        var now = DateTime.Now;
        var intakes = group.Items.Select(item =>
            new MedicationIntake
            {
                MedicationId = item.MedicationId,
                Quantity = item.Quantity,
                TakenAt = now,
                Notes = $"From group: {group.Name}"
            }).ToList();

        await _dataStore.LogIntakesAsync(intakes);
        await RefreshDataAsync();
    }

    public async Task RefreshDataAsync()
    {
        var meds = await _dataStore.GetMedicationsAsync(includeInactive: false);
        Medications.Clear();
        foreach (var m in meds)
        {
            Medications.Add(m);
            if (!string.IsNullOrWhiteSpace(m.ReminderTime))
            {
                await _notificationService.ScheduleReminderAsync(m);
            }
        }

        var lastAdded = await _dataStore.GetLastAddedMedicationsAsync(4);
        LastAddedMedications.Clear();
        foreach (var m in lastAdded)
        {
            LastAddedMedications.Add(m);
        }

        var groups = await _dataStore.GetDoseGroupsAsync();
        DoseGroups.Clear();
        foreach (var g in groups)
        {
            DoseGroups.Add(g);
        }

        await LoadChartAndIntakesAsync();
    }

    private async Task LoadChartAndIntakesAsync()
    {
        var start = ChartViewModel.WeekStartDate.Date;
        var end = start.AddDays(7).AddTicks(-1);

        var weekIntakes = await _dataStore.GetIntakesForDateRangeAsync(start, end);
        var recent = await _dataStore.GetRecentIntakesAsync(limit: 100);

        RecentIntakes.Clear();
        foreach (var r in recent)
        {
            RecentIntakes.Add(r);
        }

        ChartViewModel.UpdateData(Medications.ToList(), weekIntakes);

        var today = DateTime.Today;
        TotalDosesToday = recent.Where(i => i.TakenAt.Date == today).Sum(i => i.Quantity);
        TotalDosesThisWeek = weekIntakes.Sum(i => i.Quantity);
    }
}
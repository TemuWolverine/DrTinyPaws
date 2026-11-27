using DrTinyPaws.Services;
using DrTinyPaws.Services.Sync;
using DrTinyPaws.Services.Updates;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reactive;
using System.Reactive.Linq;
using System.Threading.Tasks;

namespace DrTinyPaws.ViewModels;

public partial class SettingsViewModel : ViewModelBase
{
    private readonly IDataStore _dataStore;
    private readonly ISyncService _syncService;
    private readonly IUpdateService _updateService;
    private SyncProviderKind _selectedSyncProvider = SyncProviderKind.None;

    public event Action? Cancelled;
    public event Action? Saved;
    [Reactive] public partial bool ClearExistingDataOnImport { get; set; } = true;
    [Reactive] public partial string CurrentDatabasePath { get; set; } = string.Empty;
    [Reactive] public partial string CustomPathInput { get; set; } = string.Empty;
    [Reactive] public partial string ImportStatusMessage { get; set; } = string.Empty;

    [Reactive] public partial bool ImportSuccess { get; set; }
    [Reactive] public partial bool IsImporting { get; set; }
    [Reactive] public partial bool IsSuccess { get; set; }
    public Interaction<Unit, string?> OpenDatabaseFileDialog { get; } = new();
    public Interaction<Unit, string?> OpenPillLoggerFileDialog { get; } = new();

    [Reactive]
    public partial string StatusMessage { get; set; } = string.Empty;

    // Cloud Sync properties
    public IReadOnlyList<SyncProviderKind> AvailableSyncProviders { get; } =
    [
        SyncProviderKind.None,
        SyncProviderKind.Nextcloud,
        SyncProviderKind.OneDrive,
        SyncProviderKind.GoogleDrive,
        SyncProviderKind.LocalFolder
    ];

    public SyncProviderKind SelectedSyncProvider
    {
        get => _selectedSyncProvider;
        set
        {
            if (_selectedSyncProvider == value) return;
            this.RaiseAndSetIfChanged(ref _selectedSyncProvider, value);
            this.RaisePropertyChanged(nameof(IsNextcloudSelected));
            this.RaisePropertyChanged(nameof(IsOneDriveSelected));
            this.RaisePropertyChanged(nameof(IsGoogleDriveSelected));
            this.RaisePropertyChanged(nameof(IsLocalFolderSelected));
            this.RaisePropertyChanged(nameof(IsSyncProviderSelected));
        }
    }

    public bool IsSyncProviderSelected => SelectedSyncProvider != SyncProviderKind.None;
    public bool IsNextcloudSelected => SelectedSyncProvider == SyncProviderKind.Nextcloud;
    public bool IsOneDriveSelected => SelectedSyncProvider == SyncProviderKind.OneDrive;
    public bool IsGoogleDriveSelected => SelectedSyncProvider == SyncProviderKind.GoogleDrive;
    public bool IsLocalFolderSelected => SelectedSyncProvider == SyncProviderKind.LocalFolder;

    [Reactive] public partial string NextcloudServerUrl { get; set; } = string.Empty;
    [Reactive] public partial string NextcloudUsername { get; set; } = string.Empty;
    [Reactive] public partial string NextcloudAppPassword { get; set; } = string.Empty;
    [Reactive] public partial string OneDriveClientId { get; set; } = string.Empty;
    [Reactive] public partial string GoogleDriveClientId { get; set; } = string.Empty;
    [Reactive] public partial string LocalSyncFolderInput { get; set; } = string.Empty;
    [Reactive] public partial string SyncStatusMessage { get; set; } = string.Empty;
    [Reactive] public partial string LastSyncedText { get; set; } = string.Empty;
    [Reactive] public partial bool IsSyncing { get; set; }

    // App Updates properties
    public bool ShowUpdateSection => !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS();
    public bool IsUpdateSupported => _updateService.IsSupported;
    public string CurrentAppVersion => $"v{_updateService.CurrentVersion}";
    [Reactive] public partial string UpdateStatusMessage { get; set; } = string.Empty;
    [Reactive] public partial bool IsUpdateBusy { get; set; }
    [Reactive] public partial bool CanDownloadUpdate { get; set; }
    [Reactive] public partial bool IsDownloadingUpdate { get; set; }
    [Reactive] public partial bool IsUpdateReadyToRestart { get; set; }
    [Reactive] public partial int UpdateDownloadProgress { get; set; }

    public SettingsViewModel(
        IDataStore dataStore,
        DrTinyPaws.Services.INavigationService? navigationService = null,
        ISyncService? syncService = null,
        IUpdateService? updateService = null) : base(navigationService)
    {
        _dataStore = dataStore;
        _syncService = syncService ?? ServiceLocator.SyncService;
        _updateService = updateService ?? ServiceLocator.UpdateService;
        CurrentDatabasePath = dataStore.DatabasePath;
        CustomPathInput = dataStore.DatabasePath;

        SelectedSyncProvider = _syncService.ActiveProviderKind;
        NextcloudServerUrl = _syncService.Nextcloud.ServerUrl;
        NextcloudUsername = _syncService.Nextcloud.Username;
        OneDriveClientId = _syncService.OneDrive.ClientId;
        GoogleDriveClientId = _syncService.GoogleDrive.ClientId;
        LocalSyncFolderInput = _syncService.LocalFolder.FolderPath;
        ApplySyncStatus(_syncService.CurrentStatus);
        ApplyUpdateStatus(_updateService.CurrentStatus);

        _syncService.StatusChanged += (_, status) => ApplySyncStatus(status);
        _updateService.StatusChanged += (_, status) => ApplyUpdateStatus(status);
    }

    [ReactiveCommand]
    public async Task BrowseDatabasePathAsync()
    {
        try
        {
            var selectedPath = await OpenDatabaseFileDialog.Handle(Unit.Default);
            if (!string.IsNullOrWhiteSpace(selectedPath))
            {
                CustomPathInput = selectedPath;
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to browse path: {ex.Message}";
            IsSuccess = false;
        }
    }

    [ReactiveCommand]
    public void Cancel()
    {
        Cancelled?.Invoke();
        _ = NavigationService?.GoBackAsync();
    }

    [ReactiveCommand]
    public async Task ImportPillLoggerAsync()
    {
        if (IsImporting) return;

        try
        {
            var selectedPath = await OpenPillLoggerFileDialog.Handle(Unit.Default);
            if (string.IsNullOrWhiteSpace(selectedPath))
            {
                return;
            }

            IsImporting = true;
            ImportStatusMessage = "Importing data from Pill Logger...";
            ImportSuccess = false;

            var result = await _dataStore.ImportPillLoggerDatabaseAsync(selectedPath, ClearExistingDataOnImport);
            if (result.Success)
            {
                ImportSuccess = true;
                ImportStatusMessage = $"Successfully imported {result.MedicationsImported} medications, {result.IntakesImported:N0} logs, and {result.DoseGroupsImported} routine presets!";
            }
            else
            {
                ImportSuccess = false;
                ImportStatusMessage = $"Import failed: {result.ErrorMessage}";
            }
        }
        catch (Exception ex)
        {
            ImportSuccess = false;
            ImportStatusMessage = $"Import failed: {ex.Message}";
        }
        finally
        {
            IsImporting = false;
        }
    }

    [ReactiveCommand]
    public async Task ResetToDefaultPathAsync()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var defaultPath = Path.Combine(appData, "DrTinyPaws", "drtinypaws.db");
        CustomPathInput = defaultPath;
        await SavePathAsync();
    }

    [ReactiveCommand]
    public async Task SavePathAsync()
    {
        if (string.IsNullOrWhiteSpace(CustomPathInput))
        {
            StatusMessage = "Path cannot be empty.";
            IsSuccess = false;
            return;
        }

        try
        {
            var trimmed = CustomPathInput.Trim();
            await _dataStore.SetDatabasePathAsync(trimmed);
            CurrentDatabasePath = _dataStore.DatabasePath;
            StatusMessage = "Database location updated successfully! External sync enabled.";
            IsSuccess = true;
            Saved?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to set path: {ex.Message}";
            IsSuccess = false;
        }
    }

    [ReactiveCommand]
    public async Task ConnectNextcloudBrowserAsync()
    {
        if (string.IsNullOrWhiteSpace(NextcloudServerUrl))
        {
            SyncStatusMessage = "Enter your Nextcloud server URL first.";
            return;
        }

        IsSyncing = true;
        SyncStatusMessage = "Approve access in your browser, then return to DrTinyPaws...";
        try
        {
            await _syncService.Nextcloud.ConnectWithLoginFlowAsync(NextcloudServerUrl);
            NextcloudServerUrl = _syncService.Nextcloud.ServerUrl;
            NextcloudUsername = _syncService.Nextcloud.Username;
            await _syncService.SetActiveProviderAsync(SyncProviderKind.Nextcloud);
        }
        catch (Exception ex)
        {
            SyncStatusMessage = $"Nextcloud login failed: {ex.Message}";
        }
        finally
        {
            IsSyncing = false;
        }
    }

    [ReactiveCommand]
    public async Task SaveNextcloudManualAsync()
    {
        if (string.IsNullOrWhiteSpace(NextcloudServerUrl) ||
            string.IsNullOrWhiteSpace(NextcloudUsername) ||
            string.IsNullOrWhiteSpace(NextcloudAppPassword))
        {
            SyncStatusMessage = "Server URL, username, and app password are required.";
            return;
        }

        IsSyncing = true;
        try
        {
            await _syncService.Nextcloud.ConfigureManualAsync(NextcloudServerUrl, NextcloudUsername, NextcloudAppPassword);
            await _syncService.SetActiveProviderAsync(SyncProviderKind.Nextcloud);
        }
        catch (Exception ex)
        {
            SyncStatusMessage = $"Nextcloud connection failed: {ex.Message}";
        }
        finally
        {
            IsSyncing = false;
        }
    }

    [ReactiveCommand]
    public async Task ConnectOneDriveAsync()
    {
        if (string.IsNullOrWhiteSpace(OneDriveClientId))
        {
            SyncStatusMessage = "Enter your OneDrive App Client ID first.";
            return;
        }

        IsSyncing = true;
        SyncStatusMessage = "Signing in to Microsoft OneDrive...";
        try
        {
            await _syncService.OneDrive.ConnectAsync(OneDriveClientId);
            await _syncService.SetActiveProviderAsync(SyncProviderKind.OneDrive);
        }
        catch (Exception ex)
        {
            SyncStatusMessage = $"OneDrive sign-in failed: {ex.Message}";
        }
        finally
        {
            IsSyncing = false;
        }
    }

    [ReactiveCommand]
    public async Task ConnectGoogleDriveAsync()
    {
        if (string.IsNullOrWhiteSpace(GoogleDriveClientId))
        {
            SyncStatusMessage = "Enter your Google OAuth Client ID first.";
            return;
        }

        IsSyncing = true;
        SyncStatusMessage = "Signing in to Google Drive...";
        try
        {
            await _syncService.GoogleDrive.ConnectAsync(GoogleDriveClientId);
            await _syncService.SetActiveProviderAsync(SyncProviderKind.GoogleDrive);
        }
        catch (Exception ex)
        {
            SyncStatusMessage = $"Google Drive sign-in failed: {ex.Message}";
        }
        finally
        {
            IsSyncing = false;
        }
    }

    [ReactiveCommand]
    public async Task SaveLocalSyncFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(LocalSyncFolderInput))
        {
            SyncStatusMessage = "Enter a valid sync folder path.";
            return;
        }

        IsSyncing = true;
        try
        {
            await _syncService.LocalFolder.ConfigureAsync(LocalSyncFolderInput);
            await _syncService.SetActiveProviderAsync(SyncProviderKind.LocalFolder);
        }
        catch (Exception ex)
        {
            SyncStatusMessage = $"Local folder sync failed: {ex.Message}";
        }
        finally
        {
            IsSyncing = false;
        }
    }

    [ReactiveCommand]
    public async Task SyncNowAsync()
    {
        IsSyncing = true;
        try
        {
            await _syncService.SyncNowAsync();
        }
        finally
        {
            IsSyncing = false;
        }
    }

    [ReactiveCommand]
    public async Task DisconnectSyncAsync()
    {
        await _syncService.DisconnectActiveProviderAsync();
        SelectedSyncProvider = SyncProviderKind.None;
    }

    [ReactiveCommand]
    public async Task CheckForUpdatesAsync()
    {
        await _updateService.CheckForUpdatesAsync();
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

    private void ApplyUpdateStatus(UpdateStatus status)
    {
        if (Avalonia.Application.Current != null && !Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyUpdateStatus(status));
            return;
        }

        UpdateStatusMessage = status.Message;
        IsUpdateBusy = status.State is UpdateState.Checking or UpdateState.Downloading;
        CanDownloadUpdate = status.State == UpdateState.UpdateAvailable;
        IsDownloadingUpdate = status.State == UpdateState.Downloading;
        IsUpdateReadyToRestart = status.State == UpdateState.ReadyToRestart;
        UpdateDownloadProgress = status.DownloadProgress ?? 0;
    }

    private void ApplySyncStatus(SyncStatus status)
    {
        if (Avalonia.Application.Current != null && !Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplySyncStatus(status));
            return;
        }

        if (_syncService.ActiveProviderKind == SyncProviderKind.Nextcloud && _syncService.Nextcloud.IsConfigured)
        {
            if (SelectedSyncProvider != SyncProviderKind.Nextcloud)
            {
                SelectedSyncProvider = SyncProviderKind.Nextcloud;
            }
            if (string.IsNullOrEmpty(NextcloudServerUrl))
            {
                NextcloudServerUrl = _syncService.Nextcloud.ServerUrl;
            }
            if (string.IsNullOrEmpty(NextcloudUsername))
            {
                NextcloudUsername = _syncService.Nextcloud.Username;
            }
        }

        IsSyncing = status.State == SyncState.Syncing;
        SyncStatusMessage = status.Message;
        LastSyncedText = status.LastSyncedAtUtc.HasValue
            ? $"Last synced: {status.LastSyncedAtUtc.Value.ToLocalTime():g}"
            : "Not synced yet";
    }
}
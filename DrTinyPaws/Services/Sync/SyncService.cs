using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Sync;

public class SyncService : ISyncService, IDisposable
{
    private const string ActiveProviderKey = "sync_active_provider";
    private const string DeviceIdKey = "sync_device_id";
    private const string LastEtagKey = "sync_last_etag";
    private const string LastSyncedKey = "sync_last_synced_utc";

    private readonly IDataStore _dataStore;
    private readonly ISecureStorage _secureStorage;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private Timer? _debounceTimer;
    private bool _hasLocalChanges;
    private bool _isMergingRemote;
    private string _deviceId = string.Empty;
    private string? _lastETag;

    public event EventHandler<SyncStatus>? StatusChanged;

    public SyncProviderKind ActiveProviderKind { get; private set; } = SyncProviderKind.None;
    public SyncStatus CurrentStatus { get; private set; } = new(SyncState.Idle, "Sync is disabled.");

    public NextcloudSyncProvider Nextcloud { get; }
    public OneDriveSyncProvider OneDrive { get; }
    public GoogleDriveSyncProvider GoogleDrive { get; }
    public LocalFolderSyncProvider LocalFolder { get; }

    public SyncService(IDataStore dataStore, ISecureStorage secureStorage, IOAuthLauncher oauthLauncher)
    {
        _dataStore = dataStore;
        _secureStorage = secureStorage;

        Nextcloud = new NextcloudSyncProvider(secureStorage, oauthLauncher);
        OneDrive = new OneDriveSyncProvider(secureStorage, oauthLauncher);
        GoogleDrive = new GoogleDriveSyncProvider(secureStorage, oauthLauncher);
        LocalFolder = new LocalFolderSyncProvider(secureStorage);

        _dataStore.DataChanged += OnLocalDataChanged;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        _deviceId = await _secureStorage.GetAsync(DeviceIdKey) ?? string.Empty;
        if (string.IsNullOrEmpty(_deviceId))
        {
            _deviceId = Guid.NewGuid().ToString("N");
            await _secureStorage.SetAsync(DeviceIdKey, _deviceId);
        }

        _lastETag = await _secureStorage.GetAsync(LastEtagKey);
        var kindStr = await _secureStorage.GetAsync(ActiveProviderKey);
        if (Enum.TryParse<SyncProviderKind>(kindStr, out var kind))
        {
            ActiveProviderKind = kind;
        }

        await Nextcloud.LoadConfigurationAsync(ct);
        await OneDrive.LoadConfigurationAsync(ct);
        await GoogleDrive.LoadConfigurationAsync(ct);
        await LocalFolder.LoadConfigurationAsync(ct);

        if (!Nextcloud.IsConfigured && await Nextcloud.TryCompletePendingLoginFlowAsync(ct))
        {
            ActiveProviderKind = SyncProviderKind.Nextcloud;
            await _secureStorage.SetAsync(ActiveProviderKey, SyncProviderKind.Nextcloud.ToString());
        }

        DateTime? lastSynced = null;
        var lastSyncedStr = await _secureStorage.GetAsync(LastSyncedKey);
        if (DateTime.TryParse(lastSyncedStr, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
        {
            lastSynced = dt;
        }

        var provider = GetActiveProvider();
        if (provider is { IsConfigured: true })
        {
            UpdateStatus(new SyncStatus(SyncState.Idle, $"Connected to {provider.DisplayName}", lastSynced));
            _ = SyncNowAsync(ct);
        }
        else
        {
            UpdateStatus(new SyncStatus(SyncState.Idle, "Sync is not configured.", lastSynced));
        }
    }

    public async Task OnAppResumedAsync(CancellationToken ct = default)
    {
        Nextcloud.NotifyAppResumed();

        if (!Nextcloud.IsPollingLoginFlow && !Nextcloud.IsConfigured)
        {
            if (await Nextcloud.TryCompletePendingLoginFlowAsync(ct))
            {
                await SetActiveProviderAsync(SyncProviderKind.Nextcloud, ct);
            }
        }
    }

    public async Task SetActiveProviderAsync(SyncProviderKind kind, CancellationToken ct = default)
    {
        ActiveProviderKind = kind;
        _lastETag = null;
        _hasLocalChanges = true;
        await _secureStorage.SetAsync(ActiveProviderKey, kind.ToString());
        await _secureStorage.RemoveAsync(LastEtagKey);

        var provider = GetActiveProvider();
        if (provider == null)
        {
            UpdateStatus(new SyncStatus(SyncState.Idle, "Sync is disabled."));
            return;
        }

        if (provider.IsConfigured)
        {
            UpdateStatus(new SyncStatus(SyncState.Idle, $"Connected to {provider.DisplayName}"));
            await SyncNowAsync(ct);
        }
    }

    public async Task DisconnectActiveProviderAsync(CancellationToken ct = default)
    {
        var provider = GetActiveProvider();
        if (provider != null)
        {
            await provider.DisconnectAsync(ct);
        }

        ActiveProviderKind = SyncProviderKind.None;
        _lastETag = null;
        await _secureStorage.SetAsync(ActiveProviderKey, SyncProviderKind.None.ToString());
        await _secureStorage.RemoveAsync(LastEtagKey);
        UpdateStatus(new SyncStatus(SyncState.Idle, "Disconnected."));
    }

    public async Task<SyncStatus> SyncNowAsync(CancellationToken ct = default)
    {
        var provider = GetActiveProvider();
        if (provider == null || !provider.IsConfigured)
        {
            return CurrentStatus;
        }

        await _syncLock.WaitAsync(ct);
        try
        {
            UpdateStatus(new SyncStatus(SyncState.Syncing, $"Syncing with {provider.DisplayName}...", CurrentStatus.LastSyncedAtUtc));

            for (var attempt = 0; attempt < 3; attempt++)
            {
                var remoteMeta = await provider.GetMetadataAsync(ct);

                // Skip network download/upload if remote ETag hasn't changed and we have no local edits
                if (remoteMeta?.ETag != null && remoteMeta.ETag == _lastETag && !_hasLocalChanges)
                {
                    var now = DateTime.UtcNow;
                    await _secureStorage.SetAsync(LastSyncedKey, now.ToString("O"));
                    return UpdateStatus(new SyncStatus(SyncState.Succeeded, $"Up to date ({provider.DisplayName})", now));
                }

                if (remoteMeta != null)
                {
                    await using var remoteStream = await provider.DownloadAsync(ct);
                    if (remoteStream != null)
                    {
                        var remoteSnapshot = await JsonSerializer.DeserializeAsync(remoteStream, SyncJsonContext.Default.SyncSnapshot, ct);
                        if (remoteSnapshot != null)
                        {
                            _isMergingRemote = true;
                            try
                            {
                                await _dataStore.MergeSyncSnapshotAsync(remoteSnapshot);
                            }
                            finally
                            {
                                _isMergingRemote = false;
                            }
                        }
                    }
                }

                // Export merged state and push if remote didn't exist, we had local changes, or remote was older
                if (remoteMeta == null || _hasLocalChanges || remoteMeta.ETag != _lastETag)
                {
                    var localSnapshot = await _dataStore.ExportSyncSnapshotAsync();
                    localSnapshot.DeviceId = _deviceId;

                    await using var uploadStream = new MemoryStream();
                    await JsonSerializer.SerializeAsync(uploadStream, localSnapshot, SyncJsonContext.Default.SyncSnapshot, ct);
                    uploadStream.Position = 0;

                    try
                    {
                        var newEtag = await provider.UploadAsync(uploadStream, remoteMeta?.ETag, ct);
                        _lastETag = newEtag;
                        _hasLocalChanges = false;
                        if (!string.IsNullOrEmpty(newEtag))
                        {
                            await _secureStorage.SetAsync(LastEtagKey, newEtag);
                        }
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed && attempt < 2)
                    {
                        // Concurrent write from another device; re-pull and re-merge
                        continue;
                    }
                }

                var syncedAt = DateTime.UtcNow;
                await _secureStorage.SetAsync(LastSyncedKey, syncedAt.ToString("O"));
                return UpdateStatus(new SyncStatus(SyncState.Succeeded, $"Synced with {provider.DisplayName}", syncedAt));
            }

            return UpdateStatus(new SyncStatus(SyncState.Error, "Sync conflict could not be resolved after retries.", CurrentStatus.LastSyncedAtUtc));
        }
        catch (Exception ex)
        {
            return UpdateStatus(new SyncStatus(SyncState.Error, $"Sync failed: {ex.Message}", CurrentStatus.LastSyncedAtUtc));
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public void Dispose()
    {
        _dataStore.DataChanged -= OnLocalDataChanged;
        _debounceTimer?.Dispose();
        _syncLock.Dispose();
    }

    private ISyncProvider? GetActiveProvider() => ActiveProviderKind switch
    {
        SyncProviderKind.Nextcloud => Nextcloud,
        SyncProviderKind.OneDrive => OneDrive,
        SyncProviderKind.GoogleDrive => GoogleDrive,
        SyncProviderKind.LocalFolder => LocalFolder,
        _ => null
    };

    private void OnLocalDataChanged(object? sender, EventArgs e)
    {
        if (_isMergingRemote)
            return;

        _hasLocalChanges = true;
        var provider = GetActiveProvider();
        if (provider is not { IsConfigured: true })
            return;

        _debounceTimer?.Dispose();
        _debounceTimer = new Timer(_ => _ = SyncNowAsync(), null, TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
    }

    private SyncStatus UpdateStatus(SyncStatus status)
    {
        CurrentStatus = status;
        StatusChanged?.Invoke(this, status);
        return status;
    }
}


using System;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Sync;

public interface ISyncService
{
    event EventHandler<SyncStatus>? StatusChanged;

    SyncProviderKind ActiveProviderKind { get; }
    SyncStatus CurrentStatus { get; }
    NextcloudSyncProvider Nextcloud { get; }
    OneDriveSyncProvider OneDrive { get; }
    GoogleDriveSyncProvider GoogleDrive { get; }
    LocalFolderSyncProvider LocalFolder { get; }

    Task InitializeAsync(CancellationToken ct = default);
    Task OnAppResumedAsync(CancellationToken ct = default);
    Task SetActiveProviderAsync(SyncProviderKind kind, CancellationToken ct = default);
    Task DisconnectActiveProviderAsync(CancellationToken ct = default);
    Task<SyncStatus> SyncNowAsync(CancellationToken ct = default);
}


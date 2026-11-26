using System;

namespace DrTinyPaws.Services.Sync;

public record SyncStatus(
    SyncState State,
    string Message,
    DateTime? LastSyncedAtUtc = null
);


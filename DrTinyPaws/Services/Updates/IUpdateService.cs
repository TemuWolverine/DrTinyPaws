using System;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Updates;

public interface IUpdateService
{
    bool IsSupported { get; }
    string CurrentVersion { get; }
    UpdateStatus CurrentStatus { get; }
    event EventHandler<UpdateStatus>? StatusChanged;

    Task<UpdateStatus> CheckForUpdatesAsync(CancellationToken ct = default);
    Task<UpdateStatus> DownloadUpdatesAsync(CancellationToken ct = default);
    void ApplyUpdatesAndRestart();
}

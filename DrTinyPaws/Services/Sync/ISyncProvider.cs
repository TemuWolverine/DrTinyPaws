using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Sync;

public interface ISyncProvider
{
    SyncProviderKind Kind { get; }
    string DisplayName { get; }
    bool IsConfigured { get; }

    Task LoadConfigurationAsync(CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task<RemoteFileMetadata?> GetMetadataAsync(CancellationToken ct = default);
    Task<Stream?> DownloadAsync(CancellationToken ct = default);
    Task<string?> UploadAsync(Stream content, string? expectedETag, CancellationToken ct = default);
}


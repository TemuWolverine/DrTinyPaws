using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Sync;

public class LocalFolderSyncProvider : ISyncProvider
{
    private const string FolderKey = "sync_local_folder";
    private const string SyncFileName = "drtinypaws-sync.json";
    private readonly ISecureStorage _secureStorage;
    private string _folderPath = string.Empty;

    public LocalFolderSyncProvider(ISecureStorage secureStorage)
    {
        _secureStorage = secureStorage;
    }

    public SyncProviderKind Kind => SyncProviderKind.LocalFolder;
    public string DisplayName => "Local / Syncthing Folder";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_folderPath);
    public string FolderPath => _folderPath;

    public async Task LoadConfigurationAsync(CancellationToken ct = default)
    {
        _folderPath = await _secureStorage.GetAsync(FolderKey) ?? string.Empty;
    }

    public async Task ConfigureAsync(string folderPath)
    {
        _folderPath = folderPath.Trim();
        await _secureStorage.SetAsync(FolderKey, _folderPath);
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        _folderPath = string.Empty;
        await _secureStorage.RemoveAsync(FolderKey);
    }

    public Task<RemoteFileMetadata?> GetMetadataAsync(CancellationToken ct = default)
    {
        if (!IsConfigured)
            return Task.FromResult<RemoteFileMetadata?>(null);

        var filePath = Path.Combine(_folderPath, SyncFileName);
        if (!File.Exists(filePath))
            return Task.FromResult<RemoteFileMetadata?>(null);

        var info = new FileInfo(filePath);
        var etag = info.LastWriteTimeUtc.Ticks.ToString();
        return Task.FromResult<RemoteFileMetadata?>(new RemoteFileMetadata(etag, info.LastWriteTimeUtc, info.Length));
    }

    public Task<Stream?> DownloadAsync(CancellationToken ct = default)
    {
        if (!IsConfigured)
            return Task.FromResult<Stream?>(null);

        var filePath = Path.Combine(_folderPath, SyncFileName);
        if (!File.Exists(filePath))
            return Task.FromResult<Stream?>(null);

        Stream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Task.FromResult<Stream?>(stream);
    }

    public async Task<string?> UploadAsync(Stream content, string? expectedETag, CancellationToken ct = default)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("Local sync folder is not configured.");

        if (!Directory.Exists(_folderPath))
        {
            Directory.CreateDirectory(_folderPath);
        }

        var filePath = Path.Combine(_folderPath, SyncFileName);
        var tempPath = filePath + ".tmp";

        await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await content.CopyToAsync(fs, ct);
        }

        File.Move(tempPath, filePath, overwrite: true);
        var info = new FileInfo(filePath);
        return info.LastWriteTimeUtc.Ticks.ToString();
    }
}


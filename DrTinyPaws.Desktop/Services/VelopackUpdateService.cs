using System;
using System.Threading;
using System.Threading.Tasks;
using DrTinyPaws.Services.Updates;
using Velopack;
using Velopack.Exceptions;
using Velopack.Sources;

namespace DrTinyPaws.Desktop.Services;

public sealed class VelopackUpdateService : IUpdateService, IDisposable
{
    private const string RepoUrl = "https://github.com/TemuWolverine/DrTinyPaws";

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly UpdateManager? _updateManager;
    private readonly string _fallbackVersion;
    private UpdateInfo? _pendingUpdate;

    public event EventHandler<UpdateStatus>? StatusChanged;

    public bool IsSupported => _updateManager?.IsInstalled == true;

    public string CurrentVersion =>
        _updateManager?.IsInstalled == true && _updateManager.CurrentVersion != null
            ? _updateManager.CurrentVersion.ToString()
            : _fallbackVersion;

    public UpdateStatus CurrentStatus { get; private set; }

    public VelopackUpdateService()
    {
        _fallbackVersion = new DefaultUpdateService().CurrentVersion;

        try
        {
            var source = new GithubSource(RepoUrl, accessToken: null, prerelease: false);
            _updateManager = new UpdateManager(source);
        }
        catch
        {
            _updateManager = null;
        }

        CurrentStatus = IsSupported
            ? new UpdateStatus(UpdateState.Idle, $"Version v{CurrentVersion}")
            : new UpdateStatus(
                UpdateState.Unsupported,
                $"Version v{CurrentVersion} (portable/dev build — install via Setup for automatic updates)");
    }

    public async Task<UpdateStatus> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        if (!IsSupported || _updateManager == null)
        {
            return CurrentStatus;
        }

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            UpdateStatus(new UpdateStatus(UpdateState.Checking, "Checking for updates..."));

            var info = await _updateManager.CheckForUpdatesAsync().ConfigureAwait(false);
            if (info == null)
            {
                _pendingUpdate = null;
                return UpdateStatus(new UpdateStatus(UpdateState.UpToDate, $"You're up to date (v{CurrentVersion})."));
            }

            _pendingUpdate = info;
            var version = info.TargetFullRelease.Version.ToString();
            var notes = info.TargetFullRelease.NotesMarkdown;
            return UpdateStatus(new UpdateStatus(
                UpdateState.UpdateAvailable,
                $"Update v{version} is available.",
                version,
                null,
                notes));
        }
        catch (NotInstalledException)
        {
            _pendingUpdate = null;
            return UpdateStatus(new UpdateStatus(
                UpdateState.Unsupported,
                $"Version v{CurrentVersion} (portable/dev build — install via Setup for automatic updates)"));
        }
        catch (Exception ex)
        {
            return UpdateStatus(new UpdateStatus(UpdateState.Error, $"Update check failed: {ex.Message}"));
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<UpdateStatus> DownloadUpdatesAsync(CancellationToken ct = default)
    {
        if (!IsSupported || _updateManager == null)
        {
            return CurrentStatus;
        }

        if (_pendingUpdate == null)
        {
            await CheckForUpdatesAsync(ct).ConfigureAwait(false);
            if (_pendingUpdate == null)
            {
                return CurrentStatus;
            }
        }

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        string? version = null;
        string? notes = null;
        try
        {
            var pending = _pendingUpdate;
            if (pending == null)
            {
                return CurrentStatus;
            }

            version = pending.TargetFullRelease.Version.ToString();
            notes = pending.TargetFullRelease.NotesMarkdown;

            UpdateStatus(new UpdateStatus(
                UpdateState.Downloading,
                $"Downloading update v{version}...",
                version,
                0,
                notes));

            await _updateManager.DownloadUpdatesAsync(
                pending,
                progress => UpdateStatus(new UpdateStatus(
                    UpdateState.Downloading,
                    $"Downloading update v{version}... {progress}%",
                    version,
                    progress,
                    notes)),
                ct).ConfigureAwait(false);

            return UpdateStatus(new UpdateStatus(
                UpdateState.ReadyToRestart,
                $"Update v{version} is ready. Restart to apply.",
                version,
                100,
                notes));
        }
        catch (Exception ex)
        {
            return UpdateStatus(new UpdateStatus(
                UpdateState.Error,
                $"Update download failed: {ex.Message}",
                version,
                null,
                notes));
        }
        finally
        {
            _lock.Release();
        }
    }

    public void ApplyUpdatesAndRestart()
    {
        if (_pendingUpdate != null && _updateManager?.IsInstalled == true)
        {
            _updateManager.ApplyUpdatesAndRestart(_pendingUpdate);
        }
    }

    public void Dispose()
    {
        _lock.Dispose();
    }

    private UpdateStatus UpdateStatus(UpdateStatus status)
    {
        CurrentStatus = status;
        StatusChanged?.Invoke(this, status);
        return status;
    }
}

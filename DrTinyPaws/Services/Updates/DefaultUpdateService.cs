using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Updates;

public sealed class DefaultUpdateService : IUpdateService
{
    public bool IsSupported => false;

    public string CurrentVersion => GetEntryAssemblyVersion();

    public UpdateStatus CurrentStatus { get; } = new(
        UpdateState.Unsupported,
        "Automatic updates are not available on this platform.");

    public event EventHandler<UpdateStatus>? StatusChanged
    {
        add { }
        remove { }
    }

    public Task<UpdateStatus> CheckForUpdatesAsync(CancellationToken ct = default)
        => Task.FromResult(CurrentStatus);

    public Task<UpdateStatus> DownloadUpdatesAsync(CancellationToken ct = default)
        => Task.FromResult(CurrentStatus);

    public void ApplyUpdatesAndRestart()
    {
    }

    internal static string GetEntryAssemblyVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(DefaultUpdateService).Assembly;
        var infoVer = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            var plusIndex = infoVer.IndexOf('+');
            return plusIndex > 0 ? infoVer[..plusIndex] : infoVer;
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}

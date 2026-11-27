namespace DrTinyPaws.Services.Updates;

public sealed record UpdateStatus(
    UpdateState State,
    string Message,
    string? AvailableVersion = null,
    int? DownloadProgress = null,
    string? ReleaseNotes = null);

namespace DrTinyPaws.Services.Updates;

public enum UpdateState
{
    Unsupported,
    Idle,
    Checking,
    UpdateAvailable,
    Downloading,
    ReadyToRestart,
    UpToDate,
    Error
}

using System;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Sync;

public interface IOAuthLauncher
{
    /// <summary>
    /// Returns the platform-appropriate OAuth redirect URI (e.g. loopback HTTP on desktop, custom scheme on Android).
    /// </summary>
    Uri CreateRedirectUri();

    /// <summary>
    /// Opens the system browser/Custom Tab for OAuth and awaits the redirect URI containing the authorization code.
    /// </summary>
    Task<Uri> LaunchAuthAsync(Uri authorizeUrl, Uri redirectUri, CancellationToken ct = default);

    /// <summary>
    /// Opens a URL in the system browser without awaiting a callback (e.g. Nextcloud Login Flow v2).
    /// </summary>
    Task OpenBrowserAsync(Uri url);
}

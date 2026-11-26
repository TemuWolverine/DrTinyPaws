using System;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Sync;

public class DefaultOAuthLauncher : IOAuthLauncher
{
    public Uri CreateRedirectUri() => new("drtinypaws://oauth2redirect");

    public Task<Uri> LaunchAuthAsync(Uri authorizeUrl, Uri redirectUri, CancellationToken ct = default)
    {
        throw new NotSupportedException("OAuth browser launch is not configured for this platform.");
    }

    public Task OpenBrowserAsync(Uri url)
    {
        throw new NotSupportedException("Browser launch is not configured for this platform.");
    }
}

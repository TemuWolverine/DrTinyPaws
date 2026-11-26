using System;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using DrTinyPaws.Services.Sync;

namespace DrTinyPaws.Android.Services;

public class AndroidOAuthLauncher : IOAuthLauncher
{
    private static TaskCompletionSource<Uri>? _pendingAuthTcs;
    private readonly Context _context;

    public AndroidOAuthLauncher(Context context)
    {
        _context = context;
    }

    public Uri CreateRedirectUri() => new("drtinypaws://oauth2redirect");

    public async Task<Uri> LaunchAuthAsync(Uri authorizeUrl, Uri redirectUri, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingAuthTcs = tcs;

        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        await OpenBrowserAsync(authorizeUrl);
        return await tcs.Task;
    }

    public Task OpenBrowserAsync(Uri url)
    {
        var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(url.ToString()));
        intent.AddFlags(ActivityFlags.NewTask);
        _context.StartActivity(intent);
        return Task.CompletedTask;
    }

    public static void CompleteAuthCallback(string? callbackUrl)
    {
        if (!string.IsNullOrEmpty(callbackUrl) && Uri.TryCreate(callbackUrl, UriKind.Absolute, out var uri))
        {
            _pendingAuthTcs?.TrySetResult(uri);
        }
    }
}


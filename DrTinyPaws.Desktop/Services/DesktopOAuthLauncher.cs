using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DrTinyPaws.Services.Sync;

namespace DrTinyPaws.Desktop.Services;

public class DesktopOAuthLauncher : IOAuthLauncher
{
    public Uri CreateRedirectUri()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return new Uri($"http://127.0.0.1:{port}/callback/");
    }

    public async Task<Uri> LaunchAuthAsync(Uri authorizeUrl, Uri redirectUri, CancellationToken ct = default)
    {
        using var http = new HttpListener();
        http.Prefixes.Add(redirectUri.ToString());
        http.Start();

        await OpenBrowserAsync(authorizeUrl);

        using var reg = ct.Register(() =>
        {
            try { http.Stop(); } catch { }
        });

        var context = await http.GetContextAsync();
        var requestUrl = context.Request.Url ?? redirectUri;

        var html = "<html><body style='font-family:sans-serif;text-align:center;padding:48px'><h2>DrTinyPaws Connected</h2><p>You can close this browser tab and return to DrTinyPaws.</p></body></html>";
        var bytes = Encoding.UTF8.GetBytes(html);
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes, ct);
        context.Response.OutputStream.Close();
        http.Stop();

        return requestUrl;
    }

    public Task OpenBrowserAsync(Uri url)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = url.ToString(),
            UseShellExecute = true
        });
        return Task.CompletedTask;
    }
}


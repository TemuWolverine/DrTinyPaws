using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Sync;

public class NextcloudSyncProvider : ISyncProvider
{
    private const string ServerUrlKey = "sync_nc_server";
    private const string UsernameKey = "sync_nc_user";
    private const string AppPasswordKey = "sync_nc_pass";
    private const string RemoteFolder = "DrTinyPaws";
    private const string RemoteFileName = "drtinypaws-sync.json";

    private readonly ISecureStorage _secureStorage;
    private readonly IOAuthLauncher _oauthLauncher;
    private readonly HttpClient _http = new();

    private string _serverUrl = string.Empty;
    private string _username = string.Empty;
    private string _appPassword = string.Empty;

    public NextcloudSyncProvider(ISecureStorage secureStorage, IOAuthLauncher oauthLauncher)
    {
        _secureStorage = secureStorage;
        _oauthLauncher = oauthLauncher;
    }

    public SyncProviderKind Kind => SyncProviderKind.Nextcloud;
    public string DisplayName => "Nextcloud (WebDAV)";
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_serverUrl) &&
        !string.IsNullOrWhiteSpace(_username) &&
        !string.IsNullOrWhiteSpace(_appPassword);

    public string ServerUrl => _serverUrl;
    public string Username => _username;

    public async Task LoadConfigurationAsync(CancellationToken ct = default)
    {
        _serverUrl = (await _secureStorage.GetAsync(ServerUrlKey) ?? string.Empty).TrimEnd('/');
        _username = await _secureStorage.GetAsync(UsernameKey) ?? string.Empty;
        _appPassword = await _secureStorage.GetAsync(AppPasswordKey) ?? string.Empty;
    }

    public async Task ConfigureManualAsync(string serverUrl, string username, string appPassword)
    {
        _serverUrl = serverUrl.Trim().TrimEnd('/');
        _username = username.Trim();
        _appPassword = appPassword.Trim();

        await _secureStorage.SetAsync(ServerUrlKey, _serverUrl);
        await _secureStorage.SetAsync(UsernameKey, _username);
        await _secureStorage.SetAsync(AppPasswordKey, _appPassword);
    }

    /// <summary>
    /// Authenticates via Nextcloud Login Flow v2 (opens browser, user grants access, polls for App Password).
    /// </summary>
    public async Task ConnectWithLoginFlowAsync(string serverUrl, CancellationToken ct = default)
    {
        var baseUrl = serverUrl.Trim().TrimEnd('/');
        if (!baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            baseUrl = "https://" + baseUrl;
        }

        using var initReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/index.php/login/v2");
        initReq.Headers.UserAgent.ParseAdd("DrTinyPaws/1.0");
        using var initResp = await _http.SendAsync(initReq, ct);
        initResp.EnsureSuccessStatusCode();

        var initJson = await initResp.Content.ReadAsStringAsync(ct);
        using var initDoc = JsonDocument.Parse(initJson);
        var loginUrl = initDoc.RootElement.GetProperty("login").GetString()
            ?? throw new InvalidOperationException("Nextcloud login URL missing.");
        var poll = initDoc.RootElement.GetProperty("poll");
        var pollEndpoint = poll.GetProperty("endpoint").GetString()
            ?? throw new InvalidOperationException("Nextcloud poll endpoint missing.");
        var pollToken = poll.GetProperty("token").GetString()
            ?? throw new InvalidOperationException("Nextcloud poll token missing.");

        await _oauthLauncher.OpenBrowserAsync(new Uri(loginUrl));

        // Poll up to 2 minutes for user approval
        for (var i = 0; i < 60; i++)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(2000, ct);

            using var pollReq = new HttpRequestMessage(HttpMethod.Post, pollEndpoint)
            {
                Content = new StringContent($"token={Uri.EscapeDataString(pollToken)}", Encoding.UTF8, "application/x-www-form-urlencoded")
            };
            using var pollResp = await _http.SendAsync(pollReq, ct);
            if (pollResp.StatusCode == HttpStatusCode.OK)
            {
                var credsJson = await pollResp.Content.ReadAsStringAsync(ct);
                using var credsDoc = JsonDocument.Parse(credsJson);
                var server = credsDoc.RootElement.GetProperty("server").GetString() ?? baseUrl;
                var loginName = credsDoc.RootElement.GetProperty("loginName").GetString() ?? string.Empty;
                var appPassword = credsDoc.RootElement.GetProperty("appPassword").GetString() ?? string.Empty;

                await ConfigureManualAsync(server, loginName, appPassword);
                return;
            }
        }

        throw new TimeoutException("Nextcloud browser login timed out.");
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        _serverUrl = string.Empty;
        _username = string.Empty;
        _appPassword = string.Empty;
        await _secureStorage.RemoveAsync(ServerUrlKey);
        await _secureStorage.RemoveAsync(UsernameKey);
        await _secureStorage.RemoveAsync(AppPasswordKey);
    }

    public async Task<RemoteFileMetadata?> GetMetadataAsync(CancellationToken ct = default)
    {
        if (!IsConfigured) return null;

        using var req = CreateAuthorizedRequest(HttpMethod.Head, GetFileUrl());
        using var resp = await _http.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return null;

        resp.EnsureSuccessStatusCode();
        var etag = resp.Headers.ETag?.Tag;
        var lastMod = resp.Content.Headers.LastModified?.UtcDateTime;
        var len = resp.Content.Headers.ContentLength;
        return new RemoteFileMetadata(etag, lastMod, len);
    }

    public async Task<Stream?> DownloadAsync(CancellationToken ct = default)
    {
        if (!IsConfigured) return null;

        using var req = CreateAuthorizedRequest(HttpMethod.Get, GetFileUrl());
        var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            resp.Dispose();
            return null;
        }

        resp.EnsureSuccessStatusCode();
        var ms = new MemoryStream();
        await resp.Content.CopyToAsync(ms, ct);
        resp.Dispose();
        ms.Position = 0;
        return ms;
    }

    public async Task<string?> UploadAsync(Stream content, string? expectedETag, CancellationToken ct = default)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("Nextcloud sync is not configured.");

        await EnsureFolderExistsAsync(ct);

        using var req = CreateAuthorizedRequest(HttpMethod.Put, GetFileUrl());
        if (!string.IsNullOrEmpty(expectedETag))
        {
            req.Headers.TryAddWithoutValidation("If-Match", expectedETag);
        }

        req.Content = new StreamContent(content);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return resp.Headers.ETag?.Tag;
    }

    private async Task EnsureFolderExistsAsync(CancellationToken ct)
    {
        var mkcol = new HttpMethod("MKCOL");
        using var req = CreateAuthorizedRequest(mkcol, GetFolderUrl());
        using var resp = await _http.SendAsync(req, ct);
        // 201 Created or 405 Method Not Allowed (already exists) are both fine
        if (resp.StatusCode != HttpStatusCode.Created &&
            resp.StatusCode != HttpStatusCode.MethodNotAllowed &&
            resp.StatusCode != HttpStatusCode.OK)
        {
            resp.EnsureSuccessStatusCode();
        }
    }

    private HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string url)
    {
        var req = new HttpRequestMessage(method, url);
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_username}:{_appPassword}"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        req.Headers.UserAgent.ParseAdd("DrTinyPaws/1.0");
        return req;
    }

    private string GetFolderUrl() => $"{_serverUrl}/remote.php/dav/files/{Uri.EscapeDataString(_username)}/{RemoteFolder}";
    private string GetFileUrl() => $"{GetFolderUrl()}/{RemoteFileName}";
}


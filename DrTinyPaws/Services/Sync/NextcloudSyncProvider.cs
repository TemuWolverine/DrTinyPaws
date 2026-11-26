using System;
using System.Globalization;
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
    private const string PendingPollEndpointKey = "sync_nc_pending_poll_endpoint";
    private const string PendingPollTokenKey = "sync_nc_pending_poll_token";
    private const string PendingServerUrlKey = "sync_nc_pending_server";
    private const string PendingCreatedUtcKey = "sync_nc_pending_created_utc";
    private const string RemoteFolder = "DrTinyPaws";
    private const string RemoteFileName = "drtinypaws-sync.json";
    private static readonly TimeSpan LoginPollTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PendingFlowMaxAge = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan SinglePollRequestTimeout = TimeSpan.FromSeconds(15);

    private readonly ISecureStorage _secureStorage;
    private readonly IOAuthLauncher _oauthLauncher;
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(15)
    });
    private readonly SemaphoreSlim _resumeSignal = new(0, 1);

    private string _serverUrl = string.Empty;
    private string _username = string.Empty;
    private string _appPassword = string.Empty;
    private volatile bool _isPollingLoginFlow;

    private enum LoginPollOutcome
    {
        Pending,
        Approved,
        Expired
    }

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
    public bool IsPollingLoginFlow => _isPollingLoginFlow;

    public void NotifyAppResumed()
    {
        if (_resumeSignal.CurrentCount == 0)
        {
            try
            {
                _resumeSignal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    public async Task LoadConfigurationAsync(CancellationToken ct = default)
    {
        _serverUrl = (await _secureStorage.GetAsync(ServerUrlKey).ConfigureAwait(false) ?? string.Empty).TrimEnd('/');
        _username = await _secureStorage.GetAsync(UsernameKey).ConfigureAwait(false) ?? string.Empty;
        _appPassword = await _secureStorage.GetAsync(AppPasswordKey).ConfigureAwait(false) ?? string.Empty;
    }

    public async Task ConfigureManualAsync(string serverUrl, string username, string appPassword)
    {
        _serverUrl = serverUrl.Trim().TrimEnd('/');
        _username = username.Trim();
        _appPassword = appPassword.Trim();

        await _secureStorage.SetAsync(ServerUrlKey, _serverUrl).ConfigureAwait(false);
        await _secureStorage.SetAsync(UsernameKey, _username).ConfigureAwait(false);
        await _secureStorage.SetAsync(AppPasswordKey, _appPassword).ConfigureAwait(false);
    }

    /// <summary>
    /// Authenticates via Nextcloud Login Flow v2 (opens browser, user grants access, polls for App Password).
    /// Resilient to Android app backgrounding and process recreation while the browser has focus.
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
        using var initResp = await _http.SendAsync(initReq, ct).ConfigureAwait(false);
        initResp.EnsureSuccessStatusCode();

        var initJson = await initResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var initDoc = JsonDocument.Parse(initJson);
        var loginUrl = initDoc.RootElement.GetProperty("login").GetString()
            ?? throw new InvalidOperationException("Nextcloud login URL missing.");
        var poll = initDoc.RootElement.GetProperty("poll");
        var pollEndpoint = poll.GetProperty("endpoint").GetString()
            ?? throw new InvalidOperationException("Nextcloud poll endpoint missing.");
        var pollToken = poll.GetProperty("token").GetString()
            ?? throw new InvalidOperationException("Nextcloud poll token missing.");

        await SavePendingLoginFlowAsync(pollEndpoint, pollToken, baseUrl).ConfigureAwait(false);

        while (_resumeSignal.Wait(0))
        {
        }

        _isPollingLoginFlow = true;
        try
        {
            await _oauthLauncher.OpenBrowserAsync(new Uri(loginUrl)).ConfigureAwait(false);

            var deadline = DateTime.UtcNow.Add(LoginPollTimeout);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                await _resumeSignal.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);

                var outcome = await TryPollOnceAsync(pollEndpoint, pollToken, baseUrl, ct).ConfigureAwait(false);
                if (outcome == LoginPollOutcome.Approved)
                {
                    return;
                }

                if (outcome == LoginPollOutcome.Expired)
                {
                    throw new InvalidOperationException("Nextcloud login session expired. Please try again.");
                }
            }

            var finalOutcome = await TryPollOnceAsync(pollEndpoint, pollToken, baseUrl, ct).ConfigureAwait(false);
            if (finalOutcome == LoginPollOutcome.Approved)
            {
                return;
            }

            throw new TimeoutException("Nextcloud browser login timed out.");
        }
        finally
        {
            _isPollingLoginFlow = false;
        }
    }

    public async Task<bool> TryCompletePendingLoginFlowAsync(CancellationToken ct = default)
    {
        if (_isPollingLoginFlow)
            return false;

        var pollEndpoint = await _secureStorage.GetAsync(PendingPollEndpointKey).ConfigureAwait(false);
        var pollToken = await _secureStorage.GetAsync(PendingPollTokenKey).ConfigureAwait(false);
        var baseUrl = await _secureStorage.GetAsync(PendingServerUrlKey).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(pollEndpoint) ||
            string.IsNullOrWhiteSpace(pollToken) ||
            string.IsNullOrWhiteSpace(baseUrl))
        {
            return false;
        }

        var createdStr = await _secureStorage.GetAsync(PendingCreatedUtcKey).ConfigureAwait(false);
        if (DateTime.TryParse(createdStr, null, DateTimeStyles.RoundtripKind, out var createdUtc) &&
            DateTime.UtcNow - createdUtc.ToUniversalTime() > PendingFlowMaxAge)
        {
            await ClearPendingLoginFlowAsync().ConfigureAwait(false);
            return false;
        }

        var outcome = await TryPollOnceAsync(pollEndpoint, pollToken, baseUrl, ct).ConfigureAwait(false);
        return outcome == LoginPollOutcome.Approved;
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        _serverUrl = string.Empty;
        _username = string.Empty;
        _appPassword = string.Empty;
        await _secureStorage.RemoveAsync(ServerUrlKey).ConfigureAwait(false);
        await _secureStorage.RemoveAsync(UsernameKey).ConfigureAwait(false);
        await _secureStorage.RemoveAsync(AppPasswordKey).ConfigureAwait(false);
        await ClearPendingLoginFlowAsync().ConfigureAwait(false);
    }

    public async Task<RemoteFileMetadata?> GetMetadataAsync(CancellationToken ct = default)
    {
        if (!IsConfigured) return null;

        using var req = CreateAuthorizedRequest(HttpMethod.Head, GetFileUrl());
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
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
        var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            resp.Dispose();
            return null;
        }

        resp.EnsureSuccessStatusCode();
        var ms = new MemoryStream();
        await resp.Content.CopyToAsync(ms, ct).ConfigureAwait(false);
        resp.Dispose();
        ms.Position = 0;
        return ms;
    }

    public async Task<string?> UploadAsync(Stream content, string? expectedETag, CancellationToken ct = default)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("Nextcloud sync is not configured.");

        await EnsureFolderExistsAsync(ct).ConfigureAwait(false);

        using var req = CreateAuthorizedRequest(HttpMethod.Put, GetFileUrl());
        if (!string.IsNullOrEmpty(expectedETag))
        {
            req.Headers.TryAddWithoutValidation("If-Match", expectedETag);
        }

        req.Content = new StreamContent(content);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return resp.Headers.ETag?.Tag;
    }

    private async Task<LoginPollOutcome> TryPollOnceAsync(
        string pollEndpoint,
        string pollToken,
        string baseUrl,
        CancellationToken ct)
    {
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        requestCts.CancelAfter(SinglePollRequestTimeout);

        try
        {
            using var pollReq = new HttpRequestMessage(HttpMethod.Post, pollEndpoint)
            {
                Content = new StringContent($"token={Uri.EscapeDataString(pollToken)}", Encoding.UTF8, "application/x-www-form-urlencoded")
            };
            pollReq.Headers.UserAgent.ParseAdd("DrTinyPaws/1.0");

            using var pollResp = await _http.SendAsync(pollReq, requestCts.Token).ConfigureAwait(false);
            if (pollResp.StatusCode == HttpStatusCode.OK)
            {
                var credsJson = await pollResp.Content.ReadAsStringAsync(requestCts.Token).ConfigureAwait(false);
                using var credsDoc = JsonDocument.Parse(credsJson);
                var server = credsDoc.RootElement.GetProperty("server").GetString() ?? baseUrl;
                var loginName = credsDoc.RootElement.GetProperty("loginName").GetString() ?? string.Empty;
                var appPassword = credsDoc.RootElement.GetProperty("appPassword").GetString() ?? string.Empty;

                await ConfigureManualAsync(server, loginName, appPassword).ConfigureAwait(false);
                await ClearPendingLoginFlowAsync().ConfigureAwait(false);
                return LoginPollOutcome.Approved;
            }

            if (pollResp.StatusCode is HttpStatusCode.Gone or HttpStatusCode.BadRequest)
            {
                await ClearPendingLoginFlowAsync().ConfigureAwait(false);
                return LoginPollOutcome.Expired;
            }

            return LoginPollOutcome.Pending;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            // Android may restrict network sockets or reset connections while backgrounded behind the browser.
            return LoginPollOutcome.Pending;
        }
    }

    private async Task SavePendingLoginFlowAsync(string pollEndpoint, string pollToken, string baseUrl)
    {
        await _secureStorage.SetAsync(PendingPollEndpointKey, pollEndpoint).ConfigureAwait(false);
        await _secureStorage.SetAsync(PendingPollTokenKey, pollToken).ConfigureAwait(false);
        await _secureStorage.SetAsync(PendingServerUrlKey, baseUrl).ConfigureAwait(false);
        await _secureStorage.SetAsync(PendingCreatedUtcKey, DateTime.UtcNow.ToString("O")).ConfigureAwait(false);
    }

    private async Task ClearPendingLoginFlowAsync()
    {
        await _secureStorage.RemoveAsync(PendingPollEndpointKey).ConfigureAwait(false);
        await _secureStorage.RemoveAsync(PendingPollTokenKey).ConfigureAwait(false);
        await _secureStorage.RemoveAsync(PendingServerUrlKey).ConfigureAwait(false);
        await _secureStorage.RemoveAsync(PendingCreatedUtcKey).ConfigureAwait(false);
    }

    private async Task EnsureFolderExistsAsync(CancellationToken ct)
    {
        var mkcol = new HttpMethod("MKCOL");
        using var req = CreateAuthorizedRequest(mkcol, GetFolderUrl());
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        // 201 Created, 200 OK, 204 No Content, or 405 Method Not Allowed (already exists) are all fine
        if (resp.StatusCode != HttpStatusCode.Created &&
            resp.StatusCode != HttpStatusCode.MethodNotAllowed &&
            resp.StatusCode != HttpStatusCode.OK &&
            resp.StatusCode != HttpStatusCode.NoContent)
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

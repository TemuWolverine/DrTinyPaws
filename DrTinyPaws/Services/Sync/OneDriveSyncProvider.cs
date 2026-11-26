using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Sync;

public class OneDriveSyncProvider : ISyncProvider
{
    private const string ClientIdKey = "sync_od_client_id";
    private const string RefreshTokenKey = "sync_od_refresh_token";
    private const string RemoteFileName = "drtinypaws-sync.json";
    private const string AuthorizeEndpoint = "https://login.microsoftonline.com/common/oauth2/v2.0/authorize";
    private const string TokenEndpoint = "https://login.microsoftonline.com/common/oauth2/v2.0/token";
    private const string Scope = "Files.ReadWrite.AppFolder offline_access";

    private readonly ISecureStorage _secureStorage;
    private readonly IOAuthLauncher _oauthLauncher;
    private readonly HttpClient _http = new();

    private string _clientId = string.Empty;
    private string _refreshToken = string.Empty;
    private string _accessToken = string.Empty;
    private DateTime _accessTokenExpiryUtc = DateTime.MinValue;

    public OneDriveSyncProvider(ISecureStorage secureStorage, IOAuthLauncher oauthLauncher)
    {
        _secureStorage = secureStorage;
        _oauthLauncher = oauthLauncher;
    }

    public SyncProviderKind Kind => SyncProviderKind.OneDrive;
    public string DisplayName => "Microsoft OneDrive";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_clientId) && !string.IsNullOrWhiteSpace(_refreshToken);
    public string ClientId => _clientId;

    public async Task LoadConfigurationAsync(CancellationToken ct = default)
    {
        _clientId = await _secureStorage.GetAsync(ClientIdKey) ?? string.Empty;
        _refreshToken = await _secureStorage.GetAsync(RefreshTokenKey) ?? string.Empty;
    }

    public async Task ConnectAsync(string clientId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            throw new ArgumentException("OneDrive OAuth Client ID is required.", nameof(clientId));

        _clientId = clientId.Trim();
        await _secureStorage.SetAsync(ClientIdKey, _clientId);

        var redirectUri = _oauthLauncher.CreateRedirectUri();
        var verifier = PkceHelper.GenerateCodeVerifier();
        var challenge = PkceHelper.GenerateCodeChallenge(verifier);
        var state = Guid.NewGuid().ToString("N");

        var authUrl = new Uri(
            $"{AuthorizeEndpoint}?client_id={Uri.EscapeDataString(_clientId)}" +
            $"&response_type=code" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri.ToString())}" +
            $"&scope={Uri.EscapeDataString(Scope)}" +
            $"&code_challenge={Uri.EscapeDataString(challenge)}" +
            $"&code_challenge_method=S256" +
            $"&state={state}");

        var callbackUri = await _oauthLauncher.LaunchAuthAsync(authUrl, redirectUri, ct);
        var query = PkceHelper.ParseQueryString(callbackUri.Query);
        if (query.TryGetValue("error", out var err))
            throw new InvalidOperationException($"OneDrive sign-in failed: {err}");
        if (!query.TryGetValue("code", out var code))
            throw new InvalidOperationException("OneDrive authorization code missing from callback.");

        await ExchangeTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri.ToString(),
            ["code_verifier"] = verifier,
            ["scope"] = Scope
        }, ct);
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        _refreshToken = string.Empty;
        _accessToken = string.Empty;
        _accessTokenExpiryUtc = DateTime.MinValue;
        await _secureStorage.RemoveAsync(RefreshTokenKey);
    }

    public async Task<RemoteFileMetadata?> GetMetadataAsync(CancellationToken ct = default)
    {
        if (!IsConfigured) return null;
        await EnsureAccessTokenAsync(ct);

        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://graph.microsoft.com/v1.0/me/drive/special/approot:/{RemoteFileName}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        using var resp = await _http.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return null;

        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var etag = doc.RootElement.TryGetProperty("eTag", out var eProp) ? eProp.GetString() : null;
        DateTime? lastMod = doc.RootElement.TryGetProperty("lastModifiedDateTime", out var mProp) && mProp.TryGetDateTime(out var dt) ? dt.ToUniversalTime() : null;
        long? size = doc.RootElement.TryGetProperty("size", out var sProp) && sProp.TryGetInt64(out var sz) ? sz : null;
        return new RemoteFileMetadata(etag, lastMod, size);
    }

    public async Task<Stream?> DownloadAsync(CancellationToken ct = default)
    {
        if (!IsConfigured) return null;
        await EnsureAccessTokenAsync(ct);

        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://graph.microsoft.com/v1.0/me/drive/special/approot:/{RemoteFileName}:/content");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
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
            throw new InvalidOperationException("OneDrive sync is not configured.");
        await EnsureAccessTokenAsync(ct);

        using var req = new HttpRequestMessage(HttpMethod.Put, $"https://graph.microsoft.com/v1.0/me/drive/special/approot:/{RemoteFileName}:/content");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        if (!string.IsNullOrEmpty(expectedETag))
        {
            req.Headers.TryAddWithoutValidation("If-Match", expectedETag);
        }

        req.Content = new StreamContent(content);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("eTag", out var eProp) ? eProp.GetString() : null;
    }

    private async Task EnsureAccessTokenAsync(CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_accessToken) && DateTime.UtcNow < _accessTokenExpiryUtc.AddMinutes(-2))
            return;

        await ExchangeTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = _refreshToken,
            ["scope"] = Scope
        }, ct);
    }

    private async Task ExchangeTokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var resp = await _http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"OneDrive token exchange failed ({resp.StatusCode}): {json}");

        using var doc = JsonDocument.Parse(json);
        _accessToken = doc.RootElement.GetProperty("access_token").GetString() ?? string.Empty;
        var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600;
        _accessTokenExpiryUtc = DateTime.UtcNow.AddSeconds(expiresIn);

        if (doc.RootElement.TryGetProperty("refresh_token", out var rtProp))
        {
            var rt = rtProp.GetString();
            if (!string.IsNullOrEmpty(rt))
            {
                _refreshToken = rt;
                await _secureStorage.SetAsync(RefreshTokenKey, _refreshToken);
            }
        }
    }
}


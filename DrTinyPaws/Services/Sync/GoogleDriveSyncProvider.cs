using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Sync;

public class GoogleDriveSyncProvider : ISyncProvider
{
    private const string ClientIdKey = "sync_gd_client_id";
    private const string RefreshTokenKey = "sync_gd_refresh_token";
    private const string RemoteFileName = "drtinypaws-sync.json";
    private const string AuthorizeEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string Scope = "https://www.googleapis.com/auth/drive.appdata";

    private readonly ISecureStorage _secureStorage;
    private readonly IOAuthLauncher _oauthLauncher;
    private readonly HttpClient _http = new();

    private string _clientId = string.Empty;
    private string _refreshToken = string.Empty;
    private string _accessToken = string.Empty;
    private DateTime _accessTokenExpiryUtc = DateTime.MinValue;
    private string? _cachedFileId;

    public GoogleDriveSyncProvider(ISecureStorage secureStorage, IOAuthLauncher oauthLauncher)
    {
        _secureStorage = secureStorage;
        _oauthLauncher = oauthLauncher;
    }

    public SyncProviderKind Kind => SyncProviderKind.GoogleDrive;
    public string DisplayName => "Google Drive";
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
            throw new ArgumentException("Google OAuth Client ID is required.", nameof(clientId));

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
            $"&access_type=offline" +
            $"&prompt=consent" +
            $"&state={state}");

        var callbackUri = await _oauthLauncher.LaunchAuthAsync(authUrl, redirectUri, ct);
        var query = PkceHelper.ParseQueryString(callbackUri.Query);
        if (query.TryGetValue("error", out var err))
            throw new InvalidOperationException($"Google Drive sign-in failed: {err}");
        if (!query.TryGetValue("code", out var code))
            throw new InvalidOperationException("Google Drive authorization code missing from callback.");

        await ExchangeTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri.ToString(),
            ["code_verifier"] = verifier
        }, ct);
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        _refreshToken = string.Empty;
        _accessToken = string.Empty;
        _accessTokenExpiryUtc = DateTime.MinValue;
        _cachedFileId = null;
        await _secureStorage.RemoveAsync(RefreshTokenKey);
    }

    public async Task<RemoteFileMetadata?> GetMetadataAsync(CancellationToken ct = default)
    {
        if (!IsConfigured) return null;
        await EnsureAccessTokenAsync(ct);

        var fileInfo = await FindAppDataFileAsync(ct);
        if (fileInfo == null) return null;

        _cachedFileId = fileInfo.Value.Id;
        return new RemoteFileMetadata(fileInfo.Value.Version, fileInfo.Value.ModifiedUtc, fileInfo.Value.Size);
    }

    public async Task<Stream?> DownloadAsync(CancellationToken ct = default)
    {
        if (!IsConfigured) return null;
        await EnsureAccessTokenAsync(ct);

        var fileId = _cachedFileId ?? (await FindAppDataFileAsync(ct))?.Id;
        if (string.IsNullOrEmpty(fileId))
            return null;

        _cachedFileId = fileId;
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.googleapis.com/drive/v3/files/{fileId}?alt=media");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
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
            throw new InvalidOperationException("Google Drive sync is not configured.");
        await EnsureAccessTokenAsync(ct);

        var fileId = _cachedFileId ?? (await FindAppDataFileAsync(ct))?.Id;
        var boundary = "drtinypaws_" + Guid.NewGuid().ToString("N");

        var metadata = new GoogleDriveFileMetadata
        {
            Name = RemoteFileName,
            Parents = string.IsNullOrEmpty(fileId) ? ["appDataFolder"] : null
        };
        var metadataJson = JsonSerializer.Serialize(metadata, SyncJsonContext.Default.GoogleDriveFileMetadata);

        using var bodyStream = new MemoryStream();
        using var msContent = new MemoryStream();
        await content.CopyToAsync(msContent, ct);
        var payloadBytes = msContent.ToArray();

        var headerPart =
            $"--{boundary}\r\n" +
            $"Content-Type: application/json; charset=UTF-8\r\n\r\n" +
            $"{metadataJson}\r\n" +
            $"--{boundary}\r\n" +
            $"Content-Type: application/json\r\n\r\n";
        var footerPart = $"\r\n--{boundary}--";

        await bodyStream.WriteAsync(Encoding.UTF8.GetBytes(headerPart), ct);
        await bodyStream.WriteAsync(payloadBytes, ct);
        await bodyStream.WriteAsync(Encoding.UTF8.GetBytes(footerPart), ct);
        bodyStream.Position = 0;

        var url = string.IsNullOrEmpty(fileId)
            ? "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&fields=id,version"
            : $"https://www.googleapis.com/upload/drive/v3/files/{fileId}?uploadType=multipart&fields=id,version";
        var method = string.IsNullOrEmpty(fileId) ? HttpMethod.Post : HttpMethod.Patch;

        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        req.Content = new StreamContent(bodyStream);
        req.Content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/related; boundary={boundary}");

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("id", out var idProp))
        {
            _cachedFileId = idProp.GetString();
        }
        return doc.RootElement.TryGetProperty("version", out var vProp) ? vProp.GetString() : null;
    }

    private async Task<(string Id, string? Version, DateTime? ModifiedUtc, long? Size)?> FindAppDataFileAsync(CancellationToken ct)
    {
        var query = Uri.EscapeDataString($"name = '{RemoteFileName}' and trashed = false");
        var url = $"https://www.googleapis.com/drive/v3/files?spaces=appDataFolder&q={query}&fields=files(id,version,modifiedTime,size)";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var files = doc.RootElement.GetProperty("files");
        if (files.GetArrayLength() == 0)
            return null;

        var f = files[0];
        var id = f.GetProperty("id").GetString() ?? string.Empty;
        var version = f.TryGetProperty("version", out var vProp) ? vProp.GetString() : null;
        DateTime? mod = f.TryGetProperty("modifiedTime", out var mProp) && mProp.TryGetDateTime(out var dt) ? dt.ToUniversalTime() : null;
        long? size = f.TryGetProperty("size", out var sProp) && long.TryParse(sProp.GetString(), out var sz) ? sz : null;
        return (id, version, mod, size);
    }

    private async Task EnsureAccessTokenAsync(CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_accessToken) && DateTime.UtcNow < _accessTokenExpiryUtc.AddMinutes(-2))
            return;

        await ExchangeTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = _refreshToken
        }, ct);
    }

    private async Task ExchangeTokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var resp = await _http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Google Drive token exchange failed ({resp.StatusCode}): {json}");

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


using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Real push delivery via Firebase Cloud Messaging's HTTP v1 API
/// (fcm.googleapis.com/v1/projects/{projectId}/messages:send) — the
/// current API; the older legacy FCM/GCM server-key API is
/// deprecated by Google and deliberately not implemented here.
///
/// HTTP v1 requires an OAuth2 access token, not a static server key.
/// Rather than pull in Google.Apis.Auth (an unverifiable new package
/// dependency in this environment — same constraint noted on
/// SmtpEmailSender's choice of plain SmtpClient over MailKit), this
/// hand-rolls the service-account JWT-bearer flow with the BCL's own
/// RSA/JWT primitives:
///   1. Build a self-signed RS256 JWT asserting the service account
///      (iss/sub = client_email, scope = firebase.messaging, aud =
///      Google's token endpoint, 1-hour expiry).
///   2. Exchange it at oauth2.googleapis.com/token for a bearer
///      access token (cached in-memory until ~60s before expiry).
///   3. POST the FCM message with that bearer token.
/// This is the exact mechanism Google's own client libraries perform
/// under the hood for service-account auth — RFC 7523 JWT-bearer
/// grant — not a simplification of it.
///
/// CONFIG (tenant_integration_configs, integration_type='Push',
/// provider='Fcm', config_json): { "projectId": "...",
/// "clientEmail": "...@...iam.gserviceaccount.com",
/// "privateKeyPem": "-----BEGIN PRIVATE KEY-----\n...\n-----END..." }
/// — the standard three fields out of a downloaded Firebase service
/// account JSON key file.
///
/// CAVEAT (same honesty standard as this codebase's other
/// integrations): written against Google's documented, stable FCM v1
/// request/response and OAuth2 JWT-bearer shapes, not exercised
/// against a live Firebase project in this environment (no network
/// access to fcm.googleapis.com / oauth2.googleapis.com here).
/// </summary>
public class FcmPushSender : IPushSender
{
    private readonly HttpClient _http;
    private readonly string _projectId;
    private readonly string _clientEmail;
    private readonly string _privateKeyPem;
    private readonly ILogger _logger;

    private string? _cachedAccessToken;
    private DateTimeOffset _cachedTokenExpiresAt = DateTimeOffset.MinValue;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string Scope = "https://www.googleapis.com/auth/firebase.messaging";

    public FcmPushSender(HttpClient http, string projectId, string clientEmail, string privateKeyPem, ILogger logger)
    {
        _http = http;
        _projectId = projectId;
        _clientEmail = clientEmail;
        _privateKeyPem = privateKeyPem;
        _logger = logger;
    }

    public async Task<PushSendResult> SendAsync(string deviceToken, string title, string body, IReadOnlyDictionary<string, string>? data, CancellationToken ct)
    {
        try
        {
            var accessToken = await GetAccessTokenAsync(ct);

            var message = new Dictionary<string, object?>
            {
                ["message"] = new Dictionary<string, object?>
                {
                    ["token"] = deviceToken,
                    ["notification"] = new Dictionary<string, object?> { ["title"] = title, ["body"] = body },
                    ["data"] = data ?? new Dictionary<string, string>()
                }
            };

            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://fcm.googleapis.com/v1/projects/{_projectId}/messages:send");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Content = new StringContent(JsonSerializer.Serialize(message), Encoding.UTF8, "application/json");

            using var response = await _http.SendAsync(request, ct);
            var responseBody = await response.Content.ReadAsStringAsync(ct);

            if (response.IsSuccessStatusCode)
                return new PushSendResult(true, null);

            // FCM v1 error shape: {"error": {"status": "NOT_FOUND" | "UNREGISTERED" | ..., "message": "..."}}
            var invalidTokenStatuses = new[] { "NOT_FOUND", "UNREGISTERED", "INVALID_ARGUMENT" };
            var isInvalidToken = false;
            try
            {
                using var doc = JsonDocument.Parse(responseBody);
                if (doc.RootElement.TryGetProperty("error", out var err) &&
                    err.TryGetProperty("status", out var status) &&
                    invalidTokenStatuses.Contains(status.GetString()))
                {
                    isInvalidToken = true;
                }
            }
            catch (JsonException) { /* non-JSON error body — treat as transient, not invalid-token */ }

            return new PushSendResult(false, $"FCM {(int)response.StatusCode}: {responseBody}", isInvalidToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FCM push send failed");
            return new PushSendResult(false, ex.Message);
        }
    }

    private async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        if (_cachedAccessToken is not null && DateTimeOffset.UtcNow < _cachedTokenExpiresAt)
            return _cachedAccessToken;

        await _tokenLock.WaitAsync(ct);
        try
        {
            if (_cachedAccessToken is not null && DateTimeOffset.UtcNow < _cachedTokenExpiresAt)
                return _cachedAccessToken;

            var now = DateTimeOffset.UtcNow;
            var jwt = BuildSignedJwt(now, now.AddHours(1));

            using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                    ["assertion"] = jwt
                })
            };

            using var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            response.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(body);
            var accessToken = doc.RootElement.GetProperty("access_token").GetString()
                ?? throw new InvalidOperationException("Token response had no access_token.");
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600;

            _cachedAccessToken = accessToken;
            // Refresh a minute early so an in-flight send never races an
            // expiry that happens mid-request.
            _cachedTokenExpiresAt = now.AddSeconds(Math.Max(60, expiresIn - 60));
            return accessToken;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private string BuildSignedJwt(DateTimeOffset issuedAt, DateTimeOffset expiresAt)
    {
        var header = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var claims = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = _clientEmail,
            sub = _clientEmail,
            scope = Scope,
            aud = TokenEndpoint,
            iat = issuedAt.ToUnixTimeSeconds(),
            exp = expiresAt.ToUnixTimeSeconds()
        }));

        var unsigned = $"{header}.{claims}";
        using var rsa = RSA.Create();
        rsa.ImportFromPem(_privateKeyPem);
        var signature = rsa.SignData(Encoding.UTF8.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        return $"{unsigned}.{Base64UrlEncode(signature)}";
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

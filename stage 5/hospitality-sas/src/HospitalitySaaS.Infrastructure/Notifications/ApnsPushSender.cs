using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Real push delivery via Apple Push Notification service's HTTP/2
/// provider API, token-based auth (a .p8 auth key + Team ID + Key ID —
/// Apple's recommended approach over the older certificate-based
/// auth, since one key works for every app the team owns and never
/// expires the way a push cert does).
///
/// Same hand-rolled-JWT posture as FcmPushSender, here for ES256
/// instead of RS256: builds and signs a provider token per Apple's
/// documented shape (header carries "kid"; claims carry "iss"=team ID
/// and "iat"), caches it (Apple allows reuse for up to an hour; this
/// refreshes at 50 minutes), and sends it as a Bearer token on every
/// request — Apple's HTTP/2 API expects the token per-request, not a
/// one-time handshake.
///
/// CONFIG (tenant_integration_configs, integration_type='Push',
/// provider='Apns', config_json): { "teamId": "...", "keyId": "...",
/// "bundleId": "com.tenant.app", "privateKeyPem": "-----BEGIN
/// PRIVATE KEY-----\n...", "useSandbox": "false" }.
///
/// CAVEAT: same posture as FcmPushSender — written to Apple's
/// documented HTTP/2 provider API shape (endpoint, headers, JSON
/// error reasons), not exercised against a live APNs endpoint in this
/// environment (no network access to api.push.apple.com here). HTTP/2
/// is mandatory for this API; HttpClientHandler must be configured to
/// allow it (see PushSenderFactory's HttpClient registration).
/// </summary>
public class ApnsPushSender : IPushSender
{
    private readonly HttpClient _http;
    private readonly string _teamId;
    private readonly string _keyId;
    private readonly string _bundleId;
    private readonly string _privateKeyPem;
    private readonly bool _useSandbox;
    private readonly ILogger _logger;

    private string? _cachedToken;
    private DateTimeOffset _cachedTokenExpiresAt = DateTimeOffset.MinValue;
    private readonly object _tokenLock = new();

    private static readonly HashSet<string> InvalidTokenReasons = new(StringComparer.OrdinalIgnoreCase)
    {
        "BadDeviceToken", "Unregistered", "DeviceTokenNotForTopic"
    };

    public ApnsPushSender(HttpClient http, string teamId, string keyId, string bundleId, string privateKeyPem, bool useSandbox, ILogger logger)
    {
        _http = http;
        _teamId = teamId;
        _keyId = keyId;
        _bundleId = bundleId;
        _privateKeyPem = privateKeyPem;
        _useSandbox = useSandbox;
        _logger = logger;
    }

    public async Task<PushSendResult> SendAsync(string deviceToken, string title, string body, IReadOnlyDictionary<string, string>? data, CancellationToken ct)
    {
        try
        {
            var host = _useSandbox ? "api.sandbox.push.apple.com" : "api.push.apple.com";
            var payload = new Dictionary<string, object?>
            {
                ["aps"] = new Dictionary<string, object?>
                {
                    ["alert"] = new Dictionary<string, object?> { ["title"] = title, ["body"] = body },
                    ["sound"] = "default"
                }
            };
            if (data is not null)
                foreach (var kv in data)
                    payload[kv.Key] = kv.Value;

            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/3/device/{deviceToken}")
            {
                Version = new Version(2, 0),
#if NET6_0_OR_GREATER
                VersionPolicy = HttpVersionPolicy.RequestVersionExact,
#endif
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("bearer", GetProviderToken());
            request.Headers.Add("apns-topic", _bundleId);
            request.Headers.Add("apns-push-type", "alert");
            request.Headers.Add("apns-priority", "10");

            using var response = await _http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return new PushSendResult(true, null);

            var responseBody = await response.Content.ReadAsStringAsync(ct);
            var isInvalidToken = false;
            try
            {
                using var doc = JsonDocument.Parse(responseBody);
                if (doc.RootElement.TryGetProperty("reason", out var reason) &&
                    InvalidTokenReasons.Contains(reason.GetString() ?? ""))
                {
                    isInvalidToken = true;
                }
            }
            catch (JsonException) { /* non-JSON body — treat as transient */ }

            return new PushSendResult(false, $"APNs {(int)response.StatusCode}: {responseBody}", isInvalidToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "APNs push send failed");
            return new PushSendResult(false, ex.Message);
        }
    }

    private string GetProviderToken()
    {
        lock (_tokenLock)
        {
            if (_cachedToken is not null && DateTimeOffset.UtcNow < _cachedTokenExpiresAt)
                return _cachedToken;

            var now = DateTimeOffset.UtcNow;
            var header = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "ES256", kid = _keyId }));
            var claims = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new { iss = _teamId, iat = now.ToUnixTimeSeconds() }));
            var unsigned = $"{header}.{claims}";

            using var ec = ECDsa.Create();
            ec.ImportFromPem(_privateKeyPem);
            // APNs wants the raw (r||s) IEEE P1363 signature, which is
            // exactly what .NET's ECDsa.SignData produces by default —
            // NOT DER/ASN.1 (a common gotcha porting from OpenSSL-based
            // implementations, which default to DER).
            var signature = ec.SignData(Encoding.UTF8.GetBytes(unsigned), HashAlgorithmName.SHA256);

            _cachedToken = $"{unsigned}.{Base64UrlEncode(signature)}";
            _cachedTokenExpiresAt = now.AddMinutes(50);
            return _cachedToken;
        }
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

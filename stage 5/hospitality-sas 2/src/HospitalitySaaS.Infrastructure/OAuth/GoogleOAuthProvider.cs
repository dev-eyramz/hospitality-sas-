using System.Net.Http.Json;
using System.Text.Json;

namespace HospitalitySaaS.Infrastructure.OAuth;

/// <summary>
/// "Sign in with Google" via the standard OAuth 2.0 authorization-code
/// + OIDC flow, with PKCE. Written to Google's documented, stable
/// endpoint shapes (accounts.google.com authorize, oauth2.googleapis.com
/// token, www.googleapis.com/oauth2/v3/certs JWKS) — see this project's
/// existing caveat on StripePaymentGateway for the same "not verified
/// by execution against a live Google account, written to spec"
/// posture; no live credentials exist in this environment to test
/// against.
/// </summary>
public class GoogleOAuthProvider : IOAuthProvider
{
    public const string AuthorizationEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    public const string JwksUrl = "https://www.googleapis.com/oauth2/v3/certs";
    public const string Issuer = "https://accounts.google.com";

    private readonly OAuthClientCredentials _credentials;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly OidcIdTokenValidator _idTokenValidator;

    public string ProviderName => "Google";

    public GoogleOAuthProvider(OAuthClientCredentials credentials, IHttpClientFactory httpClientFactory, OidcIdTokenValidator idTokenValidator)
    {
        _credentials = credentials;
        _httpClientFactory = httpClientFactory;
        _idTokenValidator = idTokenValidator;
    }

    public string BuildAuthorizationUrl(string state, string codeChallenge, string redirectUri)
    {
        var query = new Dictionary<string, string>
        {
            ["client_id"] = _credentials.ClientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = "openid email profile",
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            // Ensures Google always returns a fresh consent screen result
            // rather than silently reusing a prior session's grant in a
            // way that could surprise a user switching Google accounts.
            ["prompt"] = "select_account"
        };

        return AuthorizationEndpoint + "?" + string.Join("&", query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public async Task<OAuthIdentity> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient("OAuthGoogle");

        var tokenResponse = await client.PostAsync(TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["code"] = code,
            ["client_id"] = _credentials.ClientId,
            ["client_secret"] = _credentials.ClientSecret ?? "",
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code",
            ["code_verifier"] = codeVerifier
        }), ct);

        if (!tokenResponse.IsSuccessStatusCode)
        {
            var errorBody = await tokenResponse.Content.ReadAsStringAsync(ct);
            throw new OAuthExchangeException($"Google token exchange failed ({(int)tokenResponse.StatusCode}): {errorBody}");
        }

        var payload = await tokenResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (!payload.TryGetProperty("id_token", out var idTokenEl))
            throw new OAuthExchangeException("Google token response did not include an id_token.");

        var idToken = idTokenEl.GetString()!;
        var validated = await _idTokenValidator.ValidateAsync(idToken, JwksUrl, Issuer, _credentials.ClientId, ct);

        var sub = validated.Claims.FirstOrDefault(c => c.Type == "sub")?.Value
            ?? throw new OAuthExchangeException("Google id_token missing sub claim.");
        var email = validated.Claims.FirstOrDefault(c => c.Type == "email")?.Value;
        var emailVerified = validated.Claims.FirstOrDefault(c => c.Type == "email_verified")?.Value == "true";
        var name = validated.Claims.FirstOrDefault(c => c.Type == "name")?.Value;

        return new OAuthIdentity(sub, email, emailVerified, name);
    }
}

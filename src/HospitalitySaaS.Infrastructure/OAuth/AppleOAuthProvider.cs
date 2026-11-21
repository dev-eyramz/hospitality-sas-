using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace HospitalitySaaS.Infrastructure.OAuth;

/// <summary>
/// "Sign in with Apple." Two things make this meaningfully different
/// from Google's flow, both handled here:
///
/// 1. Apple has no long-lived client secret — instead the client
///    authenticates the token request with a short-lived (this
///    implementation issues 5-minute) JWT signed with ES256 using the
///    tenant's Apple "Sign in with Apple" private key (the .p8 file
///    downloaded once from the Apple Developer portal), keyed by
///    AppleKeyId/AppleTeamId. Regenerated fresh on every exchange —
///    see BuildClientSecretJwt.
/// 2. Apple only returns the user's name/email verification-adjacent
///    data on the user's VERY FIRST authorization — subsequent logins
///    omit them entirely. This provider reads email straight out of
///    the verified id_token (which Apple DOES include every time),
///    which is why OAuthLoginService must persist whatever it gets on
///    first login rather than expecting to re-fetch it later.
///
/// Written to Apple's documented endpoint/claim shapes
/// (appleid.apple.com) — same "not verified against live credentials"
/// caveat as GoogleOAuthProvider.
/// </summary>
public class AppleOAuthProvider : IOAuthProvider
{
    public const string AuthorizationEndpoint = "https://appleid.apple.com/auth/authorize";
    public const string TokenEndpoint = "https://appleid.apple.com/auth/token";
    public const string JwksUrl = "https://appleid.apple.com/auth/keys";
    public const string Issuer = "https://appleid.apple.com";

    private readonly OAuthClientCredentials _credentials;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly OidcIdTokenValidator _idTokenValidator;

    public string ProviderName => "Apple";

    public AppleOAuthProvider(OAuthClientCredentials credentials, IHttpClientFactory httpClientFactory, OidcIdTokenValidator idTokenValidator)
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
            ["scope"] = "name email",
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            // Apple POSTs the callback (response_mode=form_post) rather
            // than a GET redirect when `scope` includes name/email —
            // the frontend's callback route must accept a POSTed form,
            // not just query params, to receive `code`/`state`/`user`.
            ["response_mode"] = "form_post"
        };

        return AuthorizationEndpoint + "?" + string.Join("&", query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public async Task<OAuthIdentity> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken ct)
    {
        var clientSecret = BuildClientSecretJwt();
        var client = _httpClientFactory.CreateClient("OAuthApple");

        var tokenResponse = await client.PostAsync(TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["code"] = code,
            ["client_id"] = _credentials.ClientId,
            ["client_secret"] = clientSecret,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code",
            ["code_verifier"] = codeVerifier
        }), ct);

        if (!tokenResponse.IsSuccessStatusCode)
        {
            var errorBody = await tokenResponse.Content.ReadAsStringAsync(ct);
            throw new OAuthExchangeException($"Apple token exchange failed ({(int)tokenResponse.StatusCode}): {errorBody}");
        }

        var payload = await tokenResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (!payload.TryGetProperty("id_token", out var idTokenEl))
            throw new OAuthExchangeException("Apple token response did not include an id_token.");

        var idToken = idTokenEl.GetString()!;
        var validated = await _idTokenValidator.ValidateAsync(idToken, JwksUrl, Issuer, _credentials.ClientId, ct);

        var sub = validated.Claims.FirstOrDefault(c => c.Type == "sub")?.Value
            ?? throw new OAuthExchangeException("Apple id_token missing sub claim.");
        var email = validated.Claims.FirstOrDefault(c => c.Type == "email")?.Value;
        // Apple's claim is the string "true"/"false" OR, inconsistently
        // across historical API versions, a literal boolean — check both.
        var emailVerifiedClaim = validated.Claims.FirstOrDefault(c => c.Type == "email_verified")?.Value;
        var emailVerified = emailVerifiedClaim is "true" or "1";

        return new OAuthIdentity(sub, email, emailVerified, Name: null); // Apple never puts name in the id_token — see class doc comment; name (if present) arrives as a separate `user` form field on first login only, handled by the controller, not here.
    }

    /// <summary>
    /// Apple's "client_secret" is not a static value — it's a JWT the
    /// CLIENT (this API) mints and signs itself with the private key
    /// from the tenant's downloaded .p8 file, proving control of that
    /// key without ever transmitting it. Kept short-lived (5 minutes,
    /// well under Apple's 6-month maximum) since a fresh one is cheap
    /// to mint per request and a shorter lifetime is strictly safer.
    /// </summary>
    private string BuildClientSecretJwt()
    {
        if (string.IsNullOrWhiteSpace(_credentials.ApplePrivateKeyPem)
            || string.IsNullOrWhiteSpace(_credentials.AppleKeyId)
            || string.IsNullOrWhiteSpace(_credentials.AppleTeamId))
        {
            throw new OAuthExchangeException("Apple OAuth is not fully configured (missing team id, key id, or private key).");
        }

        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(_credentials.ApplePrivateKeyPem); // .NET's built-in PEM import (PKCS8 EC private key, as Apple's .p8 files are)

        var securityKey = new ECDsaSecurityKey(ecdsa) { KeyId = _credentials.AppleKeyId };
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.EcdsaSha256);

        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(
            issuer: _credentials.AppleTeamId,
            audience: Issuer,
            claims: new[] { new Claim("sub", _credentials.ClientId) },
            notBefore: now,
            expires: now.AddMinutes(5),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

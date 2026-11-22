using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace HospitalitySaaS.Infrastructure.OAuth;

/// <summary>
/// Fetches and caches a provider's published JWKS (JSON Web Key Set)
/// and uses it to cryptographically verify an id_token's signature,
/// issuer, audience, and expiry — this is what actually makes OAuth
/// login trustworthy: without signature verification against the
/// provider's real public keys, a client could hand this API a
/// forged id_token claiming to be any user. Shared by both
/// GoogleOAuthProvider and AppleOAuthProvider since RS256 JWKS
/// verification is identical between them; only the JWKS URL,
/// issuer, and audience differ.
///
/// CACHING: keys are cached for 1 hour (both providers rotate keys
/// infrequently and publish overlapping old+new keys during rotation
/// specifically so callers can cache safely) — avoids a network round
/// trip to Google/Apple on every single login.
/// </summary>
public class OidcIdTokenValidator
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;
    private readonly ILogger<OidcIdTokenValidator> _logger;

    public OidcIdTokenValidator(IHttpClientFactory httpClientFactory, IMemoryCache cache, ILogger<OidcIdTokenValidator> logger)
    {
        _httpClientFactory = httpClientFactory;
        _cache = cache;
        _logger = logger;
    }

    public async Task<JwtSecurityToken> ValidateAsync(
        string idToken,
        string jwksUrl,
        string expectedIssuer,
        string expectedAudience,
        CancellationToken ct)
    {
        var signingKeys = await GetSigningKeysAsync(jwksUrl, ct);

        var handler = new JwtSecurityTokenHandler();
        var validationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = expectedIssuer,
            ValidateAudience = true,
            ValidAudience = expectedAudience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = signingKeys,
            ClockSkew = TimeSpan.FromMinutes(2)
        };

        try
        {
            handler.ValidateToken(idToken, validationParameters, out var validatedToken);
            return (JwtSecurityToken)validatedToken;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "id_token validation failed for issuer {Issuer}", expectedIssuer);
            throw new OAuthExchangeException("Unable to verify identity token.", ex);
        }
    }

    private async Task<IEnumerable<SecurityKey>> GetSigningKeysAsync(string jwksUrl, CancellationToken ct)
    {
        if (_cache.TryGetValue<List<SecurityKey>>(jwksUrl, out var cached) && cached is not null)
            return cached;

        var client = _httpClientFactory.CreateClient("OAuthJwks");
        var json = await client.GetStringAsync(jwksUrl, ct);
        var doc = JsonDocument.Parse(json);

        var keys = new List<SecurityKey>();
        foreach (var jwk in doc.RootElement.GetProperty("keys").EnumerateArray())
        {
            var kty = jwk.GetProperty("kty").GetString();
            if (kty != "RSA")
                continue; // both Google and Apple publish RSA keys for id_token signing

            var kid = jwk.TryGetProperty("kid", out var kidEl) ? kidEl.GetString() : null;
            var n = Base64UrlDecode(jwk.GetProperty("n").GetString()!);
            var e = Base64UrlDecode(jwk.GetProperty("e").GetString()!);

            var rsa = RSA.Create(new RSAParameters { Modulus = n, Exponent = e });
            keys.Add(new RsaSecurityKey(rsa) { KeyId = kid });
        }

        // 1-hour cache, sliding — see class doc comment.
        _cache.Set(jwksUrl, keys, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1) });
        return keys;
    }

    private static byte[] Base64UrlDecode(string input)
    {
        var s = input.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
        }
        return Convert.FromBase64String(s);
    }
}

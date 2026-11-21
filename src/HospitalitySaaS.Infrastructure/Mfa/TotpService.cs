using System.Security.Cryptography;
using System.Text;

namespace HospitalitySaaS.Infrastructure.Mfa;

/// <summary>
/// Hand-rolled RFC 4226 (HOTP) / RFC 6238 (TOTP) implementation —
/// deliberately no external NuGet dependency (Otp.NET etc.) since
/// this environment's package restore is restricted to what's already
/// vendored; the algorithm itself is short and precisely specified,
/// so implementing it directly against HMACSHA1 is no less correct
/// than a library wrapper would be. Compatible with every standard
/// authenticator app (Google Authenticator, Authy, 1Password,
/// Microsoft Authenticator, etc.) — 6-digit codes, 30-second step,
/// HMAC-SHA1, which is what those apps hardcode regardless of what a
/// provisioning URI says (SHA-256/512 "support" is inconsistently
/// honored across apps in practice, so SHA1 is the actually
/// interoperable choice here, matching the near-universal real-world
/// default).
/// </summary>
public static class TotpService
{
    private const int CodeDigits = 6;
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(30);
    // How many steps before/after "now" to accept, to tolerate clock
    // drift between the server and the user's phone — +/-1 step
    // (i.e. a 90-second acceptance window) is the standard tradeoff
    // between usability and not making brute force meaningfully easier.
    private const int AllowedDriftSteps = 1;

    /// <summary>Generates a cryptographically random 160-bit (20-byte) secret, Base32-encoded — the RFC 4226-recommended key length for HMAC-SHA1.</summary>
    public static string GenerateSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(20);
        return Base32Encode(bytes);
    }

    /// <summary>
    /// otpauth:// provisioning URI for QR-code/manual entry into an
    /// authenticator app. `issuer` and `accountLabel` are both shown
    /// to the user in their authenticator app — issuer should be the
    /// product name, accountLabel the user's email so multiple
    /// accounts/tenants stay distinguishable in a shared authenticator app.
    /// </summary>
    public static string BuildProvisioningUri(string secret, string issuer, string accountLabel)
    {
        var encodedIssuer = Uri.EscapeDataString(issuer);
        var encodedLabel = Uri.EscapeDataString($"{issuer}:{accountLabel}");
        return $"otpauth://totp/{encodedLabel}?secret={secret}&issuer={encodedIssuer}&algorithm=SHA1&digits={CodeDigits}&period={(int)Step.TotalSeconds}";
    }

    /// <summary>
    /// Verifies a user-supplied 6-digit code against the secret,
    /// tolerating +/-1 step of clock drift. Constant-time comparison
    /// per candidate to avoid timing side-channels on which digit
    /// differs (the AllowedDriftSteps loop itself isn't constant-time
    /// across which window matched, but that leaks at most "your
    /// clock is off," not any part of the secret or code).
    /// </summary>
    public static bool VerifyCode(string base32Secret, string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return false;

        code = code.Trim().Replace(" ", "");
        if (code.Length != CodeDigits || !code.All(char.IsDigit))
            return false;

        var secretBytes = Base32Decode(base32Secret);
        var currentCounter = GetCounter(DateTimeOffset.UtcNow, Step);

        for (var drift = -AllowedDriftSteps; drift <= AllowedDriftSteps; drift++)
        {
            var candidate = ComputeHotp(secretBytes, currentCounter + drift);
            if (FixedTimeEquals(candidate, code))
                return true;
        }

        return false;
    }

    private static long GetCounter(DateTimeOffset timestamp, TimeSpan step) =>
        (long)(timestamp.ToUnixTimeSeconds() / step.TotalSeconds);

    private static string ComputeHotp(byte[] secret, long counter)
    {
        var counterBytes = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(counterBytes); // RFC 4226 counter is big-endian

        using var hmac = new HMACSHA1(secret);
        var hash = hmac.ComputeHash(counterBytes);

        var offset = hash[^1] & 0x0F;
        var binaryCode = ((hash[offset] & 0x7F) << 24)
            | ((hash[offset + 1] & 0xFF) << 16)
            | ((hash[offset + 2] & 0xFF) << 8)
            | (hash[offset + 3] & 0xFF);

        var otp = binaryCode % (int)Math.Pow(10, CodeDigits);
        return otp.ToString().PadLeft(CodeDigits, '0');
    }

    private static bool FixedTimeEquals(string a, string b)
    {
        if (a.Length != b.Length)
            return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
    }

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Base32Encode(byte[] data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int bitBuffer = 0, bitsInBuffer = 0;

        foreach (var b in data)
        {
            bitBuffer = (bitBuffer << 8) | b;
            bitsInBuffer += 8;
            while (bitsInBuffer >= 5)
            {
                bitsInBuffer -= 5;
                sb.Append(Base32Alphabet[(bitBuffer >> bitsInBuffer) & 0x1F]);
            }
        }

        if (bitsInBuffer > 0)
            sb.Append(Base32Alphabet[(bitBuffer << (5 - bitsInBuffer)) & 0x1F]);

        return sb.ToString();
    }

    public static byte[] Base32Decode(string base32)
    {
        base32 = base32.Trim().TrimEnd('=').ToUpperInvariant();
        var output = new List<byte>(base32.Length * 5 / 8);
        int bitBuffer = 0, bitsInBuffer = 0;

        foreach (var c in base32)
        {
            var index = Base32Alphabet.IndexOf(c);
            if (index < 0)
                continue; // skip any stray formatting characters defensively

            bitBuffer = (bitBuffer << 5) | index;
            bitsInBuffer += 5;
            if (bitsInBuffer >= 8)
            {
                bitsInBuffer -= 8;
                output.Add((byte)((bitBuffer >> bitsInBuffer) & 0xFF));
            }
        }

        return output.ToArray();
    }
}

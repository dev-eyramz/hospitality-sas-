using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HospitalitySaaS.Application.Payments;

public enum EganowTransactionDirection
{
    Collection,
    Payout
}

public static class EganowTransactionIdGenerator
{
    public static string ForTenant(
        string tenantName,
        string venueName,
        EganowTransactionDirection direction,
        DateTimeOffset timestamp)
    {
        var marker = direction == EganowTransactionDirection.Collection ? "COL" : "PO";
        var utc = timestamp.UtcDateTime;
        return $"{ThreeCharacterAbbreviation(tenantName)}{ThreeCharacterAbbreviation(venueName)}{marker}" +
            $"{utc.ToString("HHmmssyyyyMMdd", CultureInfo.InvariantCulture)}{RandomSuffix()}";
    }

    public static string ForPlatform(
        string productType,
        EganowTransactionDirection direction,
        DateTimeOffset timestamp)
    {
        var marker = direction == EganowTransactionDirection.Collection ? "COL" : "PO";
        var utc = timestamp.UtcDateTime;
        return $"BOF{utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}" +
            $"{Normalize(productType)}{marker}{RandomSuffix()}";
    }

    private static string ThreeCharacterAbbreviation(string value)
    {
        var normalized = Normalize(value);
        if (normalized.Length == 0)
            throw new ArgumentException("Names used to create a tenant transaction ID must contain letters or numbers.", nameof(value));
        return normalized.Length >= 3
            ? normalized[..3]
            : normalized.PadRight(3, normalized[^1]);
    }

    private static string Normalize(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsAsciiLetterOrDigit(character))
                builder.Append(char.ToUpperInvariant(character));
        }
        return builder.ToString();
    }

    private static string RandomSuffix() =>
        RandomNumberGenerator.GetInt32(0, 1000).ToString("D3", CultureInfo.InvariantCulture);
}

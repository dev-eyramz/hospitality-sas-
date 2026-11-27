namespace HospitalitySaaS.Application.Files;

internal static class FileContentSignatureValidator
{
    public static bool Matches(string contentType, ReadOnlySpan<byte> content)
    {
        return contentType.ToLowerInvariant() switch
        {
            "image/jpeg" => content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF,
            "image/png" => content.Length >= 8 &&
                           content[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
            "image/webp" => content.Length >= 12 &&
                            content[..4].SequenceEqual("RIFF"u8) &&
                            content.Slice(8, 4).SequenceEqual("WEBP"u8),
            "image/gif" => content.Length >= 6 &&
                           (content[..6].SequenceEqual("GIF87a"u8) || content[..6].SequenceEqual("GIF89a"u8)),
            "application/pdf" => content.StartsWith("%PDF-"u8),
            _ => false
        };
    }
}

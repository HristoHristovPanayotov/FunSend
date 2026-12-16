namespace FunSend.Services.Common;

/// <summary>
/// Reads the first bytes of a file to say what it really is.
///
/// An extension and a content type are both supplied by whoever is uploading,
/// so neither says anything about the contents. Checking the signature is what
/// stops a file called face.jpg from being something else entirely.
/// </summary>
public static class ImageSignature
{
    /// <summary>Bytes needed to recognise every format below.</summary>
    public const int HeaderLength = 12;

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] Riff = "RIFF"u8.ToArray();
    private static readonly byte[] Webp = "WEBP"u8.ToArray();

    /// <summary>
    /// The extension the bytes themselves say this is, or null when they match
    /// no format known here. JPEG always answers ".jpg", so a file named
    /// .jpeg is compared on the format rather than on the spelling.
    /// </summary>
    public static string? Detect(ReadOnlySpan<byte> header)
    {
        if (StartsWith(header, Png))
        {
            return ".png";
        }

        if (StartsWith(header, Jpeg))
        {
            return ".jpg";
        }

        // RIFF....WEBP: a container tag, then four bytes of length, then the form.
        if (header.Length >= 12
            && StartsWith(header, Riff)
            && header[8..12].SequenceEqual(Webp))
        {
            return ".webp";
        }

        return null;
    }

    /// <summary>
    /// True when the bytes match the extension they arrived under. The two
    /// spellings of JPEG count as the same format.
    /// </summary>
    public static bool Matches(ReadOnlySpan<byte> header, string extension)
    {
        var detected = Detect(header);

        if (detected is null)
        {
            return false;
        }

        var claimed = extension.ToLowerInvariant() switch
        {
            ".jpeg" => ".jpg",
            var other => other
        };

        return detected == claimed;
    }

    private static bool StartsWith(ReadOnlySpan<byte> header, ReadOnlySpan<byte> signature)
        => header.Length >= signature.Length
            && header[..signature.Length].SequenceEqual(signature);
}

namespace Wedding_Proposal_BE.Features.Subscriptions.Application;

/// What counts as an acceptable bank slip. The file's real type is read from its first
/// bytes, never taken from the name or the Content-Type the client claims, so a renamed
/// executable or HTML page can't be stored and later opened by an admin.
public static class SlipRules
{
    public static readonly IReadOnlyList<string> AcceptedContentTypes =
        ["image/jpeg", "image/png", "image/webp", "application/pdf"];

    /// Bytes needed to recognise every accepted type.
    public const int SniffLength = 12;

    /// The detected content type, or null when the file isn't an accepted type.
    public static string? DetectContentType(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF) return "image/jpeg";
        if (head.Length >= 8 && head[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "image/png";
        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        if (head.Length >= 5 && head[..5].SequenceEqual("%PDF-"u8)) return "application/pdf";
        return null;
    }

    public static string ExtensionFor(string contentType) => contentType switch
    {
        "image/png" => ".png",
        "image/webp" => ".webp",
        "application/pdf" => ".pdf",
        _ => ".jpg"
    };

    /// Keeps only the last path segment and drops control characters, for display.
    public static string? CleanFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var name = fileName.Replace('\\', '/').Split('/').Last();
        name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return name.Length == 0 ? null : name;
    }
}

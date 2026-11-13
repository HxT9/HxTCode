namespace HxTCode;

// Pictures the model can be shown: known by their extension.
public static class Images
{
    // Bigger ones aren't sent.
    public const long MaxBytes = 20 * 1024 * 1024;

    // "image/png" and the like, or null when `path` isn't a picture.
    public static string? MediaType(string path) => Path.GetExtension(path).ToLowerInvariant() switch {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => null,
    };

    // "image, 12 KB".
    public static string Summary(long bytes) =>
        bytes < 1024 ? $"image, {bytes} bytes" : bytes < 1024 * 1024 ? $"image, {bytes / 1024} KB" : $"image, {bytes / (1024.0 * 1024):0.#} MB";
}

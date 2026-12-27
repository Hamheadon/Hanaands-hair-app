namespace HauseOfH.Service;

internal static class SelectedImageCache
{
    internal static async Task<string> CopyAsync(Stream source, string cacheDirectory, string fileName)
    {
        string extension = Path.GetExtension(fileName);
        if (extension.Length > 10 || extension.Skip(1).Any(c => !char.IsAsciiLetterOrDigit(c)))
            extension = string.Empty;
        Directory.CreateDirectory(cacheDirectory);
        string path = Path.Combine(cacheDirectory, $"selected-image-{Guid.NewGuid():N}{extension}");
        bool created = false;
        try
        {
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true);
            created = true;
            await source.CopyToAsync(target);
            return path;
        }
        catch
        {
            if (created)
                File.Delete(path);
            throw;
        }
    }
}

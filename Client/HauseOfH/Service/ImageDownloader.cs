using System.Net.Http.Headers;
using System.Diagnostics.CodeAnalysis;

namespace HauseOfH.Service;

internal static class ImageDownloader
{
    internal static async Task DownloadAsync(HttpClient client, string url, string savePath)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        await DownloadAsync(client, request, savePath);
    }

    internal static async Task DownloadProfileAsync(
        HttpClient client, string backendUrl, string requesterId, string userId, string token, string savePath)
    {
        ValidateProfileUserId(requesterId);
        ValidateProfileUserId(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        using var request = new HttpRequestMessage(HttpMethod.Get, ProfileUri(backendUrl, userId));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-User-Id", requesterId);
        await DownloadAsync(client, request, savePath);
    }

    internal static async Task UploadProfileAsync(
        HttpClient client, string backendUrl, string userId, string token, Stream image)
    {
        ValidateProfileUserId(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentNullException.ThrowIfNull(image);
        using var request = new HttpRequestMessage(HttpMethod.Put, ProfileUri(backendUrl, userId));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-User-Id", userId);
        request.Content = new StreamContent(image);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    private static Uri ProfileUri(string backendUrl, string userId)
    {
        if (!Uri.TryCreate(backendUrl, UriKind.Absolute, out var backend)
            || backend.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(backend.UserInfo)
            || !string.IsNullOrEmpty(backend.Query) || !string.IsNullOrEmpty(backend.Fragment))
            throw new InvalidOperationException("The profile-image backend must be a valid HTTPS address.");
        return new Uri(backend.AbsoluteUri.TrimEnd('/') + "/accounts/profile-images/" + Uri.EscapeDataString(userId));
    }

    internal static void ValidateProfileUserId([NotNull] string? userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (userId.Length > 128 || userId.Any(c => ".#$[]/\\".Contains(c) || char.IsControl(c)))
            throw new ArgumentException("The profile user ID is invalid.", nameof(userId));
    }

    private static async Task DownloadAsync(HttpClient client, HttpRequestMessage request, string savePath)
    {
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        string destination = Path.GetFullPath(savePath);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".download";
        bool created = false;
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true))
            {
                created = true;
                await response.Content.CopyToAsync(file);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (created && File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}

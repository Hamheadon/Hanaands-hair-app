using System.Net;
using System.Text;
using HauseOfH.Service;

string directory = Path.Combine(Path.GetTempPath(), "hairapp-images-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    string path = Path.Combine(directory, "profiles", "customer.png");
    using var authenticated = new HttpClient(new Handler(request =>
    {
        Check(request.RequestUri!.AbsoluteUri ==
            "https://backend.example.test/accounts/profile-images/customer",
            "Profile downloads must use the authenticated backend endpoint");
        Check(request.Headers.Authorization?.Scheme == "Bearer" &&
            request.Headers.Authorization.Parameter == "test-token", "Missing Firebase authentication");
        Check(request.Headers.GetValues("X-User-Id").Single() == "customer", "Missing requester identity");
        return Image("complete-image");
    }));
    await ImageDownloader.DownloadProfileAsync(authenticated, "https://backend.example.test", "customer", "customer", "test-token", path);
    Check(await File.ReadAllTextAsync(path) == "complete-image", "The downloaded profile was not saved");

    using var forbidden = new HttpClient(new Handler(_ => new(HttpStatusCode.Forbidden)));
    await ExpectFailure(() => ImageDownloader.DownloadProfileAsync(
        forbidden, "https://backend.example.test", "customer", "customer", "test-token", path));
    Check(await File.ReadAllTextAsync(path) == "complete-image", "Failed refresh removed the cached image");

    using var interrupted = new HttpClient(new Handler(_ =>
        new(HttpStatusCode.OK) { Content = new InterruptedContent() }));
    await ExpectFailure(() => ImageDownloader.DownloadAsync(interrupted, "https://example.test/image", path));
    Check(await File.ReadAllTextAsync(path) == "complete-image", "Partial response corrupted the cached image");
    Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.download").Any(),
        "Failed downloads left incomplete files");

    string missingPath = Path.Combine(directory, "missing.png");
    using var missing = new HttpClient(new Handler(_ => new(HttpStatusCode.NotFound)));
    await ExpectFailure(() => ImageDownloader.DownloadProfileAsync(
        missing, "https://backend.example.test", "customer", "customer", "test-token", missingPath));
    Check(!File.Exists(missingPath), "A missing profile created a success-shaped empty file");

    using var publicImage = new HttpClient(new Handler(request =>
    {
        Check(request.Headers.Authorization is null, "Public image requests leaked a Firebase credential");
        return Image("replacement-image");
    }));
    await ImageDownloader.DownloadAsync(publicImage, "https://example.test/image", path);
    Check(await File.ReadAllTextAsync(path) == "replacement-image", "Successful refresh did not replace the image");

    int calls = 0;
    using var invalidIdentity = new HttpClient(new Handler(_ =>
    {
        calls++;
        return Image("unexpected");
    }));
    try
    {
        await ImageDownloader.DownloadProfileAsync(
            invalidIdentity, "https://backend.example.test", "customer", "../other", "test-token", path);
        throw new InvalidOperationException("An invalid profile ID was accepted");
    }
    catch (ArgumentException) { }
    Check(calls == 0, "Invalid profile IDs reached Firebase");

    await Task.WhenAll(
        ImageDownloader.DownloadAsync(publicImage, "https://example.test/image", path),
        ImageDownloader.DownloadProfileAsync(authenticated, "https://backend.example.test", "customer", "customer", "test-token", path));
    string concurrentResult = await File.ReadAllTextAsync(path);
    Check(concurrentResult is "replacement-image" or "complete-image",
        "Concurrent downloads produced a partial image");
    Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.download").Any(),
        "Concurrent downloads left temporary files");

    using var upload = new HttpClient(new Handler(request =>
    {
        Check(request.Method == HttpMethod.Put, "Profile uploads must use PUT");
        Check(request.RequestUri!.AbsoluteUri == "https://backend.example.test/accounts/profile-images/customer",
            "Profile upload targeted the wrong endpoint");
        Check(request.Headers.Authorization?.Parameter == "test-token" &&
            request.Headers.GetValues("X-User-Id").Single() == "customer", "Upload identity missing");
        return new(HttpStatusCode.NoContent);
    }));
    await ImageDownloader.UploadProfileAsync(upload, "https://backend.example.test", "customer", "test-token",
        new MemoryStream(Encoding.UTF8.GetBytes("image")));
    try
    {
        await ImageDownloader.DownloadProfileAsync(invalidIdentity, "http://backend.example.test",
            "customer", "customer", "test-token", path);
        throw new InvalidOperationException("An insecure backend URL was accepted");
    }
    catch (InvalidOperationException ex) when (ex.Message.Contains("valid HTTPS")) { }
    Check(calls == 0, "Insecure backend URL received a credential");

    string firstSelection = await SelectedImageCache.CopyAsync(
        new MemoryStream(Encoding.UTF8.GetBytes("long original image")), directory, "photo.png");
    string secondSelection = await SelectedImageCache.CopyAsync(
        new MemoryStream(Encoding.UTF8.GetBytes("new")), directory, "photo.png");
    Check(firstSelection != secondSelection && await File.ReadAllTextAsync(secondSelection) == "new",
        "Selecting a same-named image corrupted or reused an existing cache file");
    try
    {
        await SelectedImageCache.CopyAsync(new InterruptedStream(), directory, "photo.png");
        throw new InvalidOperationException("An interrupted selection was reported as successful");
    }
    catch (IOException) { }
    Check(Directory.EnumerateFiles(directory, "selected-image-*").Count() == 2,
        "An interrupted image selection left a partial cache file");
    Console.WriteLine("Image download regressions passed");
}
finally
{
    Directory.Delete(directory, recursive: true);
}

static HttpResponseMessage Image(string text) => new(HttpStatusCode.OK)
{
    Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text))
};

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static async Task ExpectFailure(Func<Task> action)
{
    try { await action(); }
    catch (HttpRequestException) { return; }
    catch (IOException) { return; }
    throw new InvalidOperationException("The failed download was reported as successful");
}

sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(respond(request));
}

sealed class InterruptedContent : HttpContent
{
    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes("partial"));
        throw new IOException("Simulated interrupted image response");
    }

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

sealed class InterruptedStream : MemoryStream
{
    public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) =>
        WriteThenFailAsync(destination, cancellationToken);

    private static async Task WriteThenFailAsync(Stream destination, CancellationToken cancellationToken)
    {
        await destination.WriteAsync(Encoding.UTF8.GetBytes("partial"), cancellationToken);
        throw new IOException("Simulated interrupted selection");
    }
}

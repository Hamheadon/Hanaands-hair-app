using HauseOfH.Model;

FileSystem.CacheDirectory = Path.Combine(Path.GetTempPath(), $"hairdo-image-test-{Guid.NewGuid():N}");
try
{
    var hairDo = new HairDo();
    MediaPicker.Result = new FileResult("photo.jpg", [1, 2, 3, 4]);
    string first = (await hairDo.selectPhoto())!;
    MediaPicker.Result = new FileResult("photo.jpg", [5, 6]);
    string second = (await hairDo.selectPhoto())!;
    Check(first != second && File.ReadAllBytes(first).SequenceEqual(new byte[] { 1, 2, 3, 4 }) &&
        File.ReadAllBytes(second).SequenceEqual(new byte[] { 5, 6 }), "Copies collided or retained stale bytes");

    MediaPicker.Result = null;
    Check(await hairDo.selectPhoto() == null && hairDo.localMediaPath == second,
        "Cancelling selection changed the previous image");
    Check(await hairDo.TakePhoto() == null && hairDo.localMediaPath == second,
        "Cancelling capture changed the previous image");
    MediaPicker.Default.IsCaptureSupported = false;
    Check(await hairDo.TakePhoto() == null && hairDo.localMediaPath == second && Shell.Current.Alerts == 1,
        "Unsupported capture changed the previous image or failed to report the problem");
    Console.WriteLine("Hairdo image selection regressions passed");
}
finally
{
    if (Directory.Exists(FileSystem.CacheDirectory))
        Directory.Delete(FileSystem.CacheDirectory, recursive: true);
}

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

public static class FileSystem { public static string CacheDirectory { get; set; } = ""; }
public class FileResult(string fileName, byte[] bytes)
{
    public string FileName { get; } = fileName;
    public Task<Stream> OpenReadAsync() => Task.FromResult<Stream>(new MemoryStream(bytes));
}
public class MediaPicker
{
    public static MediaPicker Default { get; } = new();
    public static FileResult? Result { get; set; }
    public bool IsCaptureSupported { get; set; } = true;
    public static Task<FileResult?> PickPhotoAsync() => Task.FromResult(Result);
    public static Task<FileResult?> CapturePhotoAsync() => Task.FromResult(Result);
}
public class Shell
{
    public static Shell Current { get; } = new();
    public int Alerts { get; private set; }
    public Task DisplayAlert(string title, string message, string cancel)
    {
        Alerts++;
        return Task.CompletedTask;
    }
}

using System;
using HauseOfH.Service;

namespace HauseOfH.Model;

public class HairDo
{
    public string ID { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }
    public long Duration { get; set; } // Duration in minutes
     
     public string Category { get; set; }
    public float Price { get; set; }
    public string localMediaPath;

    
    public async Task sendMedia(bool isPhoto, FileResult file)
    {
        using Stream sourceStream = await file.OpenReadAsync();
        localMediaPath = await SelectedImageCache.CopyAsync(sourceStream, FileSystem.CacheDirectory, file.FileName);
    }

    public async Task<string?> selectPhoto()
    {

        var result = await MediaPicker.PickPhotoAsync();
        if (result == null)
            return null;
        await sendMedia(true, result);
        return localMediaPath;

    }
    public async Task<string?> TakePhoto()
    {
        if (MediaPicker.Default.IsCaptureSupported)
        {
            var photo = await MediaPicker.CapturePhotoAsync();
            if (photo == null)
                return null;
            await sendMedia(true, photo);
        }
        else
        {
            await Shell.Current.DisplayAlert("Error", "Camera not supported", "OK");
            return null;
        }
        return localMediaPath;
    }

}

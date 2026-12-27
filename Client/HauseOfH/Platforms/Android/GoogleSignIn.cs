using Android.OS;
using AndroidX.Core.Content;
using AndroidX.Credentials;
using Google.Android.Libraries.Identity.GoogleId;

namespace HauseOfH.Platforms.Android;

internal static class GoogleSignIn
{
    private const string WebClientId = "571629681586-hls48iac5pncmsf5uvhtp6u6gan59t2h.apps.googleusercontent.com";

    public static async Task<string?> GetIdTokenAsync()
    {
        var activity = Platform.CurrentActivity ?? throw new InvalidOperationException("No Android activity is available.");
        var option = new GetSignInWithGoogleOption.Builder(WebClientId).Build();
        var request = new GetCredentialRequest.Builder().AddCredentialOption(option).Build();
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationSignal();
        var callback = new CredentialCallback(result);
        var executor = ContextCompat.GetMainExecutor(activity)
            ?? throw new InvalidOperationException("The Android main executor is unavailable.");
        CredentialManager.Create(activity).GetCredentialAsync(activity, request, cancellation,
            executor, callback);
        try { return await result.Task; }
        finally { GC.KeepAlive(callback); }
    }

    private sealed class CredentialCallback(TaskCompletionSource<string?> result) : Java.Lang.Object, ICredentialManagerCallback
    {
        public void OnResult(Java.Lang.Object? value)
        {
            try
            {
                if (value is not GetCredentialResponse response || response.Credential is not CustomCredential credential ||
                    credential.Type != GoogleIdTokenCredential.TypeGoogleIdTokenCredential)
                    throw new InvalidOperationException("Google returned an unexpected credential.");
                result.TrySetResult(GoogleIdTokenCredential.CreateFrom(credential.Data).IdToken);
            }
            catch (Exception ex) { result.TrySetException(ex); }
        }

        public void OnError(Java.Lang.Object? error)
        {
            if (error?.Class?.Name == "androidx.credentials.exceptions.GetCredentialCancellationException")
                result.TrySetResult(null);
            else
                result.TrySetException(new InvalidOperationException("Google sign in could not be completed."));
        }
    }
}

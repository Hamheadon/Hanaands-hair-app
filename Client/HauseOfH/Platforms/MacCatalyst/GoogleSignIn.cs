using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;

namespace HauseOfH.Platforms.MacCatalyst;

internal static class GoogleSignIn
{
    public static async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        await using var config = await FileSystem.OpenAppPackageFileAsync("GoogleDesktopOAuth.json");
        using var flow = new PkceGoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecretsStream = config,
            Scopes = new[] { "openid", "email", "profile" },
            Prompt = "select_account"
        });
        var auth = new AuthorizationCodeInstalledApp(flow, new VerifiedCodeReceiver(new MacCodeReceiver()));
        try
        {
            var credential = await Task.Run(() => auth.AuthorizeAsync("sign-in", cancellationToken), cancellationToken);
            return credential.Token.AccessToken
                ?? throw new InvalidOperationException("Google did not return an access token.");
        }
        catch (TokenResponseException ex) when (ex.Error?.Error == "access_denied")
        {
            return null;
        }
    }

    private sealed class MacCodeReceiver : LocalServerCodeReceiver
    {
        public MacCodeReceiver() : base(
            "<html><body>You can return to the app now.</body></html>",
            CallbackUriChooserStrategy.ForceLoopbackIp)
        {
        }

        protected override bool OpenBrowser(string url) =>
            MainThread.InvokeOnMainThreadAsync(() => Launcher.Default.OpenAsync(new Uri(url)))
                .GetAwaiter().GetResult();
    }
}

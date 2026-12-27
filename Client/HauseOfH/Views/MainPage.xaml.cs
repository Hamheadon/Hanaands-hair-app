using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HauseOfH.Model;
using HauseOfH.Service;

namespace HauseOfH.Views;

public partial class MainPage : ContentPage
{
    private readonly CloudService cloudService;
    private bool isSignIn = true;
    private bool isAuthenticating;
#if MACCATALYST
    private CancellationTokenSource? googleSignInCancellation;
#endif
    public static MainPage? CurrentInstance { get; private set; }

    public MainPage(CloudService cloudService, INotificationsService notificationsService, WebSocketService socketService)
    {
        this.cloudService = cloudService;
        CurrentInstance = this;
        InitializeComponent();
#if !IOS
        AppleSignIn_btn.IsVisible = false;
#endif
    }

    private void OnSignUpButtonClicked(object sender, EventArgs e)
    {
        isSignIn = !isSignIn;
        confirm_password.IsVisible = !isSignIn;
        confirm_password.Text = string.Empty;
        sign_in_label.Text = isSignIn ? "Sign In" : "Sign Up";
        send_form_btn.Text = isSignIn ? "Sign In" : "Create account";
        sign_up_btn.Text = isSignIn ? "Don't have an account? Sign Up" : "Have an Account? Sign In";
    }

    public async void SubmitAuthForm(object sender, EventArgs e)
    {
        string email = email_entry.Text?.Trim() ?? string.Empty;
        string secret = password.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(secret))
        {
            await DisplayAlertAsync("Sign in", "Enter your email and password.", "OK");
            return;
        }

        if (!isSignIn && secret != confirm_password.Text)
        {
            await DisplayAlertAsync("Sign up", "Passwords do not match.", "OK");
            return;
        }
        await RunSignInAsync(() => FirebaseService.SignInAndSetInstance(
            isSignIn ? "email_sign_in" : "email",
            creds: new Dictionary<string, object> { ["email"] = email, ["password"] = secret }), isSignUp: !isSignIn);
    }

    private void Password_Completed(object sender, EventArgs e)
    {
        if (isSignIn)
            SubmitAuthForm(sender, e);
        else
            confirm_password.Focus();
    }

    private async void InitiateOauth2SignUp(object sender, EventArgs e)
    {
#if IOS
        await RunSignInAsync(async () =>
        {
            var (clientId, redirect) = ExtraFuncs.getClientId();
            string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            string state = Base64Url(RandomNumberGenerator.GetBytes(32));
            string url = "https://accounts.google.com/o/oauth2/v2/auth" +
                $"?client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirect)}" +
                $"&response_type=code&code_challenge={challenge}&code_challenge_method=S256" +
                $"&scope={Uri.EscapeDataString("openid email profile")}&state={state}";
            WebAuthenticatorResult result;
            Debug.WriteLine("Google sign-in: opening iOS authorization session.");
            try { result = await WebAuthenticator.Default.AuthenticateAsync(new Uri(url), new Uri(redirect)); }
            catch (OperationCanceledException) { return false; }
            if (!result.Properties.TryGetValue("state", out string? returnedState) || returnedState != state)
            {
                Debug.WriteLine("Google sign-in: iOS callback state was missing or did not match.");
                throw new InvalidOperationException("The Google sign-in response could not be verified.");
            }
            if (!result.Properties.TryGetValue("code", out string? code) || string.IsNullOrWhiteSpace(code))
            {
                Debug.WriteLine(result.Properties.ContainsKey("error")
                    ? "Google sign-in: Google returned an authorization error."
                    : "Google sign-in: iOS callback did not contain an authorization code.");
                throw new InvalidOperationException("Google did not authorize sign-in.");
            }
            using var client = new HttpClient();
            using var payload = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId, ["redirect_uri"] = redirect, ["code"] = code,
                ["grant_type"] = "authorization_code", ["code_verifier"] = verifier
            });
            Debug.WriteLine("Google sign-in: exchanging iOS authorization code.");
            using var response = await client.PostAsync("https://oauth2.googleapis.com/token", payload);
            response.EnsureSuccessStatusCode();
            using JsonDocument data = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            string? accessToken = data.RootElement.GetProperty("access_token").GetString();
            if (string.IsNullOrEmpty(accessToken))
                throw new InvalidOperationException("Google did not return an access token.");
            return await FirebaseService.SignInAndSetInstance("google", new Token { access_token = accessToken });
        }, isGoogleSignIn: true);
#elif ANDROID
        await RunSignInAsync(async () =>
        {
            string? idToken = await Platforms.Android.GoogleSignIn.GetIdTokenAsync();
            return !string.IsNullOrEmpty(idToken) &&
                await FirebaseService.SignInAndSetInstance("google", new Token { id_token = idToken });
        }, isGoogleSignIn: true);
#elif MACCATALYST
        await RunSignInAsync(async () =>
        {
            using var cancellation = new CancellationTokenSource();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token, timeout.Token);
            googleSignInCancellation = cancellation;
            cancel_google_sign_in.IsVisible = true;
            try
            {
                string? accessToken = await Platforms.MacCatalyst.GoogleSignIn.GetAccessTokenAsync(linked.Token);
                return !string.IsNullOrEmpty(accessToken) &&
                    await FirebaseService.SignInAndSetInstance("google", new Token { access_token = accessToken });
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return false;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                throw new TimeoutException("Google sign in timed out.");
            }
            catch (FileNotFoundException)
            {
                await DisplayAlertAsync("Google sign in", "Google sign in has not been configured for this app.", "OK");
                return false;
            }
            finally
            {
                cancel_google_sign_in.IsVisible = false;
                googleSignInCancellation = null;
            }
        }, isGoogleSignIn: true);
#else
        await DisplayAlertAsync("Google sign in", "Google sign in is not yet available on this platform. Please use email and password.", "OK");
#endif
    }

    private void CancelGoogleSignIn(object sender, EventArgs e)
    {
#if MACCATALYST
        googleSignInCancellation?.Cancel();
#endif
    }

    private async void HandleAuthorizationAppleIDButtonPress(object sender, EventArgs e)
    {
#if IOS13_0_OR_GREATER
        await RunSignInAsync(async () =>
        {
            WebAuthenticatorResult result;
            try { result = await AppleSignInAuthenticator.AuthenticateAsync(); }
            catch (OperationCanceledException) { return false; }
            string? identityToken = result?.IdToken;
            if (string.IsNullOrEmpty(identityToken))
                throw new InvalidOperationException("Apple did not return an identity token.");
            return await FirebaseService.SignInAndSetInstance("apple", new Token { id_token = identityToken });
        });
#endif
    }

    private async Task RunSignInAsync(Func<Task<bool>> signIn, bool isSignUp = false, bool isGoogleSignIn = false)
    {
        if (isAuthenticating)
            return;
        if (cloudService.authToken?.Type == TokenType.Improvised && cloudService.messagesToBeSent.Count > 0)
        {
            await DisplayAlertAsync("Temporary chat", "Send your pending messages before switching accounts.", "OK");
            return;
        }
        isAuthenticating = true;
        var elapsed = Stopwatch.StartNew();
        topLayout.IsEnabled = false;
        SignInProgressText.Text = isSignUp ? "Creating your account..." : "Signing in...";
        SignInProgress.IsVisible = true;
        FirebaseService? previousService = FirebaseService.instance;
        Token? previousToken = cloudService.authToken;
        User? previousUser = cloudService.currentUser;
        bool wasLoggedIn = cloudService.loggedIn;
        string? previousAdminUid = cloudService.verifiedAdminUid;
        string stage = "provider authentication";
        try
        {
            if (!await signIn())
            {
                FirebaseService.instance = previousService;
                return;
            }
            FirebaseService service = FirebaseService.getInstance();
            string? uid = service.user_id ?? service.fb_user?.Uid;
            if (string.IsNullOrEmpty(uid))
                throw new InvalidOperationException("The provider did not return a user ID.");
            stage = "guest chat transfer setup";
            await cloudService.QueueGuestTransferAsync(uid);
            cloudService.authToken = service.personal_fb_token;
            cloudService.currentUser = new User { Uid = uid };
            cloudService.loggedIn = false;
            stage = "account setup";
            await cloudService.doPostAuthentication();
            password.Text = string.Empty;
            confirm_password.Text = string.Empty;
            stage = "post-sign-in navigation";
            if (cloudService.loggedIn)
                await Navigation.PopToRootAsync();
        }
        catch (Exception ex)
        {
            FirebaseService.instance = previousService;
            cloudService.authToken = previousToken;
            cloudService.currentUser = previousUser;
            cloudService.loggedIn = wasLoggedIn;
            cloudService.verifiedAdminUid = previousAdminUid;
            Debug.WriteLine($"Sign in failed during {stage}: {ex.GetType().Name}");
            if (ex is HttpRequestException { StatusCode: { } statusCode })
                Debug.WriteLine($"Sign in HTTP status: {(int)statusCode}");
            if (isGoogleSignIn)
            {
                string message = ex switch
                {
                    TimeoutException => "Google sign in timed out. Please try again.",
                    HttpRequestException { StatusCode: null } => "Couldn't reach the sign-in service. Check your connection and try again.",
                    _ when stage == "provider authentication" => "Google sign in couldn't be completed. Try again or use another sign-in method.",
                    _ => "Google verified your account, but the app couldn't finish signing in. Please try again."
                };
                await DisplayAlertAsync("Google sign in", message, "OK");
                return;
            }
            await DisplayAlertAsync("Sign in", ex is TimeoutException
                ? "Sign in timed out. Please try again."
                : "Unable to complete sign in. Please check your connection and try again.", "OK");
        }
        finally
        {
            Debug.WriteLine($"Session timing: interactive sign-in flow {elapsed.ElapsedMilliseconds} ms");
            isAuthenticating = false;
            topLayout.IsEnabled = true;
            SignInProgress.IsVisible = false;
        }
    }

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private async void ContentPage_NavigatedTo(object sender, NavigatedToEventArgs e)
    {
        if (cloudService.loggedIn && cloudService.authToken?.Type != TokenType.Improvised)
            await Navigation.PopToRootAsync();
    }

    private async void ForgotPassword_Clicked(object sender, EventArgs e)
    {
        string? email = await DisplayPromptAsync("Reset password", "Enter your email to receive a reset link.", "Send", "Cancel",
            keyboard: Keyboard.Email, initialValue: email_entry.Text);
        if (string.IsNullOrWhiteSpace(email))
            return;
        var response = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, object>>("accounts/reset_password",
            new Dictionary<string, object> { ["email"] = email.Trim() }, is_post: true);
        if (response is not null && response.ContainsKey("message"))
            await DisplayAlertAsync("Reset password", "If the account exists, a reset link has been sent.", "OK");
        else
            await DisplayAlertAsync("Reset password", "Unable to send a reset link. Please try again.", "OK");
    }
}

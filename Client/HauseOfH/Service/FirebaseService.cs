using Firebase.Auth;
using Firebase.Auth.Providers;
using Firebase.Auth.Requests;
using Firebase.Database;
using Firebase.Database.Query;
using HauseOfH.ViewModel;
using System.Diagnostics;
using Firebase.Storage;
using Firebase.Database.Streaming;
using System.Text.Json;
using System.Text;
using System.Net.Http.Headers;
using System.Configuration;

namespace HauseOfH.Service;


public class FirebaseService
{
    private const string StorageBucket = "hair-app-464511.firebasestorage.app";
    private static readonly HttpClient ImageHttp = new(new HttpClientHandler { AllowAutoRedirect = false });
    public static FirebaseService instance;

    public static FirebaseAuthConfig authConfig = new FirebaseAuthConfig()
    {
        ApiKey = "AIzaSyD7V1x3xy0R5CHe08W8oZyK7UomTWV5ODg",
        AuthDomain = "hair-app-464511.firebaseapp.com",
        Providers = new FirebaseAuthProvider[]
        {
            // Add and configure individual providers
            new GoogleProvider().AddScopes("email"),
            new EmailProvider(),
            new AppleProvider(),
            // ...
        },

    };


    public object userObserver;

    public static void CreateInstance(Model.Token fb_token)
    {
        if (instance == null)
        {
            instance = new FirebaseService(fb_token);
        }
        else
        {
            instance.personal_fb_token = fb_token;
        }
    }


    public static FirebaseService getInstance(bool create_instance = false)
    {
        if (instance == null)
        {
            if (create_instance)
            {
                CreateInstance(new Model.Token());
            }
            else
            {
                throw new Exception("FirebaseService instance not created. Call CreateInstance() first.");
            }
        }
        return instance;
    }


    public static FirebaseClient instance_db()
    {
        return getInstance().db_client;
    }

    public FirebaseAuthClient auth_client;
    public FirebaseClient db_client;
    public FirebaseStorage storage;

    public Model.Token personal_fb_token;
    public User fb_user;

    public string? user_id; // for apple sign in


    public FirebaseService(Model.Token fb_token)
    {
        personal_fb_token = fb_token;
        auth_client = new FirebaseAuthClient(authConfig);
        db_client = new FirebaseClient("https://hair-app-464511-default-rtdb.europe-west1.firebasedatabase.app",
            new FirebaseOptions
            {
                AuthTokenAsyncFactory = () => getDbToken(),

            }
            );

        storage = new FirebaseStorage(
            StorageBucket,
             new FirebaseStorageOptions
             {
                 AuthTokenAsyncFactory = () => getDbToken(),
                 ThrowOnCancel = true,
             });

    }

    public async Task DownloadUserProfileImageAsync(string userId, string savePath)
    {
        string? token = await getDbToken();
        string? requesterId = personal_fb_token?.firebase_user_id ?? user_id ?? fb_user?.Uid;
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(requesterId))
            throw new InvalidOperationException("Profile images require an authenticated Firebase session.");
        await ImageDownloader.DownloadProfileAsync(ImageHttp, await getBackendURL(), requesterId, userId, token, savePath);
    }

    public async Task UploadUserProfileImageAsync(string userId, Stream image)
    {
        string? token = await getDbToken();
        string? requesterId = personal_fb_token?.firebase_user_id ?? user_id ?? fb_user?.Uid;
        if (string.IsNullOrWhiteSpace(token) || requesterId != userId)
            throw new InvalidOperationException("Profile images require the owner's authenticated session.");
        await ImageDownloader.UploadProfileAsync(ImageHttp, await getBackendURL(), userId, token, image);
    }

    internal async Task TransferGuestAsync(string targetUid, string guestUid, string? guestToken)
    {
        string? token = await getDbToken();
        if (string.IsNullOrEmpty(token) || personal_fb_token?.firebase_user_id != targetUid)
            throw new InvalidOperationException("Temporary chat transfer requires the destination session.");
        if (!Uri.TryCreate(await getBackendURL(), UriKind.Absolute, out var backend) ||
            backend.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(backend.UserInfo))
            throw new InvalidOperationException("Temporary chat transfer requires an HTTPS backend.");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(backend, "/accounts/guest-transfer"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-User-Id", targetUid);
        request.Content = new StringContent(JsonSerializer.Serialize(new { guest_uid = guestUid, guest_token = guestToken }),
            Encoding.UTF8, "application/json");
        using var response = await ImageHttp.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (!result.RootElement.TryGetProperty("transferred", out var transferred) ||
            transferred.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("The server did not confirm temporary chat transfer.");
    }

    public static async Task<string> getBackendURL()
    {
        if (instance is null)
            CreateInstance(new Model.Token());
        return await getInstance().db_client.Child("server_data/backend_url").OnceSingleAsync<string>();
    }

    public static async Task<string> getStripeBackendURL()
    {
        return await getInstance().db_client.Child("server_data/stripe_backend_url").OnceSingleAsync<string>();
    }

    public async Task<string?> getDbToken()
    {
        if (personal_fb_token is null || string.IsNullOrEmpty(personal_fb_token.db_token))
            return null;
        if (!await personal_fb_token.refresh())
            throw new InvalidOperationException("The Firebase session has expired. Please sign in again.");
        return personal_fb_token.db_token;
    }

    public async Task createUserInDB(Model.User user)
    {
        string uid = user_id ?? fb_user.Uid;
        user.Uid = uid;
        if (user.Username is null)
        {
            user.Username = fb_user.Info.DisplayName;
        }
        await db_client.Child("users/" + uid).PutAsync(user);
    }

    public async Task<List<T>>? fetchListData<T>(string path)
    {

        var dataString = await db_client.Child(path).OnceAsJsonAsync();
        // users.Count;
        List<T>? data = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, T>>(dataString).Values.ToList();
        return data;
    }

    public static async Task<bool> SignInAndSetInstance(string provider = "google", Model.Token firebase_token = null, Dictionary<string, object> creds = null)
    {
        FirebaseService service = new FirebaseService(firebase_token);
        bool result = await service.SignInUser(provider, firebase_token, creds);
        if (result)
            instance = service;
        return result;
    }

    public static async Task<T?> DoAutoHTTPRequest<T>(string endpoint, Dictionary<string, object> request_data = null, Dictionary<string, object> headers = null,
        bool is_post = false, bool use_primary_backend = true, bool authenticate_user = false, bool suppress_errors = false)
    {
        if (instance is null)
        {
            CreateInstance(new Model.Token());
        }

        string url;
        if (use_primary_backend)
        {
            url = await getBackendURL();
        }
        else
        {
            url = await getInstance().db_client.Child("server_data/stripe_backend_url").OnceSingleAsync<string>();
        }
        if (url is null)
        {
            Debug.WriteLine("No backend URL found, cannot perform HTTP request.");
            return default;
        }
        if (!url.EndsWith("/"))
        {
            url += "/";
        }
        url += endpoint;
        HttpClient httpClient = new HttpClient();
        if (headers is not null)
        {
            foreach (var header in headers)
            {
                httpClient.DefaultRequestHeaders.Add(header.Key, header.Value.ToString());
            }
        }
        string uid = getInstance().user_id ?? getInstance().fb_user?.Uid;
        if (authenticate_user && uid is not null)
            httpClient.DefaultRequestHeaders.Add("X-User-Id", uid);
        string db_token = authenticate_user ? await getInstance().getDbToken() : getInstance().personal_fb_token?.db_token;
        if (authenticate_user && string.IsNullOrWhiteSpace(db_token))
        {
            Debug.WriteLine("No db_token found, cannot authenticate user.");
            return default;
        }
        if (authenticate_user && !httpClient.DefaultRequestHeaders.Contains("X-Authorization"))
            httpClient.DefaultRequestHeaders.Add("X-Authorization", $"Bearer {db_token}");

        try
        {
            HttpResponseMessage response;
            if (is_post)
            {
                httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                var content = new StringContent(JsonSerializer.Serialize(request_data), Encoding.UTF8, "application/json");
                response = await httpClient.PostAsync(url, content);
            }
            else
            {
                response = await httpClient.GetAsync(url);
            }

            string response_string = await response.Content.ReadAsStringAsync();
            return JsonSerializer.Deserialize<T>(response_string);
        }
        catch (HttpRequestException httpEx)
        {
            Debug.WriteLine($"HTTP Request error: {httpEx.Message}");
            if (!suppress_errors)
            {
                await Shell.Current.DisplayAlert("Error", "Cannot connect to the server, please try again later.", "OK");
            }
            return default;
        }

        catch (Exception ex)
        {
            Debug.WriteLine($"Error during HTTP request: {ex.Message}");
            return default;
        }
    }

    public static async Task<string> GetTransactionReportAsync(DateOnly start, DateOnly end)
    {
        string? uid = getInstance().user_id ?? getInstance().fb_user?.Uid;
        string? dbToken = await getInstance().getDbToken();
        if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(dbToken))
            throw new InvalidOperationException("An authenticated owner session is required.");
        string backend = (await getBackendURL()).TrimEnd('/');
        string url = $"{backend}/reports/transactions?start={Uri.EscapeDataString(start.ToString("yyyy-MM-dd"))}" +
            $"&end={Uri.EscapeDataString(end.ToString("yyyy-MM-dd"))}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-User-Id", uid);
        request.Headers.Add("X-Authorization", $"Bearer {dbToken}");
        using var client = new HttpClient();
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    public async Task<bool> SignInUser(string provider = "google", Model.Token firebase_token = null, Dictionary<string, object> creds = null, bool isImprovised = false,
    bool supress_errors = false)
    {
        try
        {
            if (provider != "apple")
            {
                if (firebase_token is null)
                {
                    firebase_token = new Model.Token();
                }
                if (creds is not null)
                {
                    firebase_token.email = (string)creds["email"];
                    firebase_token.password = (string)creds["password"];
                }
                UserCredential userCredential = null;
                if (provider == "google")
                {


                    AuthCredential base_creds = !string.IsNullOrEmpty(firebase_token.id_token)
                        ? GoogleProvider.GetCredential(firebase_token.id_token, OAuthCredentialTokenType.IdToken)
                        : GoogleProvider.GetCredential(firebase_token.access_token, OAuthCredentialTokenType.AccessToken);
                    firebase_token.Type = Model.TokenType.Google;
                    Debug.WriteLine("PASSED BASE " + base_creds.ProviderType);
                    userCredential = await auth_client.SignInWithCredentialAsync(base_creds);


                }
                else if (provider == "email_sign_in")
                {
                    firebase_token.Type = isImprovised ? Model.TokenType.Improvised : Model.TokenType.Email;
                    Debug.WriteLine("Signing in with email");
                    userCredential = await auth_client.SignInWithEmailAndPasswordAsync(firebase_token.email, firebase_token.password);
                    Debug.WriteLine("Signed in with email");
                }
                else if (provider == "email")
                {
                    Debug.WriteLine("Signing up with email");
                    firebase_token.Type = isImprovised ? Model.TokenType.Improvised : Model.TokenType.Email;
                    userCredential = await auth_client.CreateUserWithEmailAndPasswordAsync(firebase_token.email, firebase_token.password);
                    Debug.WriteLine("Signed up with email");


                }
                else
                {
                    Debug.WriteLine("Unknown provider: " + provider);
                    return false;
                }


                personal_fb_token = firebase_token;
                fb_user = userCredential.User;
                firebase_token.db_token = userCredential.User.Credential.IdToken;
                firebase_token.firebase_refresh_token = userCredential.User.Credential.RefreshToken;
                firebase_token.firebase_user_id = userCredential.User.Uid;
                firebase_token.firebase_expires_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3500;
                Debug.WriteLine("Firebase user signed in: " + fb_user.Uid);
                return true;
            }
            else
            {

                firebase_token.Type = Model.TokenType.Apple;
                Debug.WriteLine("Signing in with Apple");
                Dictionary<string, object>? auth_resp = await DoAutoHTTPRequest<Dictionary<string, object>>("accounts/apple/sign_in", new Dictionary<string, object>
                {
                    { "id_token", firebase_token.id_token }
                }, authenticate_user: false, is_post: true);
                if (auth_resp is null || !auth_resp.ContainsKey("db_token"))
                {
                    Debug.WriteLine("Failed to get access token from Apple sign in response.");
                    await Shell.Current.DisplayAlert("Error", "Failed to sign in with Apple. Please try again.", "OK");
                    return false;
                }
                firebase_token.db_token = firebase_token.id_token = auth_resp["db_token"]?.ToString();
                firebase_token.refresh_token = auth_resp["refresh_token"]?.ToString();
                firebase_token.firebase_refresh_token = firebase_token.refresh_token;
                firebase_token.firebase_expires_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3500;
                firebase_token.expires_in = auth_resp["expires_in"]?.ToString() ?? "3600"; // Default to 1 hour if not provided
                firebase_token.creationTime = ExtraFuncs.todaysStamp();
                personal_fb_token = firebase_token;
               user_id = auth_resp["user_id"]?.ToString();
               firebase_token.firebase_user_id = user_id;
                
                Debug.WriteLine("Signed in with Apple");
                return true;
            }
        }
        catch (Exception e)
        {
            Debug.WriteLine("Error signing in user: " + e.GetType().Name);
            if (supress_errors)
            {
                Debug.WriteLine("Suppressing errors, returning false.");
                return false;
            }
            if (e.Message.Contains("INVALID_LOGIN_CREDENTIAL"))
            {
                Debug.WriteLine("Invalid login credentials provided.");
                await Shell.Current.DisplayAlert("Error", "Invalid login credentials provided. Please try again.", "OK");
                return false;
            }
            else if (e.Message.Contains("USER_DISABLED"))
            {
                Debug.WriteLine("User account is disabled.");
                await Shell.Current.DisplayAlert("Error", "Your account has been disabled. Please contact support.", "OK");
                return false;
            }
            else if (e.Message.Contains("EMAIL_EXISTS"))
            {
                await Shell.Current.DisplayAlert("Sign up", "This email already has an account. Please sign in instead.", "OK");
                return false;
            }
            else if (e.Message.Contains("INVALID_EMAIL"))
            {
                Debug.WriteLine("Invalid email address provided.");
                await Shell.Current.DisplayAlert("Error", "Invalid email address provided.", "OK");
                return false;
            }
            else if (e.Message.Contains("WEAK_PASSWORD"))
            {
                Debug.WriteLine("Weak password provided.");
                await Shell.Current.DisplayAlert("Error", "Weak password provided. Please choose a stronger password.", "OK");
                return false;
            }

            await Shell.Current.DisplayAlert("Error", "Unable to sign in. Please check your connection and try again.", "OK");
            return false;
        }


    }


}

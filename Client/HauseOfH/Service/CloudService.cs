using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using Firebase.Database.Query;
using HauseOfH.Model;
using HauseOfH.ViewModel;
using HauseOfH.Views;

namespace HauseOfH.Service;

public class CloudService
{

    public string tokenPath => Path.Combine(FileSystem.AppDataDirectory, "token.json");
    public string userDataPath => Path.Combine(FileSystem.AppDataDirectory, "user.json");
    public string localCredsPath => Path.Combine(FileSystem.AppDataDirectory, "local_creds.json");

    public string localChatsCachePath = Path.Combine(FileSystem.AppDataDirectory, "chats_cache.json");

    public bool DataDeleted { get; set; } = false;
    public bool loggedIn { get; set; } = false;

    internal string? verifiedAdminUid { get; set; }
    public bool isAdmin => !string.IsNullOrEmpty(currentUser?.Uid)
        && currentUser.Uid == authToken?.firebase_user_id && currentUser.Uid == verifiedAdminUid;

    public Dictionary<string, Chat> chats_cache { get;  set; } = new Dictionary<string, Chat>();
    public User? currentUser { get; set; } = new User();
    public Token? authToken { get; set; } = new Token();

    public List<ChatMessage> messagesToBeSent = new List<ChatMessage>();
    public event Action<string, ChatMessage>? ChatMessageReceived;
    internal event Action<Chat>? ChatSnapshotReceived;
    private readonly INotificationsService notificationsService;

    private readonly WebSocketService socketService;


    public List<string> paths;
    public CloudService(INotificationsService notificationsService, WebSocketService socketService)
    {
        this.socketService = socketService;
        this.notificationsService = notificationsService;
        DoSharedInit();
    }

    public CloudService()
    {
        DoSharedInit();
    }

    private void DoSharedInit()
    {
        paths = new List<string>
        {
            userDataPath,
            tokenPath,
            localCredsPath,
            localChatsCachePath
        };

    }

    public async Task loadStoredData()
    {
        try
        {
            string? secureToken = await SecureStorage.Default.GetAsync(Token.SecureStorageKey);
            if (!string.IsNullOrEmpty(secureToken))
                authToken = JsonSerializer.Deserialize<Token>(secureToken) ?? throw new InvalidOperationException("The saved session is invalid.");
            foreach (string path in paths)
            {
                if (File.Exists(path))
                {
                    string jsonString = await File.ReadAllTextAsync(path);
                    switch (path)
                    {
                        case string p when p == userDataPath:
                            currentUser = JsonSerializer.Deserialize<User>(jsonString);
                            Debug.WriteLine("Loaded user data.");
                            break;
                        case string p when p == tokenPath:
                            if (string.IsNullOrEmpty(secureToken))
                                authToken = JsonSerializer.Deserialize<Token>(jsonString);
                            break;
                        case string p when p == localChatsCachePath:
                            Dictionary<string, Chat> cachedChats = JsonSerializer.Deserialize<Dictionary<string, Chat>>(jsonString);
                            if (cachedChats != null)
                            {
                                chats_cache = cachedChats;
                                Debug.WriteLine("Loaded cached chats: " + chats_cache.Count);
                            }
                            else
                            {
                                Debug.WriteLine("No cached chats found or deserialization failed.");
                            }
                            break;
                        case string p when p == localCredsPath:
                            if (!string.IsNullOrEmpty(secureToken))
                                break;
                            Dictionary<string, string>? creds = JsonSerializer.Deserialize<Dictionary<string, string>>(jsonString);
                            if (creds != null)
                            {
                                authToken.email = creds["email"];
                                authToken.password = creds["password"];
                            }
                            break;
                    }
                }
            }
        }
        catch (Exception e)
        {
            Debug.WriteLine("Error loading stored data: " + e.Message);
            throw;
        }
    }

    public async Task RefreshChats()
    {
        var session = authToken;
        string? userId = currentUser?.Uid;
        bool admin = isAdmin;
        Dictionary<string, Chat>? loaded;
        if (admin)
        {
            loaded = await FirebaseService.getInstance().db_client.Child("chats").OnceSingleAsync<Dictionary<string, Chat>>();
        }
        else
        {
            loaded = await FirebaseService.getInstance().db_client.Child("chats").OrderBy("CustomerID")
                .EqualTo(userId)
                .OnceSingleAsync<Dictionary<string, Chat>>();
        }
        if (!ReferenceEquals(authToken, session) || currentUser?.Uid != userId || isAdmin != admin)
            throw new InvalidOperationException("The account changed while loading conversations.");
        loaded ??= new Dictionary<string, Chat>();
        foreach (var item in loaded)
            item.Value.chatID = item.Key;
        chats_cache = loaded;
    }

    internal async Task<Chat> LoadAuthorizedChatAsync(string chatId)
    {
        var session = authToken;
        string? userId = currentUser?.Uid;
        if (!loggedIn || string.IsNullOrEmpty(userId))
            throw new InvalidOperationException("No authenticated chat session.");
        var database = FirebaseService.instance_db();
        Chat? chat;
        try
        {
            chat = await database.Child("chats").Child(chatId).OnceSingleAsync<Chat>();
        }
        catch (Firebase.Database.FirebaseException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            chat = null;
        }
        if (chat is null)
        {
            string? canonicalId = await database.Child("chat_redirects").Child(chatId)
                .Child("chatID").OnceSingleAsync<string>();
            if (string.IsNullOrEmpty(canonicalId))
                throw new InvalidOperationException("Conversation not found.");
            chatId = canonicalId;
            chat = await database.Child("chats").Child(chatId).OnceSingleAsync<Chat>()
                ?? throw new InvalidOperationException("Conversation not found.");
        }
        if (!loggedIn || !ReferenceEquals(session, authToken) || userId != currentUser?.Uid ||
            (!isAdmin && chat.CustomerID != userId))
            throw new InvalidOperationException("The conversation does not belong to the current account.");
        chat.chatID = chatId;
        return chat;
    }

    internal async Task<Chat?> SyncPushedChatAsync(string chatId)
    {
        var session = authToken;
        var chat = await LoadAuthorizedChatAsync(chatId);
        if (!loggedIn || !ReferenceEquals(session, authToken))
            return null;
        chats_cache[chat.chatID] = chat;
        ChatSnapshotReceived?.Invoke(chat);
        return chat;
    }

    public bool AccountDataExists()
    {
        return File.Exists(userDataPath);
    }

    private async Task RefreshAdminStatus()
    {
        string? uid = currentUser?.Uid;
        verifiedAdminUid = null;
        if (string.IsNullOrEmpty(uid) || uid != authToken?.firebase_user_id)
            throw new InvalidOperationException("Cannot verify a role without a matching authenticated user.");
        if (authToken.Type == TokenType.Improvised)
            return;

        var result = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, JsonElement>>(
            "accounts/role", authenticate_user: true, suppress_errors: true);
        if (currentUser?.Uid != uid || authToken?.firebase_user_id != uid)
            throw new InvalidOperationException("The account changed while verifying administrator status.");
        if (result is null || !result.TryGetValue("is_admin", out JsonElement role)
            || (role.ValueKind != JsonValueKind.True && role.ValueKind != JsonValueKind.False))
        {
            await Shell.Current.DisplayAlertAsync("Administrator status",
                "Administrator access could not be verified. Administrative features are unavailable.", "OK");
            return;
        }
        if (role.GetBoolean())
            verifiedAdminUid = uid;
    }

    public async Task doPostAuthentication()
    {
        try
        {
            string authenticatedUid = currentUser.Uid;
            User cloudUser = await fetchUserInCloud();
            if (cloudUser != null)
            {
                Debug.WriteLine("User exists, updating");
                cloudUser.Uid = authenticatedUid;
                currentUser = cloudUser;
                await RefreshAdminStatus();
                await RefreshChats();

                authToken = FirebaseService.getInstance().personal_fb_token;
                await saveData();
                loggedIn = true;
                if (isAdmin)
                {
                    Debug.WriteLine("User is admin, showing refunds tab");
                    ((AppShell)Shell.Current).ShowAdminFeatures();
                }
                else
                {
                    Debug.WriteLine("User is not admin, hiding refunds tab");
                    ((AppShell)Shell.Current).HideAdminFeatures();
                }
                try
                {
                    Task<bool> transfer = RetryGuestTransferAsync();
                    Task notification = notificationsService.RefreshTokenAsync(currentUser.Uid);
                    Task socket = InitialiseSocket();
                    await Task.WhenAll(transfer, notification, socket);
                    bool transferred = transfer.Result;
                    if (transferred)
                        await RefreshChats();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to initialize notifications or chat after sign-in: {ex.GetType().Name}");
                    await Shell.Current.DisplayAlert("Sign in", "Signed in, but notifications or live chat could not be initialized.", "OK");
                }
                // await ((AppShell)Shell.Current).NavigateToHairDosTab();
                ((AppShell)Shell.Current).ShowAuthenticatedFeatures();
                Debug.WriteLine("User exists, popping modal");
            }
            else
            {
                ((AppShell)Shell.Current).HideAdminFeatures();
                await Shell.Current.Navigation.PushAsync(new NewUserPage(this));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Error in doPostAuthentication: " + ex.Message);
            throw;
        }
        // await ResetPagesAfterAuthChange();

    }

    public async Task ResetPagesAfterAuthChange()
    {
        try
        {
            // if (NestedSettingsPage.CurrentInstance != null)
            // {
            //     NestedSettingsPage.CurrentInstance.ContentPage_NavigatedTo(null, null);
            //     await NestedSettingsPage.CurrentInstance.Navigation.PopToRootAsync(false);
            // }
            
            var shell = Shell.Current;
            if (shell == null) return;

            foreach (var shellItem in shell.Items)
            {
                foreach (var shellSection in shellItem.Items)
                {
                    try
                    {
                        await shellSection.Navigation.PopToRootAsync(false);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Error popping section to root: {ex.Message}");
                    }
                }
            }
            // Reset NestedSettingsPage specifically

        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ResetPagesAfterAuthChange failed: {ex.Message}");
        }
        
    }

    public async Task saveData()
    {
        if (authToken is null || string.IsNullOrEmpty(authToken.firebase_refresh_token))
            throw new InvalidOperationException("Cannot save a session without a Firebase refresh token.");
        string jsonString = JsonSerializer.Serialize(currentUser, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(userDataPath, jsonString);
        await authToken.SaveSessionAsync();
        if (File.Exists(tokenPath)) File.Delete(tokenPath);
        if (File.Exists(localCredsPath)) File.Delete(localCredsPath);
        Debug.WriteLine("Data saved successfully.");
    }

    public async Task<User> fetchUserInCloud()
    {
        return await FirebaseService.getInstance().db_client.Child("users").Child(currentUser.Uid).OnceSingleAsync<User>();
    }

    public async Task SendPendingMessages()
    {
        List<ChatMessage> sentMessages = new List<ChatMessage>();
        foreach (ChatMessage message in messagesToBeSent)
        {
            Chat chat = new Chat()
            {
                chatID = message.chatID
            };
            await chat.SendMessage(message);
            if (message.messageID != null)
            {
                sentMessages.Add(message);
            }

        }
        foreach (ChatMessage sentMessage in sentMessages)
        {
            messagesToBeSent.Remove(sentMessage);
        }
    }


    internal async Task QueueGuestTransferAsync(string targetUid)
    {
        if (authToken is not null && authToken.Type == TokenType.Improvised)
        {
            if (string.IsNullOrEmpty(currentUser?.Uid) || currentUser.Uid != authToken.firebase_user_id)
            {
                Debug.WriteLine("Temporary account transfer could not be queued: guest session and profile do not match.");
                throw new InvalidOperationException("Temporary account has no matching user ID.");
            }
            await GuestTransferQueue.EnqueueAsync(targetUid, authToken);
        }
    }

    private async Task<bool> RetryGuestTransferAsync()
    {
        if (isAdmin || authToken?.Type == TokenType.Improvised || currentUser?.Uid is not { Length: > 0 } targetUid)
            return false;
        bool transferred = false;
        bool retryNeeded = false;
        try
        {
            foreach (var guest in await GuestTransferQueue.ReadAsync(targetUid))
            {
                if (currentUser?.Uid != targetUid || authToken?.firebase_user_id != targetUid)
                    break;
                try
                {
                    bool hasGuestToken = await guest.refresh();
                    if (currentUser?.Uid != targetUid || authToken?.firebase_user_id != targetUid)
                        break;
                    string guestUid = guest.firebase_user_id!;
                    await FirebaseService.getInstance().TransferGuestAsync(targetUid, guestUid,
                        hasGuestToken ? guest.db_token : null);
                    transferred = true;
                    await GuestTransferQueue.RemoveAsync(targetUid, guestUid);
                    SecureStorage.Default.Remove("hauseofh.guest." + guestUid);
                }
                catch (Exception ex) when (IsGuestTransferError(ex))
                {
                    Debug.WriteLine($"Temporary account transfer could not finish: {ex.GetType().Name}");
                    retryNeeded = true;
                }
            }
        }
        catch (Exception ex) when (IsGuestTransferError(ex))
        {
            Debug.WriteLine($"Temporary account transfer queue could not be read: {ex.GetType().Name}");
            retryNeeded = true;
        }
        if (retryNeeded && currentUser?.Uid == targetUid && authToken?.firebase_user_id == targetUid)
            await Shell.Current.DisplayAlertAsync("Temporary chats",
                "Some temporary chats could not be transferred. Reopen the app to retry.", "OK");
        return transferred;
    }

    private static bool IsGuestTransferError(Exception ex) =>
        ex is HttpRequestException or OperationCanceledException or InvalidOperationException or JsonException;

    public Task LogOutUser() => EndSessionAsync(deleted: false);

    internal Task FinishAccountDeletionAsync() => EndSessionAsync(deleted: true);

    private async Task EndSessionAsync(bool deleted)
    {
        Task disconnect = socketService.DisconnectAsync();
        if (!deleted)
            await Task.WhenAll(notificationsService.UnsubscribeDevice(), disconnect);
        else
        {
            if (currentUser?.Uid is { Length: > 0 } uid)
            {
                SecureStorage.Default.Remove("hauseofh.guest." + uid);
                InvalidateProfileImage(uid);
            }
            await disconnect;
        }
        socketService.MessageHandlers.Clear();
        if (deleted)
        {
            chats_cache.Clear();
            messagesToBeSent.Clear();
        }
        foreach (string path in paths)
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        FirebaseService.instance = null;
        await Token.ClearSessionAsync();
        currentUser = new User();
        authToken = new Token();
        verifiedAdminUid = null;
        loggedIn = false;
#if IOS || ANDROID
        try
        {
            await AppointmentReminders.SyncAsync([], () => !loggedIn);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to clear appointment reminders: {ex.GetType().Name}");
            await Shell.Current.DisplayAlert("Reminders", "Could not clear device appointment reminders. You can remove them from Notification Center.", "OK");
        }
#endif
        ITopLevelPage?[] topLevelPages = {
            AppointmentsPage.CurrentInstance,
            RefundsPage.CurrentInstance,
            ChatsPage.CurrentInstance
        };
        foreach (var page in topLevelPages)
        {
            if (page != null)
            {
                page.DoLogOutCleanUp();
            }
        }
        // ChatsPage.ShellInstanceInitialized = false; // Reset the shell instance state
        Debug.WriteLine("All user data deleted successfully.");
        FirebaseService.instance = null; // Clear the Firebase instance
        ((AppShell)Shell.Current).ShowUnauthenticatedFeatures();
        await CreateImprovisedAuth();
        ((AppShell)Shell.Current).HideAdminFeatures();
        Debug.WriteLine("User logged out successfully.");
        await ResetPagesAfterAuthChange();
    }

    private static string ProfileImagePath(string? userId)
    {
        ImageDownloader.ValidateProfileUserId(userId);
        return Path.Combine(FileSystem.AppDataDirectory, "profilePics", userId + ".png");
    }

    internal void InvalidateProfileImage(string userId) => File.Delete(ProfileImagePath(userId));

    public async Task<string?> FetchUserProfileImage(string? userId = null, bool forceRefresh = false)
    {
        try
        {
            userId ??= currentUser?.Uid;
            string img_path = ProfileImagePath(userId);
            if (!File.Exists(img_path) || forceRefresh)
                await FirebaseService.getInstance().DownloadUserProfileImageAsync(userId, img_path);
            return img_path;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex is HttpRequestException { StatusCode: { } status }
                ? $"Unable to load profile image: HTTP {(int)status}."
                : $"Unable to load profile image: {ex.GetType().Name}.");
            return null;
        }
    }

    public async Task CreateImprovisedAuth()
    {
        Debug.WriteLine("Creating improvised auth token");
        var guestToken = new Token
        {
            Type = TokenType.Improvised,
            email = Guid.NewGuid().ToString() + ExtraFuncs.todaysStamp() + "@improvised.auth",
            password = Guid.NewGuid().ToString() + ExtraFuncs.todaysStamp()
        };
        FirebaseService.CreateInstance(guestToken);
        FirebaseService fb_service = FirebaseService.getInstance();
        bool success = await fb_service.SignInUser("email", firebase_token: guestToken, isImprovised: true);
        if (!success)
        {
            throw new InvalidOperationException("Failed to create a temporary account.");
        }
        else
        {
            Debug.WriteLine("Improvised auth token created successfully");
            currentUser = new User
            {
                Uid = fb_service.fb_user.Uid,
                Username = "Improvised User " + ExtraFuncs.todaysStamp(),
            };
            await fb_service.createUserInDB(currentUser);
            authToken = fb_service.personal_fb_token;
            await saveData();
            await refresh_notifications(currentUser.Uid);
            Debug.WriteLine("Improvised user created in database with UID: " + currentUser.Uid);

            loggedIn = true;
            ((AppShell)Shell.Current).ShowUnauthenticatedFeatures();
            await RefreshChats();
            await InitialiseSocket();
        }
    }

    public async Task refresh_notifications(string userId)
    {
        try
        {
            await notificationsService.RefreshTokenAsync(userId);
            Debug.WriteLine("Notifications token refreshed successfully for user: " + userId);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Error refreshing notifications token: " + ex.Message);
            Debug.WriteLine(ex.StackTrace);
            await Shell.Current.DisplayAlert("Notification refresh Error", ex.StackTrace, "OK");
        }
    }

    public async Task DoAutoSignIn()
    {
        if (authToken is null || currentUser is null)
        {
            Debug.WriteLine("No auth token or user data found, cannot auto sign in");
            return;
        }
        FirebaseService.CreateInstance(authToken);

        if (authToken.Type == TokenType.Apple && string.IsNullOrEmpty(authToken.firebase_refresh_token))
            authToken.firebase_refresh_token = authToken.refresh_token;
        if (string.IsNullOrEmpty(authToken.firebase_user_id) && !string.IsNullOrEmpty(currentUser.Uid))
            authToken.firebase_user_id = currentUser.Uid;

        if (!string.IsNullOrEmpty(authToken.firebase_refresh_token))
        {
            bool result = await authToken.refresh();
            await LogOutIfAuthRefreshError(result);
            if (!result) return;
            string? uid = authToken.firebase_user_id ?? currentUser.Uid;
            if (string.IsNullOrEmpty(uid))
                throw new InvalidOperationException("The saved session has no user ID.");
            FirebaseService.getInstance().user_id = uid;
            if (currentUser.Uid != uid)
                currentUser = await FirebaseService.instance_db().Child("users").Child(uid).OnceSingleAsync<User>()
                    ?? throw new InvalidOperationException("The saved user profile could not be found.");
        }
        else if (authToken.Type == TokenType.Email || authToken.Type == TokenType.Improvised)
        {
            bool result = await FirebaseService.getInstance().SignInUser("email_sign_in", firebase_token: authToken, isImprovised: authToken.Type == TokenType.Improvised,
            supress_errors: true);
            await LogOutIfAuthRefreshError(result);
            if (!result)
            {
                Debug.WriteLine("Failed to sign in with email or improvised token");
                return;
            }
        }
        else if (authToken.Type == TokenType.Google && !string.IsNullOrEmpty(authToken.access_token))
        {
            bool result = await FirebaseService.getInstance().SignInUser(firebase_token: authToken, supress_errors: true);
            await LogOutIfAuthRefreshError(result);
            if (!result) return;
        }
        else
        {
            await LogOutIfAuthRefreshError(false);
            return;
        }
        await RefreshAdminStatus();
        if (authToken.Type != TokenType.Improvised)
        {
            ((AppShell)Shell.Current).ShowAuthenticatedFeatures();

        }else
        {
            ((AppShell)Shell.Current).ShowUnauthenticatedFeatures();
        }
        await saveData();
        await RetryGuestTransferAsync();
        await Task.WhenAll(
            notificationsService.RefreshTokenAsync(currentUser.Uid),
            InitialiseSocket(),
            RefreshChats());
        loggedIn = true;
        if (!isAdmin)
        {
            ((AppShell)Shell.Current).HideAdminFeatures();
        }
        else
        {
            ((AppShell)Shell.Current).ShowAdminFeatures();
        }
        
        await SendPendingMessages();

        Debug.WriteLine("Auto sign in completed successfully.");
    }

    public async Task LogOutIfAuthRefreshError(bool result)
    {
        if (!result)
        {
            Debug.WriteLine("Auth token refresh failed; preserving the saved session.");
            await Shell.Current.DisplayAlert("Sign in", "Your saved session could not be restored. Please sign in again.", "OK");
        }
        else
        {
            Debug.WriteLine("Auth token refreshed successfully.");
        }
    }

    public async Task InitialiseSocket()
    {
        socketService.MessageHandlers["chat_message"] = (data) =>
            {
                try
                {
                    if (!loggedIn)
                        return;
                    if (ChatSocketDelivery.Parse(data) is not { } delivery)
                    {
                        Debug.WriteLine("Ignoring invalid socket chat delivery.");
                        return;
                    }
                    var (chatId, chatMessage) = delivery;
                    if (chats_cache.TryGetValue(chatId, out Chat? chat))
                    {
                        chat.messages ??= new Dictionary<string, ChatMessage>();
                        chat.messages[chatMessage.messageID] = chatMessage;
                    }
                    ChatMessageReceived?.Invoke(chatId, chatMessage);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error handling socket chat delivery: {ex.GetType().Name}");
                }
            };
        socketService.MessageHandlers["new_appointment"] = async (data) =>
         {
             try
             {
                 Dictionary<string, object> appointment_dict;
                 if (data is string jsonString)
                 {
                     appointment_dict = JsonSerializer.Deserialize<Dictionary<string, object>>(jsonString);
                 }
                 else if (data is Dictionary<string, object> dict)
                 {
                     appointment_dict = dict;
                 }
                 else
                 {
                     Debug.WriteLine("Received data is not in expected format.");
                     return;
                 }
                 Dictionary<string, object>? dataDict = JsonSerializer.Deserialize<Dictionary<string, object>>(appointment_dict["data"].ToString());
                 string? appointment_id = dataDict["new_appointment_id"].ToString();
                 Appointment appointment = await FirebaseService.getInstance().db_client
                     .Child("Appointments").Child(appointment_id).OnceSingleAsync<Appointment>();
                 if (appointment == null)
                 {
                     Debug.WriteLine("Appointment not found in database.");
                     return;
                 }
                 if (appointment.CustomerID != currentUser.Uid)
                 {
                     Debug.WriteLine("Appointment does not belong to the current user.");
                     return;
                 }
                 Debug.WriteLine("New appointment received via socket: " + appointment_id);
                 if (AppointmentsPage.CurrentInstance != null)
                 {
                     AppointmentsPage.NewAppointmentCreated = true;
                     
                 }
                 if (NewAppointmentPage.Instance != null)
                 {
                     await NewAppointmentPage.Instance.Navigation.PopToRootAsync();
                 }
             }
             catch (Exception ex)
             {
                 Debug.WriteLine($"Error handling new appointment message: {ex.Message}");
                 Debug.WriteLine(ex.StackTrace);
             }
         };
        await socketService.RefreshConnectionAsync(currentUser.Uid);
    }
}

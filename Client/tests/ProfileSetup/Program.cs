using System.Reflection;
using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.Views;

var cloud = new CloudService { currentUser = new User { Uid = "customer" } };
var page = new NewUserPage(cloud);
var check = typeof(NewUserPage).GetMethod("CheckUsernameAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

async Task<bool> IsAvailable() => await (Task<bool>)check.Invoke(page, null)!;

FirebaseService.Result = null;
Check(await IsAvailable(), "An unused username was rejected");
FirebaseService.Result = new() { ["customer"] = new User { Uid = "customer" } };
Check(await IsAvailable(), "Retrying a partially completed profile rejected its own username");
FirebaseService.Result["other"] = new User { Uid = "other" };
Check(!await IsAvailable(), "A username belonging to another user was accepted");

cloud.loggedIn = true;
cloud.authToken = new() { Type = TokenType.Email };
cloud.currentUser.Username = "old_name";
var editor = new NewUserPage(cloud, editing: true);
var entry = (EntryStub)typeof(NewUserPage).GetField("un_entry", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
var save = typeof(NewUserPage).GetMethod("SaveProfileAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
async Task Save() => await (Task)save.Invoke(editor, null)!;

Check(entry.Text == "old_name", "Editing did not preload the current username");
entry.Text = " New_Name ";
await Save();
Check(FirebaseService.Writes == 0 && cloud.currentUser.Username == "old_name", "A duplicate name changed the profile");
FirebaseService.Result = null;
await Save();
Check(FirebaseService.Writes == 1 && FirebaseService.Query == "new_name" && cloud.currentUser.Username == "new_name",
    "The accepted username was not normalized and saved");
Check(editor.Navigation.Pops == 1 && cloud.Setups == 0, "Editing unexpectedly restarted account setup");
entry.Text = "new_name";
string imagePath = Path.GetTempFileName();
try
{
    typeof(NewUserPage).GetField("selectedImage", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, imagePath);
    await Save();
    Check(FirebaseService.Writes == 1 && FirebaseService.UploadUid == "customer" && cloud.InvalidatedUid == "customer",
        "A photo-only edit did not upload and invalidate the cache independently of the username");
}
finally
{
    File.Delete(imagePath);
}
entry.Text = "another_name";
cloud.currentUser = new User { Uid = "another_account" };
await Save();
Check(FirebaseService.Writes == 1, "The profile editor wrote after the account changed");
Console.WriteLine("Profile setup and editing regressions passed");

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

public class ContentPage
{
    public bool IsEnabled { get; set; }
    public bool IsBusy { get; set; }
    public string Title { get; set; }
    public NavigationStub Navigation { get; } = new();
    public Task DisplayAlertAsync(string title, string message, string cancel) => Task.CompletedTask;
    protected virtual void OnAppearing() { }
}

public class NavigationStub
{
    public int Pops { get; private set; }
    public Task PopAsync() { Pops++; return Task.CompletedTask; }
    public Task PopToRootAsync() => Task.CompletedTask;
}
public class EntryStub { public string Text { get; set; } = "customer"; }
public class ImageStub { public string Source { get; set; } }
public class ButtonStub { public string Text { get; set; } }

namespace Firebase.Database.Query { public class Placeholder { } }
namespace HauseOfH.Model
{
    public class User { public string Uid { get; set; } public string Username { get; set; } }
    public enum TokenType { Email, Improvised, Google, Apple }
    public class Token { public TokenType Type { get; set; } }
}
namespace HauseOfH.Service
{
    public class CloudService
    {
        public User currentUser { get; set; }
        public bool loggedIn { get; set; }
        public Token authToken { get; set; }
        public int Setups { get; private set; }
        public Task doPostAuthentication() { Setups++; return Task.CompletedTask; }
        public Task saveData() => Task.CompletedTask;
        public Task<string> FetchUserProfileImage(string uid) => Task.FromResult<string>(null);
        public string InvalidatedUid { get; private set; }
        public void InvalidateProfileImage(string uid) => InvalidatedUid = uid;
    }

    public class FirebaseService
    {
        public static Dictionary<string, User> Result;
        public static string Query;
        public static int Writes;
        public static string UploadUid;
        public DbStub db_client = new();
        public static FirebaseService getInstance() => new();
        public Task createUserInDB(User user) => Task.CompletedTask;
        public Task UploadUserProfileImageAsync(string uid, Stream stream) { UploadUid = uid; return Task.CompletedTask; }
    }

    public class DbStub
    {
        public DbStub Child(string path) => this;
        public DbStub OrderBy(string path) => this;
        public DbStub EqualTo(string value) { FirebaseService.Query = value; return this; }
        public Task<T> OnceSingleAsync<T>() => Task.FromResult((T)(object)FirebaseService.Result);
        public Task PatchAsync<T>(T value) { FirebaseService.Writes++; return Task.CompletedTask; }
    }

    public static class ExtraFuncs
    {
        public static Task<string> selectImage(object sender, EventArgs e) =>
            Task.FromResult<string>(null);
    }
}
namespace HauseOfH.Views
{
    public partial class NewUserPage
    {
        private readonly EntryStub un_entry = new();
        private readonly ImageStub newPfp = new();
        private readonly ButtonStub FinishSetupButton = new();
        private void InitializeComponent() { }
    }
}

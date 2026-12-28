using System;
using Firebase.Storage;
using HauseOfH.Model;
using HauseOfH.Service;
using Firebase.Database.Query;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Diagnostics;
using HauseOfH.Views;
using System.Text.Json;

namespace HauseOfH.ViewModel;

public partial class HairDoViewModel : BaseVM, IQueryAttributable
{
    public static Dictionary<string, string> cacheHairDoImages = new Dictionary<string, string>();

    public static string DeletedHairDoID { get; set; } = string.Empty;

    private readonly INotificationsService notificationsService;
    public HairDo hairDo { get; private set; }

    public static HairDoViewModel newHairDo;

    [ObservableProperty]
    HairDo selectedHairDo;

    [ObservableProperty]
    private string hairDoName;

    [ObservableProperty]
    public string category;

    [ObservableProperty]
    private string hairDoDescription;

    [ObservableProperty]
    public bool hairImageSelected;

    [ObservableProperty]
    public bool hairDoExists;

    [ObservableProperty]
    private float hairDoPrice;

    [ObservableProperty]
    private string hairDoImage;

    [ObservableProperty]
    public bool imageAvailable = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Duration))]
    public int durationHours;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Duration))]
    public int durationMinutes;


    public string Duration => DurationMinutes > 0 ? $"{DurationHours} h {DurationMinutes} m" : $"{DurationHours} h";

    public ICommand SelectHairDoImageCommand { get; private set; }

    public ICommand DeleteHairDoCommand => new Command(async () => await DeleteHairDo());

    public ICommand CreateHairDoCommand => new Command(async () => await CreateHairDo());

    public ICommand EditHairDoCommand => new Command(async () =>
    {
        await Shell.Current.GoToAsync(nameof(NewHairDoPage), true, new Dictionary<string, object>
        {
            { "hairDo", hairDo }
        });
    });



    public HairDoViewModel(HairDo hairDo, CloudService cloudService, bool setup_immediately = true) : base(cloudService)
    {

        this.hairDo = hairDo;
        SelectHairDoImageCommand = new AsyncRelayCommand<bool>(SelectHairDoImage);
        if (setup_immediately)
        {
            GetHairDoImage();
            DoSetUps();
        }

    }

    public HairDoViewModel(CloudService cloudService, INotificationsService notificationsService) : base(cloudService)
    {
        this.notificationsService = notificationsService;
        SelectHairDoImageCommand = new AsyncRelayCommand<bool>(SelectHairDoImage);

    }


    public new void DoSetUps()
    {
        HairDoName = hairDo.Name;
        HairDoDescription = hairDo.Description;
        Category = hairDo.Category;
        HairDoPrice = hairDo.Price;
        DurationHours = (int)(hairDo.Duration / 60);
        DurationMinutes = (int)(hairDo.Duration % 60);
        base.DoSetUps();
    }

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        try
        {
            if (query.ContainsKey("hairDo"))
            {
                HairDo? queryHairDo;
                try
                {
                    queryHairDo = JsonSerializer.Deserialize<HairDo>(query["hairDo"]?.ToString() ?? "{}");
                }
                catch (Exception ex) // This means the query was created in a notification
                {
                    queryHairDo = query["hairDo"] as HairDo;

                }
                hairDo = queryHairDo ?? new HairDo
                {
                    Name = string.Empty,
                    Description = string.Empty,
                    Price = 0
                };
                if (hairDo != null)
                {
                    if (query.ContainsKey("hairDoImage") && query["hairDoImage"] is not null && query["hairDoImage"] is string)
                    {
                        HairDoImage = query["hairDoImage"] as string;
                    }
                    else
                    {
                        GetHairDoImage();
                    }
                    DoSetUps();
                    HairDoExists = true;
                    // HairImageSelected = !string.IsNullOrWhiteSpace(HairDoImage);
                }
            }
            
            else
            {
                hairDo = new HairDo
                {
                    Name = string.Empty,
                    Description = string.Empty,
                    Price = 0
                };
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error applying query attributes: {ex.Message}");
            Debug.WriteLine($"Stack Trace: {ex.StackTrace}");
            await Shell.Current.DisplayAlert("Error", "Failed to load hairdo details.", "OK");
            HairDoExists = false;
            hairDo = new HairDo();
        }
    }

    public override void ApplyTheme(bool isDark) { }

    public async Task<string> GetHairDoImage()
    {
        string img_path = Path.Combine(FileSystem.AppDataDirectory, "HairDos/", hairDo.Name + ".png");
        FirebaseStorage firebaseStorage = FirebaseService.getInstance().storage;
        string url;
        try
        {
            url = await firebaseStorage.Child("HairDos").Child(hairDo.ID + ".png").GetDownloadUrlAsync();
            await ExtraFuncs.downloadImage(url, img_path);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error getting hairdo image: {ex.Message}");
            return null;
        }
        HairDoImage = cacheHairDoImages[hairDo.ID] = img_path;
        ImageAvailable = !string.IsNullOrWhiteSpace(HairDoImage);
        return HairDoImage;
    }

    public async Task DeleteHairDo()
    {
        bool confirmation = await Shell.Current.DisplayAlert("Confirm Deletion",
            "Are you sure you want to delete this hairdo?", "Yes", "No");
        if (!confirmation)
            return;
        var relatedAppointments = await FirebaseService.getInstance().db_client
            .Child("Appointments")
            .OrderBy("HairDoID")
            .EqualTo(hairDo.ID)
            .OnceSingleAsync<Dictionary<string, Appointment>>();
        if (relatedAppointments != null && relatedAppointments.Count > 0)
        {
            await Shell.Current.DisplayAlert("Error", "Cannot delete this hairdo as it is associated with existing appointments.", "OK");
            return;
        }
        IsBusy = true;
        await FirebaseService.getInstance().db_client.Child("HairDos")
            .Child(hairDo.ID)
            .DeleteAsync();
        cacheHairDoImages.Remove(hairDo.ID);
        DeletedHairDoID = hairDo.ID;
        await Shell.Current.GoToAsync("..");
        IsBusy = false;
    }

    public async Task SelectHairDoImage(bool isCapture = false)
    {
        try
        {
            string? selectedImage = isCapture ? await hairDo.TakePhoto() : await hairDo.selectPhoto();
            if (string.IsNullOrWhiteSpace(selectedImage))
                return;
            HairDoImage = selectedImage;
            HairImageSelected = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error selecting image: {ex.StackTrace}");
            await Shell.Current.DisplayAlert("Error", $"Failed to select image: {ex.Message}", "OK");
            return;
        }
    }

    public async Task CreateHairDo()
    {
        if (HairDoPrice == 0)
        {
            bool confirmation = await Shell.Current.DisplayAlert("Confirm Price",
                "You have set the price to 0. Are you sure you want to proceed?", "Yes", "No");
            if (!confirmation)
                return;
        }



        if (string.IsNullOrWhiteSpace(HairDoName) || string.IsNullOrWhiteSpace(HairDoDescription)
            || DurationHours < 0 || DurationMinutes < 0)
        {
            await Shell.Current.DisplayAlert("Error", "Please fill in all fields.", "OK");
            return;
        }
        long duration = (DurationHours * 60) + DurationMinutes;
        bool editing = HairDoExists;
        IsBusy = true;
        try
        {
            hairDo = HairDoEdit.Build(hairDo, HairDoName, HairDoDescription, HairDoPrice, duration, Category);
            var database = FirebaseService.getInstance().db_client;
            if (editing)
            {
                await database.Child("HairDos").Child(hairDo.ID).PutAsync(hairDo);
            }
            else
            {
                var postResult = await database.Child("HairDos").PostAsync(hairDo);
                hairDo.ID = postResult.Key;
                await database.Child("HairDos").Child(hairDo.ID).PutAsync(hairDo);
            }
            if (HairImageSelected && !string.IsNullOrWhiteSpace(HairDoImage))
            {
                await FirebaseService.getInstance().storage
                    .Child("HairDos")
                    .Child(hairDo.ID + ".png")
                    .PutAsync(File.OpenRead(HairDoImage));
                cacheHairDoImages[hairDo.ID] = HairDoImage;
            }
            if (!editing)
            {
                string pageData = JsonSerializer.Serialize<Dictionary<string, object>>(new Dictionary<string, object>
                {
                    {"hairDo", hairDo}
                });
                await notificationsService.PublishToTopic("hairDo", "New Hair-do Available!",
                    $"Check out the new {HairDoName} hair-do now!", new Dictionary<string, object>
                    {
                        { "page", nameof(HairDoDetailsPage) },
                        { "pageData", pageData}
                    });
            }
            newHairDo = this;
            await Shell.Current.GoToAsync("..");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to save hairdo: {ex.GetType().Name}");
            await Shell.Current.DisplayAlert("Error", "Unable to save this hairdo. Please try again.", "OK");
        }
        finally
        {
            IsBusy = false;
        }
    }

}


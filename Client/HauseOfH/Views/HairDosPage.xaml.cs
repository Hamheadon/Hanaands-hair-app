using System.Collections.ObjectModel;
using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.ViewModel;

using System.Diagnostics;
using Firebase.Database.Query;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
namespace HauseOfH.Views;

public partial class HairDosPage : ContentPage, ITopLevelPage
{
	private readonly CloudService cloudService;

	public static bool HairPageRefreshed { get; set; } = false;

	public static HairDosPage CurrentInstance;

	public static bool IsLoadingHairDos { get; set; } = false;
	private static readonly SemaphoreSlim HairDosLoadLock = new(1, 1);

	public string CurrentCategroryFilter { get; set; } = "";
	private bool categoryPromptOpen;

	public int currentIntValueFilterMin { get; set; } = 0;
	public int currentIntValueFilterMax { get; set; } = 0;

	public ObservableCollection<HairDoViewModel> hairDosViewModels { get; private set; } = new ObservableCollection<HairDoViewModel>();

	private static List<HairDoViewModel> hairDosList = new List<HairDoViewModel>();
	private static bool hairDosCacheLoaded;

	public ICommand OpenHairDoCommand => new Command<HairDoViewModel>(async (hairDo) => await OpenHairDoDetailsPage(hairDo));


	public async Task OpenHairDoDetailsPage(HairDoViewModel hairDo)
	{
		if (hairDo == null)
			return;

		if (CurrentInstance == this)
		{


			await Shell.Current.GoToAsync(nameof(HairDoDetailsPage), true, new Dictionary<string, object>
		{
			{ "hairDo", hairDo.hairDo },
			{"hairDoImage", hairDo.HairDoImage }
		});
		}
		else
		{
			Shell.Current.GoToAsync("..", true, new Dictionary<string, object>
			{
				{ "selectedHairDoVM", hairDo }
			});

		}
	}

	public HairDosPage(CloudService cloudService)
	{
		InitializeComponent();
		BindingContext = this;
		this.cloudService = cloudService;
		// if (CurrentInstance == null)
		// 	CurrentInstance = this;
		ShellContent hair_page_tab = Shell.Current.FindByName<ShellContent>("HairDosTab");
		ShellContent current_tab = Shell.Current.CurrentItem.CurrentItem.CurrentItem;
		if (hair_page_tab != null && current_tab == hair_page_tab)
		{

			CurrentInstance = this;
			Debug.WriteLine("HairDosPage is a shell instance");
		}
		else
		{
			Debug.WriteLine("HairDosPage is not a shell instance");

		}
	}

	public void DoLogOutCleanUp()
	{
		HairPageRefreshed = false;
		hairDosViewModels.Clear();
		Navigation.PopToRootAsync();
	}



	public async Task LoadHairDos()
	{
		await HairDosLoadLock.WaitAsync();
		IsLoadingHairDos = true;
		try
		{
			Dictionary<string, HairDo>? hairDos = await FirebaseService.getInstance(create_instance: true).db_client
				.Child("HairDos")
				.OnceSingleAsync<Dictionary<string, HairDo>>();
			var loaded = (hairDos ?? new Dictionary<string, HairDo>())
				.Select(item => new HairDoViewModel(item.Value, cloudService)).ToList();
			hairDosList.Clear();
			hairDosList.AddRange(loaded);
			RemoveFilters();
			hairDosCacheLoaded = true;
			if (CurrentInstance == this)
				HairPageRefreshed = true;
		}
		finally
		{
			IsLoadingHairDos = false;
			HairDosLoadLock.Release();
		}
	}

	public async void CategoryFilterBtn_Clicked(object sender, EventArgs e)
	{
		if (categoryPromptOpen)
			return;
		if (!string.IsNullOrWhiteSpace(CurrentCategroryFilter))
		{
			ApplyCategoryFilter();
			return;
		}
		categoryPromptOpen = true;
		try
		{
			string? category = await DisplayPromptAsync("Category", "Enter a category to filter the catalogue.", "Apply", "Cancel");
			if (category is not null)
				ApplyCategoryFilter(category);
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to open category filter: {ex.GetType().Name}");
			await DisplayAlertAsync("Category", "Unable to open the category filter. Please try again.", "OK");
		}
		finally
		{
			categoryPromptOpen = false;
		}
	}
	public async void PriceFilterBtn_Clicked(object sender, EventArgs e)
	{
		// If a price filter is active, clicking the button clears it
		if ((currentIntValueFilterMin > 0) || (currentIntValueFilterMax > 0))
		{
			// Reset price filter
			currentIntValueFilterMin = 0;
			currentIntValueFilterMax = 0;
			PriceFilterBtn.Text = "Price";
			ApplyFilters(searchBar?.Text?.Trim().ToLower() ?? string.Empty, CurrentCategroryFilter, currentIntValueFilterMin, currentIntValueFilterMax);
			return;
		}
		string? min_value = await DisplayPromptAsync("Minimum Price", "Enter the minimum price (or leave blank for no minimum):", "OK", "Cancel", "0", keyboard: Keyboard.Numeric);
		if (min_value == null)
			return;
		string? max_value = await DisplayPromptAsync("Maximum Price", "Enter the maximum price (or leave blank for no maximum):", "OK", "Cancel", "0", keyboard: Keyboard.Numeric);
		if (max_value == null)
			return;
		int minPrice = 0, maxPrice = 0;
		if ((string.IsNullOrWhiteSpace(min_value) || int.TryParse(min_value, out minPrice)) &&
			(string.IsNullOrWhiteSpace(max_value) || int.TryParse(max_value, out maxPrice)))
		{
			if (minPrice >= 0 && maxPrice >= 0 && (maxPrice == 0 || maxPrice >= minPrice))
			{
				ApplyPriceFilter(minPrice, maxPrice);
				return;
			}
		}
		await DisplayAlert("Invalid Input", "Enter non-negative prices with the maximum no less than the minimum.", "OK");
	}

	public async void SearchEntry_TextChanged(object sender, TextChangedEventArgs e)
	{
		string searchText = e.NewTextValue?.Trim().ToLower() ?? string.Empty;
		ApplyFilters(searchText, CurrentCategroryFilter, currentIntValueFilterMin, currentIntValueFilterMax);
	}

	public void ApplyPriceFilter(int minPrice, int maxPrice)
	{
		currentIntValueFilterMin = minPrice;
		currentIntValueFilterMax = maxPrice;
		ApplyFilters(searchBar?.Text?.Trim().ToLower() ?? string.Empty, CurrentCategroryFilter, currentIntValueFilterMin, currentIntValueFilterMax);
		PriceFilterBtn.Text = minPrice == 0 && maxPrice == 0 ? "Price" :
			maxPrice == 0 ? $"£{minPrice}+" : $"£{minPrice} - £{maxPrice}";
	}

	public void ApplyCategoryFilter(string category = "")
	{
		if (string.IsNullOrWhiteSpace(category))
		{
			CurrentCategroryFilter = string.Empty;
			ApplyFilters(searchBar?.Text?.Trim().ToLower() ?? string.Empty, CurrentCategroryFilter, currentIntValueFilterMin, currentIntValueFilterMax);
			CategoryFilterBtn.Text = "Category";
			return;
		}
		category = category.Trim().ToLower();
		CurrentCategroryFilter = category;
		ApplyFilters(searchBar?.Text?.Trim().ToLower() ?? string.Empty, CurrentCategroryFilter, currentIntValueFilterMin, currentIntValueFilterMax);
		CategoryFilterBtn.Text = category;
	}

	public void RemoveFilters()
	{
		CategoryFilterBtn.Text = "Category";
		PriceFilterBtn.Text = "Price";
		CurrentCategroryFilter = string.Empty;
		currentIntValueFilterMin = 0;
		currentIntValueFilterMax = 0;
		ApplyFilters(searchBar?.Text?.Trim().ToLower() ?? string.Empty, CurrentCategroryFilter, currentIntValueFilterMin, currentIntValueFilterMax);
	}

	/// <summary>
	/// Apply search text, category and price filters together and update the observable collection.
	/// </summary>
	private void ApplyFilters(string searchText, string categoryFilter, int minPrice, int maxPrice)
	{
		searchText = searchText ?? string.Empty;
		categoryFilter = categoryFilter ?? string.Empty;
		var results = hairDosList.AsEnumerable();

		// Category filter
		if (!string.IsNullOrWhiteSpace(categoryFilter))
		{
			results = results.Where(h => (h.hairDo.Category ?? string.Empty).Trim().ToLower() == categoryFilter.Trim().ToLower());
		}

		// Price filter (only apply if min/max are non-zero or explicitly set)
		if (minPrice > 0)
			results = results.Where(h => h.hairDo.Price >= minPrice);
		if (maxPrice > 0)
			results = results.Where(h => h.hairDo.Price <= maxPrice);

		// Search text filter
		if (!string.IsNullOrWhiteSpace(searchText))
		{
			results = results.Where(h => (h.hairDo.Name ?? string.Empty).ToLower().Contains(searchText) ||
					(h.hairDo.Description ?? string.Empty).ToLower().Contains(searchText));
		}

		hairDosViewModels.Clear();
		foreach (var h in results)
			hairDosViewModels.Add(h);
	}

	public void AddAllHairDos()
	{
		hairDosViewModels.Clear();
		foreach (var h in hairDosList)
		{
			hairDosViewModels.Add(h);
		}
		BindingContext = this;
	}

	private async void OpenNewHairDoPage(object sender, EventArgs e)
	{
		await Shell.Current.GoToAsync(nameof(NewHairDoPage));
	}

	public async void ContentPage_NavigatedTo(object sender, NavigatedToEventArgs e)
	{
		try
		{

			hairDosCollectionView.SelectedItem = null; // Deselect any previously selected item
			if (cloudService.isAdmin)
			{
				newHairDoButton.IsVisible = true;
				newHairDoButton.IsEnabled = true;
			}
			else
			{
				newHairDoButton.IsVisible = false;
				newHairDoButton.IsEnabled = false;
			}
			
			if (HairDoViewModel.newHairDo != null)
			{
				hairDosList.RemoveAll(h => h.hairDo.ID == HairDoViewModel.newHairDo.hairDo.ID);
				hairDosList.Add(HairDoViewModel.newHairDo);
				HairDoViewModel.newHairDo = null;
				ApplyFilters(searchBar?.Text?.Trim().ToLower() ?? string.Empty, CurrentCategroryFilter, currentIntValueFilterMin, currentIntValueFilterMax);
			}

			if (!string.IsNullOrEmpty(HairDoViewModel.DeletedHairDoID))
			{
				hairDosList.RemoveAll(h => h.hairDo.ID == HairDoViewModel.DeletedHairDoID);
				HairDoViewModel.DeletedHairDoID = null;
				ApplyFilters(searchBar?.Text?.Trim().ToLower() ?? string.Empty, CurrentCategroryFilter, currentIntValueFilterMin, currentIntValueFilterMax);
			}

			if (CurrentInstance != this)
			{
				if (!hairDosCacheLoaded)
					await LoadHairDos();
				AddAllHairDos();
			}
			else if (!HairPageRefreshed)
			{
				await LoadHairDos();
			}
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to load hairdos: {ex.GetType().Name}");
			await DisplayAlert("Hairdos", "Unable to load hairdos. Please pull to refresh and try again.", "OK");
		}
	}

	public async void RefreshView_Refreshing(object sender, EventArgs e)
	{
		try
		{
			await LoadHairDos();
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to refresh hairdos: {ex.GetType().Name}");
			await DisplayAlert("Hairdos", "Unable to refresh hairdos. Please try again.", "OK");
		}
		finally
		{
			hairDosRefreshView.IsRefreshing = false;
		}
	}
}
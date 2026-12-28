using HauseOfH.ViewModel;
namespace HauseOfH.Views;

public partial class NewHairDoPage : ContentPage
{
	public NewHairDoPage(HairDoViewModel viewModel)
	{
		InitializeComponent();
		BindingContext = viewModel;
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		if (BindingContext is HairDoViewModel viewModel)
		{
			bool editing = viewModel.HairDoExists;
			Title = editing ? "Edit Hair Do" : "New Hair Do";
			PageHeading.Text = editing ? "Edit Hair Do" : "Create a New Hair Do";
		}
	}
}
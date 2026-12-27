using HauseOfH.ViewModel;

namespace HauseOfH.Views;

public partial class HairDoDetailsPage : ContentPage
{
	public HairDoDetailsPage(HairDoViewModel viewModel)
	{
		InitializeComponent();
		BindingContext = viewModel;
	}
}
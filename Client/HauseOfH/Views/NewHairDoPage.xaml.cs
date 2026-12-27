using HauseOfH.ViewModel;
namespace HauseOfH.Views;

public partial class NewHairDoPage : ContentPage
{
	public NewHairDoPage(HairDoViewModel viewModel)
	{
		InitializeComponent();
		BindingContext = viewModel;
	}
}
namespace HauseOfH.Views;
using HauseOfH.ViewModel;
public partial class TimeSlotPage : ContentPage
{
	public TimeSlotPage(AppointmentTimeViewModel viewModel)
	{
		InitializeComponent();
		BindingContext = viewModel;
	}
}
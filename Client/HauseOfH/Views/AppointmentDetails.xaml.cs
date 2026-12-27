namespace HauseOfH.Views;

using HauseOfH.ViewModel;


public partial class AppointmentDetails : ContentPage
{
	public AppointmentDetails(AppointmentViewModel appointmentViewModel)
	{
		InitializeComponent();
		BindingContext = appointmentViewModel;
	}

	private void ContentPage_NavigatedTo(object sender, NavigatedToEventArgs e)
	{
		if (BindingContext is AppointmentViewModel appointmentViewModel)
		{
			if (!appointmentViewModel.IsAdmin)
			{
				MainLayout.Remove(CustomerNameLabel);
				MainLayout.Remove(UserProfileImageButton);
				MainLayout.Remove(SeparatorLine);
			}
		}
	}
}
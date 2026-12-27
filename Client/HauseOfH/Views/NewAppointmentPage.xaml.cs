namespace HauseOfH.Views;

using System.Diagnostics;
using HauseOfH.Service;
using HauseOfH.ViewModel;
public partial class NewAppointmentPage : ContentPage
{
	public static NewAppointmentPage Instance { get; private set; }
	public NewAppointmentPage(AppointmentViewModel appointmentViewModel)
	{
		InitializeComponent();
		BindingContext = appointmentViewModel;
#if BOOKING_SANDBOX
		Title = "Test appointment";
		BookingNotice.Text = "Stripe test mode. After paying with a test card, return here and tap the same button to check confirmation.";
		ChooseHairDoButton.IsVisible = false;
		ConfirmBookingButton.Text = "Open or check test checkout";
#endif
		Instance = this;
	}

	private void ContentPage_NavigatingFrom(object sender, NavigatingFromEventArgs e)
	{
		Instance = null;
    }


}
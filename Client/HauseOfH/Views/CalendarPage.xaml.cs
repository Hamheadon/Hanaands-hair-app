using HauseOfH.ViewModel;

namespace HauseOfH.Views;

public partial class CalendarPage : ContentPage
{
	public CalendarPage(CalendarViewModel calendarViewModel)
	{
		InitializeComponent();
		BindingContext = calendarViewModel;
	}

	private void ContentPage_NavigatedTo(object sender, NavigatedToEventArgs e)
	{
		Cal.CalendarSectionShown = true;
    }
}
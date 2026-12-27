#if BOOKING_SANDBOX
using System.Diagnostics;
using HauseOfH.Service;

namespace HauseOfH.Views;

internal sealed class BookingSandboxShell : Shell
{
    internal BookingSandboxShell()
    {
        FlyoutBehavior = FlyoutBehavior.Disabled;
        Routing.RegisterRoute(nameof(NewAppointmentPage), typeof(NewAppointmentPage));
        Routing.RegisterRoute(nameof(CalendarPage), typeof(CalendarPage));
        Routing.RegisterRoute(nameof(TimeSlotPage), typeof(TimeSlotPage));
        var email = new Entry { Placeholder = "Sandbox email", Keyboard = Keyboard.Email };
        var password = new Entry { Placeholder = "Sandbox password", IsPassword = true };
        var signIn = new Button { Text = "Open test booking" };
        var page = new ContentPage
        {
            Title = "Booking sandbox",
            Content = new ScrollView
            {
                Content = new VerticalStackLayout
                {
                    Spacing = 16,
                    Padding = 24,
                    Children =
                    {
                        new Label { Text = "Stripe test mode only. Use the sandbox account and a Stripe test card, not your regular login or a real card." },
                        email, password, signIn,
                    },
                },
            },
        };
        signIn.Clicked += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(email.Text) || string.IsNullOrWhiteSpace(password.Text))
            {
                await page.DisplayAlertAsync("Sandbox sign-in", "Enter the sandbox email and password.", "OK");
                return;
            }
            signIn.IsEnabled = false;
            try
            {
                await BookingSandboxSession.SignInAsync(email.Text.Trim(), password.Text);
                password.Text = string.Empty;
                await GoToAsync(nameof(NewAppointmentPage));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Sandbox sign-in failed: {ex.GetType().Name}");
                await page.DisplayAlertAsync("Sandbox sign-in",
                    "Could not open the booking sandbox. Check the test credentials and connection.", "OK");
            }
            finally
            {
                signIn.IsEnabled = true;
            }
        };
        Items.Add(new ShellContent { Title = page.Title, Content = page });
    }
}
#endif

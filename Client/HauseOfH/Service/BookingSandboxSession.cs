#if BOOKING_SANDBOX
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using Firebase.Auth;
using Firebase.Auth.Providers;
using HauseOfH.Model;
using HauseOfH.ViewModel;

namespace HauseOfH.Service;

internal static class BookingSandboxSession
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("https://hauseofh.duckdns.org/booking-sandbox/appointments/"),
        Timeout = TimeSpan.FromSeconds(25),
    };
    private static Firebase.Auth.User? customer;

    internal static string CustomerId => GetCustomer().Uid;

    internal static HairDo SampleHairDo() => new()
    {
        ID = "iphone-booking-sandbox",
        Name = "Sandbox appointment (£5 test payment)",
        Duration = 30,
        Price = 5,
    };

    internal static async Task SignInAsync(string email, string password)
    {
        string apiKey = typeof(BookingSandboxSession).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BookingSandboxFirebaseApiKey").Value!;
        var auth = new FirebaseAuthClient(new FirebaseAuthConfig
        {
            ApiKey = apiKey,
            AuthDomain = "playground-f4b44.firebaseapp.com",
            Providers = [new EmailProvider()],
        });
        var candidate = (await auth.SignInWithEmailAndPasswordAsync(email, password)).User;
        await ReadAvailabilityAsync(BusinessTime.Today, candidate);
        customer = candidate;
    }

    internal static Task<AvailabilityResponse> ReadAvailabilityAsync(DateTime day) =>
        ReadAvailabilityAsync(day, GetCustomer());

    private static async Task<AvailabilityResponse> ReadAvailabilityAsync(DateTime day, Firebase.Auth.User user)
    {
        long start = BusinessTime.ToUnixSeconds(day.Date);
        long end = BusinessTime.ToUnixSeconds(day.Date.AddDays(1));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"availability?start={start}&end={end}");
        return await SendAsync<AvailabilityResponse>(request, user);
    }

    internal static async Task<Dictionary<string, string>> CheckoutAsync(Appointment appointment, string requestId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Http.BaseAddress)
        {
            Content = JsonContent.Create(new { appointment, request_id = requestId },
                options: new System.Text.Json.JsonSerializerOptions()),
        };
        return await SendAsync<Dictionary<string, string>>(request, GetCustomer(), returnCheckoutError: true);
    }

    private static Firebase.Auth.User GetCustomer() =>
        customer ?? throw new InvalidOperationException("Sign into the booking sandbox first.");

    private static async Task<T> SendAsync<T>(HttpRequestMessage request, Firebase.Auth.User user, bool returnCheckoutError = false)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await user.GetIdTokenAsync());
        request.Headers.Add("X-User-Id", user.Uid);
        using var response = await Http.SendAsync(request);
        if (!returnCheckoutError)
            response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>()
            ?? throw new InvalidOperationException("The booking sandbox returned an empty response.");
    }
}
#endif

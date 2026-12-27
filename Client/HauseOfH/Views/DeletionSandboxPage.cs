#if DELETION_SANDBOX
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Maui.Authentication;

namespace HauseOfH.Views;

internal sealed class DeletionSandboxPage : ContentPage
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(25)
    };
    private static readonly Uri DeletionUrl = new("https://hauseofh.duckdns.org/accounts/deletion-sandbox");
    private readonly Entry accessCode = new() { Placeholder = "Deletion test access code", IsPassword = true };
    private readonly Label status = new();

    internal DeletionSandboxPage()
    {
        Title = "Account deletion test";
        var run = new Button { Text = "Start Apple deletion test" };
        run.Clicked += RunTest;
        Content = new Grid
        {
            Children =
            {
                new ScrollView
                {
                    Content = new VerticalStackLayout
                    {
                        Padding = 24,
                        Spacing = 16,
                        Children =
                        {
                            new Label { Text = "HauseOfH Deletion Test", FontSize = 24 },
                            new Label { Text = "Use only the separately provisioned Apple test app and Firebase project. This does not test live account deletion." },
                            accessCode, run, status
                        }
                    }
                }
            }
        };
    }

    private async void RunTest(object? sender, EventArgs e)
    {
        if (IsBusy)
            return;
        string? gate = accessCode.Text?.Trim();
        if (string.IsNullOrEmpty(gate))
        {
            status.Text = "Enter the test access code.";
            return;
        }
        IsBusy = true;
        IsEnabled = false;
        try
        {
            using (var probe = new HttpRequestMessage(HttpMethod.Get, DeletionUrl))
            {
                probe.Headers.Add("X-Deletion-Test-Code", gate);
                using var response = await Http.SendAsync(probe);
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException("The isolated deletion endpoint is not ready.");
                using var config = await ReadJsonAsync(response);
                if (!config.RootElement.GetProperty("ready").GetBoolean())
                    throw new InvalidOperationException("This code has already been used. A new code is needed.");
            }
            status.Text = "Sign in with Apple.";
            var initial = await AppleSignInAuthenticator.AuthenticateAsync();
            if (string.IsNullOrWhiteSpace(initial?.IdToken))
                throw new InvalidOperationException("Apple did not return an identity token.");
            using var identity = await SendDeletionAsync(HttpMethod.Post, gate,
                body: new { apple_id_token = initial.IdToken });
            string uid = identity.RootElement.GetProperty("uid").GetString()!;
            string token = identity.RootElement.GetProperty("id_token").GetString()!;
            using var eligibility = await SendDeletionAsync(HttpMethod.Get, gate, uid, token);
            if (!eligibility.RootElement.GetProperty("apple_revocation_required").GetBoolean())
                throw new InvalidOperationException("This test needs a fresh Apple-linked account.");
            if (!await DisplayAlertAsync("Delete test account?", "Confirm that HauseOfH Deletion Test appears in Settings > Apple Account > Sign in with Apple before continuing.", "Continue", "Cancel"))
            {
                status.Text = "Test account created; deletion was not attempted.";
                return;
            }
            var fresh = await AppleSignInAuthenticator.AuthenticateAsync();
            if (fresh is null || !fresh.Properties.TryGetValue("authorization_code", out var code) ||
                string.IsNullOrWhiteSpace(code) || !initial.Properties.TryGetValue("user_id", out var firstUser) ||
                !fresh.Properties.TryGetValue("user_id", out var freshUser) || string.IsNullOrEmpty(firstUser) || firstUser != freshUser)
                throw new InvalidOperationException("Apple reauthorization did not match the original test account.");
            using var result = await SendDeletionAsync(HttpMethod.Post, gate, uid, token,
                new { confirm = true, apple_authorization_code = code });
            if (!result.RootElement.GetProperty("deleted").GetBoolean())
                throw new InvalidOperationException("The sandbox did not confirm deletion.");
            status.Text = "Sandbox account deleted. Check Sign in with Apple in iPhone Settings before signing in again.";
        }
        catch (OperationCanceledException)
        {
            status.Text = "The test did not complete. No success was confirmed.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException or KeyNotFoundException)
        {
            Debug.WriteLine($"Deletion sandbox test failed: {ex.GetType().Name}");
            status.Text = ex is InvalidOperationException ? ex.Message : "The test did not complete. No success was confirmed.";
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Apple sandbox prompt did not complete: {ex.GetType().Name}");
            status.Text = "The Apple prompt did not complete. No success was confirmed.";
        }
        finally
        {
            IsEnabled = true;
            IsBusy = false;
        }
    }

    private static async Task<JsonDocument> SendDeletionAsync(HttpMethod method, string gate, string? uid = null, string? token = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, DeletionUrl);
        if (uid is not null && token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("X-User-Id", uid);
        }
        request.Headers.Add("X-Deletion-Test-Code", gate);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            using var error = await ReadJsonAsync(response);
            throw new InvalidOperationException(error.RootElement.GetProperty("error").GetString()
                ?? $"The sandbox request was not completed (HTTP {(int)response.StatusCode}).");
        }
        return await ReadJsonAsync(response);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        await using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonDocument.ParseAsync(stream);
    }
}
#endif

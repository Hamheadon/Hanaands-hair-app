using System.Security.Cryptography;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Requests;
using Google.Apis.Auth.OAuth2.Responses;

namespace HauseOfH.Platforms.MacCatalyst;

internal sealed class VerifiedCodeReceiver(ICodeReceiver receiver) : ICodeReceiver
{
    public string RedirectUri => receiver.RedirectUri;

    public async Task<AuthorizationCodeResponseUrl> ReceiveCodeAsync(
        AuthorizationCodeRequestUrl request, CancellationToken cancellationToken)
    {
        string state = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        request.State = state;
        var response = await receiver.ReceiveCodeAsync(request, cancellationToken);
        if (response.State != state)
            throw new InvalidOperationException("The Google sign-in response could not be verified.");
        return response;
    }
}

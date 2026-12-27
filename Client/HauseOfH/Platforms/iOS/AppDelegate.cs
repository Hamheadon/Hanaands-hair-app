using AuthenticationServices;
using Foundation;

namespace HauseOfH;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
	public void T()
	{
		ASAuthorizationControllerDelegate controllerDelegate = new ASAuthorizationControllerDelegate();
		var appleIDProvider = new ASAuthorizationAppleIdProvider();
		var request = appleIDProvider.CreateRequest();
		request.RequestedScopes = new[] { ASAuthorizationScope.FullName, ASAuthorizationScope.Email };
	
	}

}

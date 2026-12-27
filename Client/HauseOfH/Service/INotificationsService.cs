using System;

namespace HauseOfH.Service;

public interface INotificationsService
{
    Task RequestNotificationPermissionAsync();
    Task RefreshTokenAsync(string user_id);

    public async Task PublishToTopic(string topic, string title, string body, Dictionary<string, object> data)
    {
        await FirebaseService.DoAutoHTTPRequest<object>("notifications/publish", new Dictionary<string, object>
        {
            {"topic", topic},
            {"title", title},
            {"body", body},
            {"data", data},
        }, is_post: true, authenticate_user: true);
    }

    public async Task PublishToUser(string title, string body, Dictionary<string, object> data, string user_id = null, bool toAdmin = false)
    {
        await FirebaseService.DoAutoHTTPRequest<object>("notifications/publish", new Dictionary<string, object>
        {
            {"title", title},
            {"body", body},
            {"data", data},
            {"target_user_id", user_id},
            {"toAdmin", toAdmin}
        }, is_post: true, authenticate_user: true);
    }
    

    Task UnsubscribeDevice();
}

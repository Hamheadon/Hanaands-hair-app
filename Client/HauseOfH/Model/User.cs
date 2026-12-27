using System;

namespace HauseOfH.Model;

public class User
{
    public static Dictionary<string, User> users_cache { get; set; } = new Dictionary<string, User>();
    public string Uid { get; set; }
    public string Username { get; set; }
}

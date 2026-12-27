using System.Globalization;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Maui.Controls.Shapes;

namespace HauseOfH.Service
{
    public static class ExtraFuncs
    {
        private static readonly HttpClient ImageHttp = new();
        private static int eventAutoId;

        private static int userAutoID;

        static bool isBusy = false;

        static bool isUserBusy = false;

        public static int getEventId()
        {
            while (isBusy)
            {

            }
            isBusy = true;
            int id = eventAutoId;
            eventAutoId++;
            isBusy = false;
            return id;
        }

        public static int getUserId()
        {
            while (isUserBusy)
            {

            }
            isUserBusy = true;
            int id = userAutoID;
            userAutoID++;
            isUserBusy = false;
            return id;
        }

        public static Task downloadImage(string imageUrl, string savePath) =>
            ImageDownloader.DownloadAsync(ImageHttp, imageUrl, savePath);

        public static KeyValuePair<string, string> getClientId()
        {
            string clientId;
            string redirect;

            if (DeviceInfo.Platform == DevicePlatform.iOS)
            {
                clientId = "571629681586-b8uqepnetuqdv7m1b23qe6emjiirgni2.apps.googleusercontent.com";
                redirect = "com.hamheadon.hairapp:/oauth2redirect";
            }
            else if (DeviceInfo.Platform == DevicePlatform.Android)
            {
                clientId = "571629681586-thh9ngpoavhk4q3ghktsghra9doggckd.apps.googleusercontent.com";
                redirect = "com.hamheadon.hairapp:/oauth2redirect";
            }
            else
            {
                clientId = "571629681586-n9ld7so3to9i96rp77pkhk8kpsnvbq2k.apps.googleusercontent.com";
                redirect = "http://localhost:8080";
            }

            return new KeyValuePair<string, string>(clientId, redirect);

        }

        public static object GetPropertyValue(object obj, string propertyName)
        {
            // Get the type of the object
            Type type = obj.GetType();

            // Get the property by name
            PropertyInfo propertyInfo = type.GetProperty(propertyName);

            if (propertyInfo != null)
            {
                // Get the value of the property
                return propertyInfo.GetValue(obj, null);
            }

            return null;
        }



        public static async Task<string> postForKey(StringContent content, HttpClient client, string url)
        {
            HttpResponseMessage responseMessage = await client.PostAsync(url, content);
            string post_key = responseMessage.Content.ReadAsStringAsync().Result;
            Dictionary<string, object> post_dict = ParseJsonToDictionary(post_key);
            string key = post_dict["name"].ToString();
            Debug.WriteLine("Post dictionary: " + key);
            return key;
        }

        public static async Task<string?> selectImage(System.Object sender, System.EventArgs e, Image display = null)
        {
            FileResult? photo = await MediaPicker.Default.PickPhotoAsync();
            if (photo is null)
                return null;
            await using Stream sourceStream = await photo.OpenReadAsync();
            string localPath = await SelectedImageCache.CopyAsync(sourceStream, FileSystem.CacheDirectory, photo.FileName);
            if (display is not null)
                display.Source = localPath;
            return localPath;
        }

        public static string dateFromStamp(long stamp)
        {
            DateTime dateTime = FromUnixTimestamp(stamp);
            return dateTime.ToString("dd/MM/yyyy");
        }

        public static string fullDate(DateTime dateTime)
        {
            return dateTime.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture);

        }

        public static DateTime formDate(string date_str)
        {
            List<string> portions = date_str.Split("/").ToList();
            return new DateTime(int.Parse(portions.ElementAt(2)), int.Parse(portions.ElementAt(1)), int.Parse(portions.ElementAt(0)));

        }

        public static int dateDifference(string date1, string date2)
        {
            TimeSpan difference = formDate(date1) - formDate(date2);
            return difference.Days;

        }
        public static long ToUnixTimestamp(DateTime dateTime)
        {
            // Convert the DateTime to UTC to avoid time zone issues
            DateTimeOffset dateTimeOffset = new DateTimeOffset(dateTime.ToUniversalTime());

            // Return the Unix timestamp
            return dateTimeOffset.ToUnixTimeSeconds();
        }

        public static DateTime FromUnixTimestamp(long unixTimestamp)
        {
            return BusinessTime.FromUnixSeconds(unixTimestamp);
        }
        public static long todaysStamp(bool startOfDay = false)
        {
            return startOfDay ? BusinessTime.StartOfTodayUnixSeconds() : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }



        public static string generateRandomString(int length)
        {
            Random random = new Random();

            // Create a StringBuilder to build the random string
            StringBuilder builder = new StringBuilder();

            // Generate random characters and append them to the StringBuilder
            for (int i = 0; i < length; i++)
            {
                // Generate a random ASCII character (uppercase, lowercase, or digit)
                char randomChar = (char)random.Next(35, 127); // ASCII range for printable characters

                // Append the random character to the StringBuilder
                builder.Append(randomChar);
            }

            // Convert the StringBuilder to a string
            string randomString = builder.ToString();
            return randomString;
        }


        public static Dictionary<string, object> ParseJsonToDictionary(string json)
        {
            // Deserialize the JSON string to a dictionary
            var dictionary = JsonSerializer.Deserialize<Dictionary<string, object>>(json);

            return dictionary;
        }

         // Generic overload for the ParseJsonToDictionary method
        public static Dictionary<string, T> ParseJsonToDictionary<T>(string json){
            // Deserialize the JSON string to a dictionary
            var dictionary = JsonSerializer.Deserialize<Dictionary<string, T>>(json);

            return dictionary;
        }

        public static string today()
        {
            return DateTime.Now.ToString("dd/MM/yyyy");
        }


        public static string cleanseKey(string key)
        {
            return key.Replace("\\", "").Replace("]", "V").Replace("[", "3").Replace("$", "s").Replace(".", "=")
            .Replace("/", "0").Replace(")", "1").Replace(">", "e").Replace("<", "6").Replace("?", "_")
            .Replace("#", "j");
        }
        public static Dictionary<string, object> ParseHTTPJSONToDictionary(string line)
        {
            int firstBracketPos = line.IndexOf('{');
            if (firstBracketPos == 0) { }

            else if (firstBracketPos < 18)
            {
                line = line.Remove(0, firstBracketPos - 1);
            }
            else
            {
                line = line.Remove(0, 18);
                line = line.Remove(line.Length - 1).Replace("\"data\":", "");
            }


            return ParseJsonToDictionary(line);
        }

        public static T PopRandomElement<T>(List<T> list)
        {
            if (list == null || list.Count == 0)
            {
                throw new InvalidOperationException("Cannot pop from an empty list.");
            }
            Random random = new Random();
            int index = random.Next(list.Count);
            T element = list[index];
            list.RemoveAt(index);
            return element;
        }


        public static List<T> JsonToList<T>(string json)
        {
            List<T> loadedObjs = new List<T>();

            if (json.ElementAt(0) == '[' && json.ElementAt(json.Length - 1) == ']')
            {
                loadedObjs = JsonSerializer.Deserialize<List<T>>(json);


            }
            else if (json.ElementAt(0) == '{' && json.ElementAt(json.Length - 1) == '}')
            {

                Dictionary<string, T> _objs = JsonSerializer.Deserialize<Dictionary<string, T>>(json);
                // List<Event> events = _events.ToArray<Event>();
                foreach (T _obj in _objs.Values)
                {

                    if (_obj is T eventObj)
                    {
                        loadedObjs.Add(_obj);
                    }
                }

            }
            return loadedObjs;
        }
        // method to return the time in the 24-hour format HH:MM from a unix timestamp
        public static string timeFromStamp(long stamp)
        {
            DateTime dateTime = FromUnixTimestamp(stamp);
            return dateTime.ToString("HH:mm");
        }

        public static async Task CopyFileAsync(string sourcePath, string destinationPath)
        {
            // Open the source file
            using FileStream sourceStream = File.Open(sourcePath, FileMode.Open);

            // Create a new file
            using FileStream destinationStream = File.Create(destinationPath);

            // Copy the source file to the destination file
            await sourceStream.CopyToAsync(destinationStream);
        }

    }
}
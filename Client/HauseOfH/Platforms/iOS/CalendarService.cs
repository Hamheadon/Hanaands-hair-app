using System;
using Firebase.Database.Query;
using HauseOfH.Model;
using HauseOfH.Service;
using EventKit;
using EventKitUI;
namespace HauseOfH.Platforms.iOS;

using System.Diagnostics;
using AuthenticationServices;
using Foundation;


public class CalendarService : ICalendarService
{
    private readonly CloudService cloudService;


    public CalendarService( CloudService cloudService)
    {

        this.cloudService = cloudService;
    }

    public Task<BookMark> AddBookmark(BookMark bookmark)
    {
        throw new NotImplementedException();
    }

    public async Task AddBookMarksToCalendar()
    {
        // Dictionary<string, BookMark> bookmarks = await FirebaseService.getInstance().db_client
        //     .Child("Bookmarks").OrderBy("HasBeenAddedToCalendar").EqualTo(false)
        //     .OnceSingleAsync<Dictionary<string, BookMark>>();
        Dictionary<string, BookMark> bookmarks = await FirebaseService.getInstance().db_client
            .Child("Bookmarks").Child(cloudService.currentUser?.Uid)
            .OnceSingleAsync<Dictionary<string, BookMark>>();
        if (bookmarks == null)
        {
            return;
        }
        List<BookMark> unaddedBookmarks = bookmarks.Values
            .Where(b => !b.HasBeenAddedToCalendar)
            .ToList();
        if (unaddedBookmarks.Count == 0)
            return;

        using var eventStore = new EKEventStore();
        var status = OperatingSystem.IsIOSVersionAtLeast(17)
            ? await eventStore.RequestWriteOnlyAccessToEventsAsync()
            : await eventStore.RequestAccessAsync(EKEntityType.Event);
        if (!status.Item1)
        {
            Debug.WriteLine($"Calendar access denied: {status.Item2?.LocalizedDescription}");
            await Shell.Current.DisplayAlert("Calendar access", "Allow calendar access in Settings to add appointments.", "OK");
            return;
        }
        foreach (var bookmark in unaddedBookmarks)
        {
            // Add each bookmark to the calendar
            // _addToCalendar.CreateCalendarEvent(
            //     title: bookmark.Title,
            //     description: bookmark.Description,
            //     startDate: ExtraFuncs.FromUnixTimestamp(bookmark.StartTime),
            //     endDate: ExtraFuncs.FromUnixTimestamp(bookmark.StartTime + (bookmark.Duration * 60)),
            //     location: null,
            //     calendarName: bookmark.Title
            // );
            // Update the bookmark to indicate it has been added to the calendar
            try
            {
                var start = DateTimeOffset.FromUnixTimeSeconds(bookmark.StartTime).UtcDateTime;
                var end = DateTimeOffset.FromUnixTimeSeconds(checked(bookmark.StartTime + bookmark.Duration * 60)).UtcDateTime;
                EKEvent newEvent = EKEvent.FromStore(eventStore);
                newEvent.Title = bookmark.Title;
                newEvent.Notes = bookmark.Description;
                newEvent.StartDate = (NSDate)start;
                newEvent.EndDate = (NSDate)end;
                newEvent.Calendar = eventStore.DefaultCalendarForNewEvents;

                bool success = eventStore.SaveEvent(newEvent, EKSpan.ThisEvent, out NSError error);
                if (success)
                {
                    bookmark.HasBeenAddedToCalendar = true;
                    await FirebaseService.getInstance().db_client
                        .Child("Bookmarks")
                        .Child(cloudService.currentUser?.Uid)
                        .Child(bookmark.ID)
                        .PutAsync(bookmark);
                }
                else
                {
                    Console.WriteLine($"Error saving event: {error.LocalizedDescription}");
                    await Shell.Current.DisplayAlert("Error", $"Failed to save event: {error.LocalizedDescription}", "OK");
                }
                
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error adding bookmark to calendar: {ex.Message}");
                await Shell.Current.DisplayAlert("Error", $"Failed to add bookmark to calendar: {ex.Message}", "OK");
            }
        }
    }

    public Task ClearBookmarks()
    {
        throw new NotImplementedException();
    }

    public async Task<List<BookMark>> GetAllBookmarks()
    {
        Dictionary<string, BookMark> cloudBookmarks = await FirebaseService.getInstance().db_client
            .Child("Bookmarks").Child(cloudService.currentUser?.Uid)
            .OnceSingleAsync<Dictionary<string, BookMark>>();
        if (cloudBookmarks == null)
        {
            // If no bookmarks found for the user, return an empty list
            return new List<BookMark>();
        }
        List<BookMark> bookmarks = cloudBookmarks.Values.ToList() ?? new List<BookMark>();
        bookmarks.Sort((x, y) => x.StartTime.CompareTo(y.StartTime));
        return bookmarks;
    }

    public Task RemoveBookmark(string id)
    {
        throw new NotImplementedException();
    }

    public Task UpdateBookmark(BookMark bookmark)
    {
        throw new NotImplementedException();
    }
}

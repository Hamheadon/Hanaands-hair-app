using System;
using HauseOfH.Service;
namespace HauseOfH.Platforms.Android;

using System.Collections.Generic;
using System.Linq;
using Firebase.Database.Query;
using HauseOfH.Model;
using global::Android.Content;
using global::Android.Provider;
using Application = global::Android.App.Application;


public class CalendarService : ICalendarService
{
    private readonly CloudService cloudService;

    public CalendarService(CloudService cloudService)
    {
        this.cloudService = cloudService;
    }

    public Task<BookMark> AddBookmark(BookMark bookmark)
    {
        throw new NotImplementedException();
    }

    public Task ClearBookmarks()
    {
        throw new NotImplementedException();
    }

    public Task<List<BookMark>> GetAllBookmarks()
    {
        throw new NotImplementedException();
    }

    public BookMark GetBookmark(string id)
    {
        throw new NotImplementedException();
    }

    public List<BookMark> GetBookMarksByDate(DateTime date)
    {
        throw new NotImplementedException();
    }

    public Task RemoveBookmark(string id)
    {
        throw new NotImplementedException();
    }

    public Task UpdateBookmark(BookMark bookmark)
    {
        throw new NotImplementedException();
    }
    public async Task AddBookMarksToCalendar()
    {
        string userId = cloudService.currentUser?.Uid
            ?? throw new InvalidOperationException("A signed-in user is required to add calendar events.");
        Dictionary<string, BookMark> bookmarks = await FirebaseService.getInstance().db_client
            .Child("Bookmarks").Child(userId)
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
        if (await Permissions.RequestAsync<Permissions.CalendarWrite>() != PermissionStatus.Granted ||
            await Permissions.RequestAsync<Permissions.CalendarRead>() != PermissionStatus.Granted)
        {
            await Shell.Current.DisplayAlert("Calendar access", "Allow calendar access in Settings to add appointments.", "OK");
            return;
        }
        var context = Application.Context;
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
            try
            {
                var eventStore = context.ContentResolver
                    ?? throw new InvalidOperationException("Calendar provider is unavailable.");
                var calendarId = GetCalendarId(context);
                using var values = new ContentValues();
                values.Put(CalendarContract.Events.InterfaceConsts.CalendarId, calendarId);
                values.Put(CalendarContract.Events.InterfaceConsts.Title, bookmark.Title);
                values.Put(CalendarContract.Events.InterfaceConsts.Description, bookmark.Description);
                values.Put(CalendarContract.Events.InterfaceConsts.Dtstart, checked(bookmark.StartTime * 1000));
                values.Put(CalendarContract.Events.InterfaceConsts.Dtend, checked((bookmark.StartTime + bookmark.Duration * 60) * 1000));
                values.Put(CalendarContract.Events.InterfaceConsts.EventTimezone, TimeZoneInfo.Local.Id);

                var uri = eventStore.Insert(CalendarContract.Events.ContentUri, values);
                if (uri != null)
                {
                    bookmark.HasBeenAddedToCalendar = true;
                    await FirebaseService.getInstance().db_client
                        .Child("Bookmarks").Child(userId).Child(bookmark.ID)
                        .PutAsync(bookmark);
                }
                else
                {
                    throw new InvalidOperationException("The calendar provider did not create an event.");
                }

            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error adding bookmark to calendar: {ex.Message}");
                await Shell.Current.DisplayAlert("Error", $"Failed to add bookmark to calendar: {ex.Message}", "OK");
            }
        }
    }

    private int GetCalendarId(Context context)
    {
        var projection = new[] { CalendarContract.Calendars.InterfaceConsts.Id };
        using var cursor = context.ContentResolver.Query(
            CalendarContract.Calendars.ContentUri,
            projection,
            "calendar_access_level >= ? AND visible = ?",
            new[] { "500", "1" },
            null);

        if (cursor?.MoveToFirst() == true)
        {
            return cursor.GetInt(cursor.GetColumnIndexOrThrow(projection[0]));
        }
        throw new InvalidOperationException("No writable calendar is available.");
    }
}

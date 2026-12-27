using System;
using HauseOfH.Model;
using Firebase.Database.Query;
namespace HauseOfH.Service;



public interface ICalendarService
{
    Task<BookMark> AddBookmark(BookMark bookmark);
    Task RemoveBookmark(string id);


    Task<List<BookMark>> GetAllBookmarks();
   


    public Task<List<BookMark>> GetBookMarksByDate(DateTime date)
    {
        throw new NotImplementedException();
    }

    public async Task<List<BookMark>> GetBookmarksByUser(string userId)
    {
        Dictionary<string, BookMark> cloudBookmarks = await FirebaseService.getInstance().db_client
            .Child("Bookmarks").Child(userId)
            .OnceSingleAsync<Dictionary<string, BookMark>>();
        if (cloudBookmarks == null)
        {
            return new List<BookMark>();
        }
        List<BookMark> bookmarks = cloudBookmarks.Values.ToList() ?? new List<BookMark>();
        bookmarks.Sort((x, y) => x.StartTime.CompareTo(y.StartTime));
        return bookmarks;
    }

    Task AddBookMarksToCalendar();


    Task UpdateBookmark(BookMark bookmark);
    Task ClearBookmarks();
}

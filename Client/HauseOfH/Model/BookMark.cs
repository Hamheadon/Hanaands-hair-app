using System;

namespace HauseOfH.Model;

public class BookMark
{
    public string Title { get; set; }
    public string ID { get; set; }

    public string Description { get; set; }


    public bool HasBeenAddedToCalendar { get; set; }

    public long StartTime { get; set; }

    public long Duration { get; set; } // Duration in minutes
    
    public Dictionary<string, object> NavigationData { get; set; } // This can be used to pass additional data when navigating to the bookmarked page
}

using System;

namespace HauseOfH.Model;

public class Appointment
{
    public string ID { get; set; }
    public string CustomerID { get; set; }
    public string HairDoID { get; set; }

    public string BookmarkID { get; set; } // For bookmarks
    public long StartTime { get; set; }

    public long EndTime { get; set; }

    public float PricePaid { get; set; }
}

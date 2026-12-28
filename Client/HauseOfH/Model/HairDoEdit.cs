namespace HauseOfH.Model;

internal static class HairDoEdit
{
    internal static HairDo Build(HairDo original, string name, string description, float price,
        long duration, string category)
    {
        return new HairDo
        {
            ID = original.ID,
            Name = name,
            Description = description,
            Price = price,
            Duration = duration,
            Category = category
        };
    }
}

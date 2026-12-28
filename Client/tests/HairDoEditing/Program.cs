using HauseOfH.Model;

var original = new HairDo
{
    ID = "hairdo-1",
    Name = "Old",
    Description = "Old description",
    Price = 10,
    Duration = 30,
    Category = "Old category"
};

var updated = HairDoEdit.Build(original, "New", "New description", 25, 90, "New category");
Check(updated.ID == "hairdo-1", "Editing replaced the HairDo ID");
Check(updated.Name == "New" && updated.Description == "New description" &&
      updated.Price == 25 && updated.Duration == 90 && updated.Category == "New category",
    "Editing did not apply all updated fields");
Check(original.Name == "Old", "Editing mutated the original catalogue entry");

var created = HairDoEdit.Build(new HairDo(), "Create", "Description", 20, 60, "Category");
Check(string.IsNullOrEmpty(created.ID), "A new HairDo unexpectedly inherited an ID");
Console.WriteLine("HairDo editing regressions passed");

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

namespace HauseOfH.Model
{
    public class HairDo
    {
        public string ID { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public float Price { get; set; }
        public long Duration { get; set; }
        public string Category { get; set; } = "";
    }
}

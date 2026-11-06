namespace Showcase.Api;

public sealed record CatalogItem(string Id, string Name, string Description);

public static class Catalog
{
    public static IReadOnlyList<CatalogItem> Items { get; } =
    [
        new("aurora", "Aurora notebook", "A synthetic reusable notebook with 80 erasable pages, priced at 18 demo credits."),
        new("harbor", "Harbor desk lamp", "A synthetic adjustable desk lamp with warm and cool light, priced at 42 demo credits."),
        new("summit", "Summit flask", "A synthetic 750 ml insulated flask, priced at 26 demo credits.")
    ];

    public static IEnumerable<CatalogItem> Lookup(string query) => Items.Where(item =>
        $"{item.Id} {item.Name} {item.Description}".Contains(query, StringComparison.OrdinalIgnoreCase));
}

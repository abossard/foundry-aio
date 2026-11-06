using System.Text.Json.Nodes;

namespace Showcase.Api;

public sealed class SearchService(AzureRest rest, ShowcaseOptions options)
{
    private const string ApiVersion = "api-version=2024-07-01";
    private string IndexUrl => $"{options.SearchEndpoint}/indexes/{Uri.EscapeDataString(options.SearchIndex)}";

    public async Task EnsureAsync(CancellationToken cancellationToken)
    {
        await rest.SendAsync(HttpMethod.Put, $"{IndexUrl}?{ApiVersion}", AzureRest.SearchScope, IndexDefinition(options.SearchIndex),
            cancellationToken);
        var indexed = await rest.SendAsync(HttpMethod.Post, $"{IndexUrl}/docs/index?{ApiVersion}", AzureRest.SearchScope,
            CatalogUpload(Catalog.Items), cancellationToken);
        if (indexed["value"] is not JsonArray results || results.Any(result => result?["status"]?.GetValue<bool>() != true))
            throw new InvalidDataException("One or more catalog documents failed indexing.");
    }

    public static JsonObject IndexDefinition(string name) => new()
    {
        ["name"] = name,
        ["fields"] = new JsonArray(
            new JsonObject { ["name"] = "id", ["type"] = "Edm.String", ["key"] = true, ["filterable"] = true },
            new JsonObject { ["name"] = "name", ["type"] = "Edm.String", ["searchable"] = true },
            new JsonObject { ["name"] = "description", ["type"] = "Edm.String", ["searchable"] = true })
    };

    public static JsonObject CatalogUpload(IEnumerable<CatalogItem> items) => new()
    {
        ["value"] = new JsonArray(items.Select(item => (JsonNode)new JsonObject
        {
            ["@search.action"] = "mergeOrUpload", ["id"] = item.Id, ["name"] = item.Name, ["description"] = item.Description
        }).ToArray())
    };
}

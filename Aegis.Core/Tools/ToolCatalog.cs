using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>
/// Marvin's tool list (name + description + schema), written to tool-catalog.json at startup. It's the ground truth
/// the local-brain work runs on — the eval harness offers exactly these tools (as dry-run fakes) and the tool-picker
/// training data is generated against them — so a renamed tool or changed schema can never drift out of sync.
/// </summary>
public static class ToolCatalog
{
    public sealed record Entry(string Name, string Description, JsonElement InputSchema);

    public const string FileName = "tool-catalog.json";

    public static IReadOnlyList<Entry> From(ToolRegistry tools) =>
        tools.All.Select(t => new Entry(t.Name, t.Description, JsonSerializer.SerializeToElement(t.InputSchema))).ToList();

    public static void Write(ToolRegistry tools, string dir) =>
        File.WriteAllText(Path.Combine(dir, FileName),
            JsonSerializer.Serialize(From(tools), new JsonSerializerOptions { WriteIndented = true }));

    public static IReadOnlyList<Entry> Read(string path) =>
        JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path)) ?? [];
}

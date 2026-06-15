using System.Text.Json;
using Aegis.Core.Memory;

namespace Aegis.Core.Tools;

public interface ITool
{
    string Name { get; }
    string Description { get; }

    /// <summary>JSON Schema for the tool input, serialized as-is into the request.</summary>
    object InputSchema { get; }

    Task<string> ExecuteAsync(JsonElement input);
}

public sealed class ToolRegistry(MemoryStore? memory = null)
{
    private readonly Dictionary<string, ITool> _tools = new();

    // Registration order is preserved so the serialized tools array is
    // byte-stable across requests (prompt caching is a prefix match).
    public List<ITool> All { get; } = [];

    public void Register(ITool tool)
    {
        _tools[tool.Name] = tool;
        All.Add(tool);
    }

    public async Task<(string Result, bool IsError)> ExecuteAsync(string name, JsonElement input)
    {
        if (!_tools.TryGetValue(name, out var tool))
            return ($"Unknown tool '{name}'.", true);
        try
        {
            var result = await tool.ExecuteAsync(input);
            // TASK-17: the action log is written automatically by the executor,
            // enabling later recall ("close what I opened earlier").
            memory?.LogAction(name, input.GetRawText(), ok: true);
            return (result, false);
        }
        catch (Exception ex)
        {
            memory?.LogAction(name, input.GetRawText(), ok: false);
            return (ex.Message, true);
        }
    }
}

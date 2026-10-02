using System.Text.Json;
using Aegis.Core.Api;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.Core.Diag;

/// <summary>
/// TASK-T1: lets the brain answer "how are you running?" with REAL metrics. Read-only —
/// it reports Marvin's own health and never changes any behaviour as a result.
/// </summary>
public sealed class SelfReportTool(DiagnosticsStore diag, MemoryStore memory, UsageLogger usage) : ITool
{
    public string Name => "self_report";
    public string Description =>
        "Report Marvin's own health and performance for today: command count, failures (and which tools), " +
        "response latency and its trend vs yesterday, token spend, wake-word activity, desktop-vs-remote usage, " +
        "uptime and crashes. Use when asked things like 'how are you running?', 'how's your health/diagnostics?', " +
        "'have you been slow/failing?'. Reporting only — it never changes how Marvin behaves.";
    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input) =>
        Task.FromResult(DiagnosticsReport.Build(diag, memory, usage));
}

namespace Aegis.Core.Api;

/// <summary>
/// TASK-14 local soft cap. The hard cap lives in the Anthropic Console ($10/month).
/// Over budget => shorter max_tokens and a context note so the assistant says so
/// instead of dying silently.
/// </summary>
public sealed class SpendGuard(UsageLogger usage)
{
    // Raised for the Sonnet brain — the goal is great output, not the cheapest. Output is billed per token
    // USED, so short replies still cost little; the cap only guards against a runaway day. (Hard cap still
    // lives in the Anthropic Console.)
    public decimal DailyBudgetUsd { get; init; } = 4.00m;

    public bool IsOverDailyBudget => usage.CostToday() >= DailyBudgetUsd;

    // Even over budget, keep enough room to finish a real answer / a batch of tool calls (a truncated
    // tool_use turn poisons the history). Under budget, generous headroom for tool-heavy turns.
    public int MaxTokens => IsOverDailyBudget ? 1024 : 4096;
}

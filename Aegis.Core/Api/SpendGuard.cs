namespace Aegis.Core.Api;

/// <summary>
/// TASK-14 local soft cap. The hard cap lives in the Anthropic Console ($10/month).
/// Over budget => shorter max_tokens and a context note so the assistant says so
/// instead of dying silently.
/// </summary>
public sealed class SpendGuard(UsageLogger usage)
{
    public decimal DailyBudgetUsd { get; init; } = 0.50m;

    public bool IsOverDailyBudget => usage.CostToday() >= DailyBudgetUsd;

    // 2048 leaves room for a batch of tool calls (e.g. adding a whole week's schedule at once) without
    // truncating mid-turn — a truncated tool_use turn used to poison the history. Output is billed per
    // token USED, so short answers cost the same as before; only genuinely long/tool-heavy turns use more.
    public int MaxTokens => IsOverDailyBudget ? 256 : 2048;
}

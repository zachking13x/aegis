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

    public int MaxTokens => IsOverDailyBudget ? 256 : 1024;
}

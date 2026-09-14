using Aegis.Core.Reminders;

namespace Aegis.Tests;

public class ReminderTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 14, 0, 0); // Mon 2:00 PM

    [Fact] public void In_minutes() => Assert.Equal(Now.AddMinutes(20), SetReminderTool.ParseWhen("in 20 minutes", Now));
    [Fact] public void In_min_short() => Assert.Equal(Now.AddMinutes(5), SetReminderTool.ParseWhen("in 5 min", Now));
    [Fact] public void In_hours() => Assert.Equal(Now.AddHours(2), SetReminderTool.ParseWhen("in 2 hours", Now));
    [Fact] public void In_days() => Assert.Equal(Now.AddDays(3), SetReminderTool.ParseWhen("in 3 days", Now));

    [Fact]
    public void At_pm_later_today()
        => Assert.Equal(new DateTime(2026, 6, 15, 15, 0, 0), SetReminderTool.ParseWhen("at 3pm", Now));

    [Fact]
    public void At_2430_clock()
        => Assert.Equal(new DateTime(2026, 6, 15, 15, 30, 0), SetReminderTool.ParseWhen("at 15:30", Now));

    [Fact]
    public void Bare_past_time_rolls_to_tomorrow()
        => Assert.Equal(new DateTime(2026, 6, 16, 9, 0, 0), SetReminderTool.ParseWhen("at 9am", Now)); // 9am already passed

    [Fact]
    public void Tomorrow_with_time()
        => Assert.Equal(new DateTime(2026, 6, 16, 9, 0, 0), SetReminderTool.ParseWhen("tomorrow at 9am", Now));

    [Fact]
    public void Tomorrow_no_time_defaults_9am()
        => Assert.Equal(new DateTime(2026, 6, 16, 9, 0, 0), SetReminderTool.ParseWhen("tomorrow", Now));

    [Theory]
    [InlineData("")]
    [InlineData("whenever")]
    [InlineData("at 25:00")]
    public void Unparseable_returns_null(string when) => Assert.Null(SetReminderTool.ParseWhen(when, Now));

    [Fact]
    public void CancelMatching_by_text_and_all()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aegis-rem-{Guid.NewGuid():N}.db");
        try
        {
            using var store = new ReminderStore(path);
            store.Add("pay rent", DateTime.UtcNow.AddHours(2));
            store.Add("call mom", DateTime.UtcNow.AddHours(3));

            var byText = store.CancelMatching("rent");
            Assert.Equal(new[] { "pay rent" }, byText);
            Assert.Single(store.Pending()); // only "call mom" left

            var all = store.CancelMatching("");
            Assert.Equal(new[] { "call mom" }, all);
            Assert.Empty(store.Pending());
        }
        finally { try { File.Delete(path); } catch { } }
    }
}

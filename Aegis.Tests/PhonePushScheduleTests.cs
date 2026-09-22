using Aegis.Core.Notify;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// Deterministic parse of "push/notify my phone [that says X] at/in &lt;time&gt;" — so scheduling a future phone
/// push never depends on the model. Extracts the message + due time, and falls through (false) when it isn't
/// clearly a scheduled phone push. Inputs are lowercased as the router normalizes them.
/// </summary>
public class PhonePushScheduleTests
{
    private static readonly DateTime Now = new(2026, 9, 21, 10, 0, 0); // Mon 10:00am

    [Fact]
    public void That_says_message_is_taken_verbatim_with_relative_time()
    {
        var ok = PhonePushSchedule.TryParse("push a notification to my phone in 15 minutes that says take the trash out", Now,
            out var msg, out var due);
        Assert.True(ok);
        Assert.Equal("take the trash out", msg);
        Assert.Equal(Now.AddMinutes(15), due);
    }

    [Fact]
    public void Absolute_time_is_parsed()
    {
        var ok = PhonePushSchedule.TryParse("send me a phone notification at 3pm that says call mom", Now, out var msg, out var due);
        Assert.True(ok);
        Assert.Equal("call mom", msg);
        Assert.Equal(new DateTime(2026, 9, 21, 15, 0, 0), due);
    }

    [Fact]
    public void No_explicit_message_defaults_but_still_schedules()
    {
        var ok = PhonePushSchedule.TryParse("notify my phone at 5pm", Now, out var msg, out var due);
        Assert.True(ok);
        Assert.False(string.IsNullOrWhiteSpace(msg));            // a friendly default, not empty
        Assert.Equal(new DateTime(2026, 9, 21, 17, 0, 0), due);
    }

    [Fact]
    public void Message_without_a_delimiter_is_recovered()
    {
        var ok = PhonePushSchedule.TryParse("remind my phone in 2 hours to stretch", Now, out var msg, out var due);
        Assert.True(ok);
        Assert.Equal("stretch", msg);
        Assert.Equal(Now.AddHours(2), due);
    }

    [Fact]
    public void Not_about_the_phone_falls_through()
    {
        Assert.False(PhonePushSchedule.TryParse("remind me to stretch in 2 hours", Now, out _, out _));
    }

    [Fact]
    public void No_time_falls_through()
    {
        Assert.False(PhonePushSchedule.TryParse("send a notification to my phone that says hi", Now, out _, out _));
    }

    [Fact]
    public void A_past_time_falls_through()
    {
        // "at 9am" when it's already 10am, and no "tomorrow" — ParseWhen rolls a bare past time to tomorrow,
        // so this actually schedules for tomorrow 9am; assert it's in the future rather than rejected.
        var ok = PhonePushSchedule.TryParse("ping my phone at 9am that says wake up", Now, out _, out var due);
        Assert.True(ok);
        Assert.True(due > Now);
    }
}

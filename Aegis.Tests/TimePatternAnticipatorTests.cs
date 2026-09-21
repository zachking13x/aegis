using Aegis.Core.Proactive;
using Xunit;
using L = Aegis.Core.Proactive.TimePatternAnticipator.Launch;

namespace Aegis.Tests;

/// <summary>
/// Time-of-day anticipation from launch history: an app habitually opened around this hour on several distinct
/// days is offered; a one-off burst, an off-hour app, or something already opened today is not.
/// </summary>
public class TimePatternAnticipatorTests
{
    private static DateTime At(int daysAgo, int hour) => DateTime.Today.AddDays(-daysAgo).AddHours(hour);

    [Fact]
    public void Habitual_app_at_this_hour_is_offered()
    {
        var now = DateTime.Today.AddHours(9); // 9am
        var history = new List<L>
        {
            new("Discord", At(1, 9)), new("Discord", At(2, 9)), new("Discord", At(3, 8)), // 3 distinct days ~9am
        };
        Assert.Equal("Discord", new TimePatternAnticipator().Predict(history, now, new HashSet<string>()));
    }

    [Fact]
    public void A_one_off_burst_does_not_qualify()
    {
        var now = DateTime.Today.AddHours(9);
        // Opened 4 times but all on the SAME day → 1 distinct day < the 3-day minimum.
        var history = new List<L>
        {
            new("Solitaire", At(2, 9)), new("Solitaire", At(2, 9)), new("Solitaire", At(2, 9)), new("Solitaire", At(2, 9)),
        };
        Assert.Null(new TimePatternAnticipator().Predict(history, now, new HashSet<string>()));
    }

    [Fact]
    public void An_app_from_a_different_hour_is_not_offered()
    {
        var now = DateTime.Today.AddHours(9);
        var history = new List<L>
        {
            new("Steam", At(1, 20)), new("Steam", At(2, 21)), new("Steam", At(3, 20)), // evening habit, not 9am
        };
        Assert.Null(new TimePatternAnticipator().Predict(history, now, new HashSet<string>()));
    }

    [Fact]
    public void Already_opened_today_is_excluded()
    {
        var now = DateTime.Today.AddHours(9);
        var history = new List<L>
        {
            new("Discord", At(1, 9)), new("Discord", At(2, 9)), new("Discord", At(3, 9)),
        };
        var openedToday = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Discord" };
        Assert.Null(new TimePatternAnticipator().Predict(history, now, openedToday));
    }

    [Fact]
    public void Strongest_habit_wins_when_two_qualify()
    {
        var now = DateTime.Today.AddHours(9);
        var history = new List<L>
        {
            new("Discord", At(1, 9)), new("Discord", At(2, 9)), new("Discord", At(3, 9)),               // 3 days
            new("Slack", At(1, 9)), new("Slack", At(2, 9)), new("Slack", At(3, 9)), new("Slack", At(4, 9)), // 4 days
        };
        Assert.Equal("Slack", new TimePatternAnticipator().Predict(history, now, new HashSet<string>()));
    }

    [Fact]
    public void Window_wraps_around_midnight()
    {
        var now = DateTime.Today.AddHours(23); // 11pm; ±1h window covers 22,23,0
        var history = new List<L>
        {
            new("Netflix", At(1, 0)), new("Netflix", At(2, 22)), new("Netflix", At(3, 23)),
        };
        Assert.Equal("Netflix", new TimePatternAnticipator().Predict(history, now, new HashSet<string>()));
    }
}

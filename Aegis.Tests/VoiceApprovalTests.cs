using Aegis.Core;
using Aegis.Core.Confirm;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// Spoken approval: only the very next utterance answers, only a clear yes approves, it's bound to one action, used
/// once, and expires. Plus conversation mode's filter for what an open mic hears when nobody's talking to it.
/// </summary>
public class VoiceApprovalTests
{
    private static readonly DateTime T0 = new(2026, 10, 16, 12, 0, 0, DateTimeKind.Utc);
    private static ActionPayload P(string title) => new("screen_action", title, [new ActionField("Target", title)], null, Irreversible: true);

    [Theory]
    [InlineData("yes")] [InlineData("Yes.")] [InlineData("yeah")] [InlineData("Yep, go ahead")] [InlineData("do it")]
    [InlineData("okay")] [InlineData("Sure!")] [InlineData("confirm")] [InlineData("yes please")]
    public void Clear_yeses(string s) => Assert.True(VoiceApproval.Affirmative(s));

    [Theory]
    [InlineData("no")] [InlineData("Nope.")] [InlineData("don't")] [InlineData("cancel that")] [InlineData("wait")]
    [InlineData("no, yes")] [InlineData("hold on")]
    public void Clear_nos(string s) { Assert.True(VoiceApproval.Negative(s)); Assert.False(VoiceApproval.Affirmative(s)); }

    [Theory]
    [InlineData("what's the weather")] [InlineData("maybe")] [InlineData("yesterday was fun")] [InlineData("yesss no")]
    public void Not_a_yes(string s) => Assert.False(VoiceApproval.Affirmative(s));

    [Fact]
    public void Yes_approves_once_for_that_action()
    {
        var v = new VoiceApproval();
        v.Ask(P("Click Delete"), T0);
        Assert.True(v.Hear("yes", T0.AddSeconds(5)));
        Assert.False(v.TryConsume(P("Click Something else"), T0.AddSeconds(6)));
        Assert.True(v.TryConsume(P("Click Delete"), T0.AddSeconds(6)));
        Assert.False(v.TryConsume(P("Click Delete"), T0.AddSeconds(7)));
    }

    [Fact]
    public void Any_other_reply_drops_the_question_so_a_later_yes_cant_approve()
    {
        var v = new VoiceApproval();
        v.Ask(P("Click Delete"), T0);
        Assert.Null(v.Hear("what time is it", T0.AddSeconds(3)));
        Assert.Null(v.Hear("yes", T0.AddSeconds(10)));
        Assert.False(v.TryConsume(P("Click Delete"), T0.AddSeconds(11)));
    }

    [Fact]
    public void No_declines()
    {
        var v = new VoiceApproval();
        v.Ask(P("Click Delete"), T0);
        Assert.False(v.Hear("no", T0.AddSeconds(2)));
        Assert.False(v.TryConsume(P("Click Delete"), T0.AddSeconds(3)));
    }

    [Fact]
    public void A_late_answer_or_a_stale_approval_expires()
    {
        var v = new VoiceApproval();
        v.Ask(P("Click Delete"), T0);
        Assert.Null(v.Hear("yes", T0.AddMinutes(3)));         // answered too late
        v.Ask(P("Click Delete"), T0);
        v.Hear("yes", T0.AddSeconds(5));
        Assert.False(v.TryConsume(P("Click Delete"), T0.AddMinutes(4)));   // approved, but used far too late
    }

    [Theory]
    [InlineData("Thank you.")] [InlineData("you")] [InlineData("Thanks for watching!")] [InlineData("that's all")]
    [InlineData("hmm")] [InlineData(".")] [InlineData("Sounds good.")]
    public void Idle_chatter_ends_a_conversation_quietly(string s) => Assert.True(ConversationController.IsIdleChatter(s));

    [Theory]
    [InlineData("yes")] [InlineData("yeah")] [InlineData("okay")] [InlineData("open spotify")] [InlineData("what about tomorrow")]
    public void Real_follow_ups_are_not_chatter(string s) => Assert.False(ConversationController.IsIdleChatter(s));
}

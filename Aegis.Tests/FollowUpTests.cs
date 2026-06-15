using Aegis.Core;

namespace Aegis.Tests;

public class FollowUpTests
{
    [Theory]
    [InlineData("Launch your usual setup?", true)]
    [InlineData("Want me to continue? ", true)]   // trailing space tolerated
    [InlineData("Okay, done.", false)]
    [InlineData("Opening Spotify.", false)]
    [InlineData("", false)]
    public void EndsWithQuestion_only_flags_actual_questions(string reply, bool expected)
        => Assert.Equal(expected, ConversationController.EndsWithQuestion(reply));
}

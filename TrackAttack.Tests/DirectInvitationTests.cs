using TrackAttack.Multiplayer;

namespace TrackAttack.Tests;

public sealed class DirectInvitationTests
{
    [Fact]
    public void ReadsSharedInvitationWithDifferentLineEndingsAndExtraText()
    {
        var original = new DirectInvitation("192.168.1.25", 45821, new string('A', 64), new string('b', 64));
        var text = "Please join us!\r\n" + original.Format().Replace("Port:", "port:").Replace("\n", "\r\n") + "\r\nThanks!";
        Assert.True(DirectInvitation.TryParse(text, out var parsed, out var error), error);
        Assert.Equal(original, parsed);
    }

    [Fact]
    public void RejectsMissingInvalidAndDuplicateDetails()
    {
        var original = new DirectInvitation("192.168.1.25", 45821, new string('A', 64), new string('B', 64)).Format();
        foreach (var text in new[]
        {
            "",
            original.Replace("192.168.1.25", "::1"),
            original.Replace("Port: 45821", "Port: 65536"),
            original.Replace(new string('A', 64), new string('G', 64)),
            original.Replace(new string('B', 64), "short"),
            original + "\nport: 45821"
        })
        {
            Assert.False(DirectInvitation.TryParse(text, out var parsed, out var error));
            Assert.Null(parsed);
            Assert.NotEmpty(error);
        }
    }
}

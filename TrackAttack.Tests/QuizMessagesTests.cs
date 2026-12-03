using System.IO;
using System.Text;
using TrackAttack.Multiplayer;

namespace TrackAttack.Tests;

public sealed class QuizMessagesTests
{
    [Fact]
    public void GuestIdentityAcceptsOptionalNameAndRejectsInvalidInput()
    {
        Assert.Equal("Player", QuizMessages.ReadGuestIdentity(QuizMessages.Serialize(new GuestIdentity(" Player "))).Name);
        Assert.Equal("", QuizMessages.ReadGuestIdentity(QuizMessages.Serialize(new GuestIdentity(""))).Name);
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadGuestIdentity(
            QuizMessages.Serialize(new GuestIdentity(new string('x', QuizMessages.MaximumGuestNameLength + 1)))));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadGuestIdentity(
            QuizMessages.Serialize(new GuestIdentity("a\nb"))));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadGuestIdentity(Encoding.UTF8.GetBytes("{}")));
    }

    [Fact]
    public void GuessIncludesSongEpochAndRejectsOversizedInput()
    {
        var guess = new GuestGuess(42, 0, 1, "Example") { QuizId = Guid.NewGuid() };
        Assert.Equal(guess, QuizMessages.ReadGuess(QuizMessages.Serialize(guess)));
        Assert.Throws<InvalidDataException>(() =>
            QuizMessages.ReadGuess(QuizMessages.Serialize(guess with { Text = new string('a', QuizMessages.MaximumGuessLength + 1) })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadGuess(QuizMessages.Serialize(guess with { QuizId = Guid.Empty })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadGuess(Encoding.UTF8.GetBytes("{}")));
    }

    [Fact]
    public void StateRejectsInvalidSongNumber()
    {
        var state = new GuestQuizState(1, 0, 0, 2, 1, 20, 0, 0, false, 0, "Guess", true, false, [], [],
            "Quiz", 1, 0, 15, 20, 200, -1, -1, -1, -1, false, 0, false, 0, false, false) { QuizId = Guid.NewGuid() };
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadState(QuizMessages.Serialize(state)));
    }

    [Fact]
    public void StateValidatesGridDeltasAndPlayback()
    {
        var state = new GuestQuizState(1, 0, 0, 1, 3, 20, 0, 0, false, 0, "Guess", true, false,
            [new GuestSongRow(1, "", "", "Playing")], [], "Quiz", 2, 1, 15, 21, 200,
            -1, 2, -1, 1, true, 3, true, 0.5, false, false) { QuizId = Guid.NewGuid() };
        var roundTrip = QuizMessages.ReadState(QuizMessages.Serialize(state));
        Assert.Equal(state.Rows, roundTrip.Rows);
        Assert.Equal(21, roundTrip.SongPositionSeconds);
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadState(QuizMessages.Serialize(
            state with { Rows = [new GuestSongRow(4, "", "", "")] })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadState(QuizMessages.Serialize(
            state with { Rows = [state.Rows[0], state.Rows[0]] })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadState(QuizMessages.Serialize(
            state with { ClipDurationSeconds = -1 })));
    }

    [Fact]
    public void ResultsAndQuizStartRejectIncompleteOrMalformedMessages()
    {
        var id = Guid.NewGuid();
        Assert.Equal(id, QuizMessages.ReadStarting(QuizMessages.Serialize(new GuestQuizStarting(id))).QuizId);
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadStarting(QuizMessages.Serialize(new GuestQuizStarting(Guid.Empty))));
        var row = new GuestResultRow(1, "Title", "Artist", "Title", "", "1", "", "", "Correct");
        Assert.Equal(row, Assert.Single(QuizMessages.ReadResultRows(QuizMessages.Serialize(new[] { row }))));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadResultRows(QuizMessages.Serialize(new[] { row with { Status = "Invalid" } })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadResultRows(QuizMessages.Serialize(Array.Empty<GuestResultRow>())));
        var summary = new GuestQuizResults(1, 100, 5, false, 1, 20, false, false, 1);
        Assert.Equal(summary, QuizMessages.ReadResults(QuizMessages.Serialize(summary)));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadResults(QuizMessages.Serialize(summary with { RowCount = 0 })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadResults(Encoding.UTF8.GetBytes("{}")));
    }
}

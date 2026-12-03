using System.IO;
using System.Text;
using TrackAttack.Multiplayer;

namespace TrackAttack.Tests;

public sealed class QuizMessagesTests
{
    [Fact]
    public void CountdownMessagesAreBoundedAndScopedToTheQuiz()
    {
        var countdown = new GuestCountdown(Guid.NewGuid(), 3, true);
        Assert.Equal(countdown, QuizMessages.ReadCountdown(QuizMessages.Serialize(countdown)));
        Assert.Equal(0, QuizMessages.ReadCountdown(QuizMessages.Serialize(countdown with { Seconds = 0 })).Seconds);
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadCountdown(QuizMessages.Serialize(countdown with { Seconds = 31 })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadCountdown(QuizMessages.Serialize(countdown with { Seconds = -1 })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadCountdown(QuizMessages.Serialize(countdown with { QuizId = Guid.Empty })));
    }

    [Fact]
    public void CompetitiveActionsRejectMalformedOrStaleIdentifiers()
    {
        var id = Guid.NewGuid();
        var request = new GuestActionRequest(id, 1, 2, HeadToHeadAction.Hint);
        Assert.Equal(request, QuizMessages.ReadActionRequest(QuizMessages.Serialize(request)));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadActionRequest(
            QuizMessages.Serialize(request with { Action = (HeadToHeadAction)0 })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadActionRequest(
            QuizMessages.Serialize(request with { SongEpoch = 0 })));
        var response = new GuestActionResponse(id, 1, Guid.NewGuid(), true);
        Assert.Equal(response, QuizMessages.ReadActionResponse(QuizMessages.Serialize(response)));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadActionResponse(
            QuizMessages.Serialize(response with { RequestId = Guid.Empty })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadActionResponse(
            QuizMessages.Serialize(response with { Approved = null })));
    }

    [Fact]
    public void CompetitiveStateRejectsInvalidScoresAndDecisions()
    {
        var pending = new GuestPendingDecision(Guid.NewGuid(), 1, false, HeadToHeadAction.Hint);
        var competition = new GuestCompetitionState(1.5, 0.5, true, false, false, false, true, pending)
            { HostName = "Alice", GuestName = "Bob", HostVotedToPass = true };
        var state = new GuestQuizState(1, 0, 0, 1, 1, 20, 0, 0, false, 0, "Guess", false, true,
            [], [], "Quiz", 1, 0, 15, 20, 200, -1, -1, -1, 1, false, 0, false, 0, false, true)
            { QuizId = Guid.NewGuid(), Competition = competition };
        Assert.Equal(competition, QuizMessages.ReadState(QuizMessages.Serialize(state)).Competition);
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadState(QuizMessages.Serialize(
            state with { Competition = competition with { GuestPoints = -1 } })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadState(QuizMessages.Serialize(
            state with { Competition = competition with { Pending = pending with { SongEpoch = 2 } } })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadState(QuizMessages.Serialize(
            state with { Competition = competition with { Pending = pending with { Action = HeadToHeadAction.Pass } } })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadState(QuizMessages.Serialize(
            state with { Competition = competition with { HostName = new string('x', 129) } })));
    }

    [Fact]
    public void HintArtworkIsBoundedAndScopedToTheQuizAndSong()
    {
        var artwork = new GuestHintArtwork(Guid.NewGuid(), 3, 0, [1, 2, 3]);
        var read = QuizMessages.ReadHintArtwork(QuizMessages.Serialize(artwork));
        Assert.Equal(artwork.QuizId, read.QuizId);
        Assert.Equal(artwork.SongEpoch, read.SongEpoch);
        Assert.Equal(artwork.Image, read.Image);
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadHintArtwork(QuizMessages.Serialize(
            artwork with { Image = new byte[QuizMessages.MaximumArtworkBytes + 1] })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadHintArtwork(QuizMessages.Serialize(
            artwork with { HintIndex = 50 })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadHintArtwork(QuizMessages.Serialize(
            artwork with { QuizId = Guid.Empty })));
    }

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
        var competition = new GuestCompetitionResult(1, 2, true) { HostName = "Alice", GuestName = "Bob" };
        Assert.Equal(competition, QuizMessages.ReadResults(QuizMessages.Serialize(summary with { Competition = competition })).Competition);
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadResults(QuizMessages.Serialize(
            summary with { Competition = competition with { GuestName = "invalid\nname" } })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadResults(QuizMessages.Serialize(summary with { RowCount = 0 })));
        Assert.Throws<InvalidDataException>(() => QuizMessages.ReadResults(Encoding.UTF8.GetBytes("{}")));
    }
}

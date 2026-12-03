using TrackAttack.Engine;
using TrackAttack.Multiplayer;

namespace TrackAttack.Services;

/// <summary>Rejects guest input for a different song or an impossible answer revision.</summary>
public sealed class CooperativeGuessGuard
{
    public long SongEpoch { get; private set; }
    public long AnswerRevision { get; private set; }

    public void NextSong()
    {
        SongEpoch++;
        AnswerRevision = 0;
    }

    public void AnswerAccepted() => AnswerRevision++;

    public bool CanSubmit(GuestGuess guess)
        => guess.SongEpoch == SongEpoch && guess.AnswerRevision <= AnswerRevision;

    public bool Submit(QuizEngine engine, GuestGuess guess)
    {
        if (!CanSubmit(guess))
            return false;
        engine.SubmitGuess(guess.Text);
        return true;
    }
}

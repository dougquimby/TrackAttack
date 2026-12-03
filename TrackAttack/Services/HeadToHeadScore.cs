using TrackAttack.Models;

namespace TrackAttack.Services;

internal enum HeadToHeadAnswer { Title, Artist }

/// <summary>Tracks first-answer ownership and per-player power penalties in head-to-head play.</summary>
internal sealed class HeadToHeadScore
{
    private sealed class Slot
    {
        public HeadToHeadPlayer? Title;
        public HeadToHeadPlayer? Artist;
        public double Penalty;
    }

    private readonly Dictionary<int, Slot> slots = [];
    private readonly QuizConfig config;

    public HeadToHeadScore(QuizConfig config) => this.config = config.Clone();

    public bool TryAward(int number, HeadToHeadAnswer answer, HeadToHeadPlayer player)
    {
        if (number < 1) throw new ArgumentOutOfRangeException(nameof(number));
        if (!Enum.IsDefined(player) || !Enum.IsDefined(answer)) throw new ArgumentOutOfRangeException(nameof(player));
        if ((config.QuizMode == QuizMode.GuessArtist && answer == HeadToHeadAnswer.Title)
            || (config.QuizMode == QuizMode.GuessSongTitle && answer == HeadToHeadAnswer.Artist))
            throw new InvalidOperationException("The answer is not part of this quiz.");
        var slot = GetSlot(number);
        if (answer == HeadToHeadAnswer.Title)
        {
            if (slot.Title is not null) return false;
            slot.Title = player;
        }
        else
        {
            if (slot.Artist is not null) return false;
            slot.Artist = player;
        }
        return true;
    }

    public void AddPenalty(int number, double penalty)
    {
        if (number < 1) throw new ArgumentOutOfRangeException(nameof(number));
        if (!double.IsFinite(penalty) || penalty < 0) throw new ArgumentOutOfRangeException(nameof(penalty));
        GetSlot(number).Penalty += penalty;
    }

    public void ReplaceSong(int number)
    {
        if (number < 1) throw new ArgumentOutOfRangeException(nameof(number));
        var slot = GetSlot(number);
        slot.Title = null;
        slot.Artist = null;
    }

    public double Points(HeadToHeadPlayer player)
    {
        if (!Enum.IsDefined(player)) throw new ArgumentOutOfRangeException(nameof(player));
        return slots.Sum(pair => SlotPoints(
            new HeadToHeadSlot(pair.Key, pair.Value.Title, pair.Value.Artist, pair.Value.Penalty), config, player));
    }

    internal static double SlotPoints(HeadToHeadSlot slot, QuizConfig config, HeadToHeadPlayer player)
    {
        var title = slot.TitleWinner == player ? config.SongTitlePoints ?? (config.QuizMode == QuizMode.GuessBoth ? 1.5 : 1) : 0;
        var artist = slot.ArtistWinner == player ? config.ArtistPoints ?? (config.QuizMode == QuizMode.GuessBoth ? 0.5 : 1) : 0;
        return Math.Max(0, title + artist - Math.Min(slot.Penalty, Math.Max(0, config.MaxPowerPenaltyPerSong)));
    }

    public HeadToHeadResult CreateResult(bool completed)
        => new(Points(HeadToHeadPlayer.Host), Points(HeadToHeadPlayer.Guest),
            slots.OrderBy(pair => pair.Key).Select(pair =>
                new HeadToHeadSlot(pair.Key, pair.Value.Title, pair.Value.Artist, pair.Value.Penalty)).ToList(),
            completed);

    private Slot GetSlot(int number)
    {
        if (!slots.TryGetValue(number, out var slot))
            slots.Add(number, slot = new Slot());
        return slot;
    }
}

using System.Text.Json;

namespace TrackAttack.Multiplayer;

public sealed record GuestGuess(long SongEpoch, long AnswerRevision, long Sequence, string Text)
{
    public Guid QuizId { get; init; }
}
public sealed record GuestIdentity(string Name);
public sealed record GuestQuizStarting(Guid QuizId);
public sealed record GuestCountdown(Guid QuizId, int Seconds, bool Starting);
public enum HeadToHeadAction { Pass = 1, Mulligan, Extender, Reroll, Hint }
public sealed record GuestActionRequest(Guid QuizId, long SongEpoch, long Sequence, HeadToHeadAction Action);
public sealed record GuestActionResponse(Guid QuizId, long SongEpoch, Guid RequestId, bool? Approved);
public sealed record GuestPendingDecision(Guid RequestId, long SongEpoch, bool RequestedByGuest, HeadToHeadAction Action);
public sealed record GuestCompetitionState(double HostPoints, double GuestPoints,
    bool CanPass, bool CanMulligan, bool CanExtend, bool CanReroll, bool CanHint, GuestPendingDecision? Pending)
{
    public string HostName { get; init; } = string.Empty;
    public string GuestName { get; init; } = string.Empty;
    public bool HostVotedToPass { get; init; }
    public bool GuestVotedToPass { get; init; }
}
public sealed record GuestCompetitionResult(double HostPoints, double GuestPoints, bool Completed)
{
    public string HostName { get; init; } = string.Empty;
    public string GuestName { get; init; } = string.Empty;
}
public sealed record GuestHintArtwork(Guid QuizId, long SongEpoch, int HintIndex, byte[] Image);
public sealed record GuestSongRow(int Number, string Title, string Artist, string Status);
public sealed record GuestResultRow(int Number, string Title, string Artist, string Guess, string ArtistGuess,
    string Points, string QuickBonus, string StarBonus, string Status)
{
    public string TitleWinner { get; init; } = string.Empty;
    public string ArtistWinner { get; init; } = string.Empty;
}
public sealed record GuestQuizResults(double Points, double Percentage, int Stars, bool GoldStars,
    double StarProgress, int DurationSeconds, bool QuickBonusEnabled, bool StarBonusEnabled, int RowCount)
{
    public GuestCompetitionResult? Competition { get; init; }
}
public sealed record GuestQuizState(
    long SongEpoch,
    long AnswerRevision,
    long AcceptedGuestSequence,
    int SongNumber,
    int TotalSongs,
    int RemainingSeconds,
    double Points,
    int Stars,
    bool GoldStars,
    double StarProgress,
    string Prompt,
    bool CanGuess,
    bool Paused,
    GuestSongRow[] Rows,
    string[] Hints,
    string QuizTitle,
    int GridGroups,
    int ClipPositionSeconds,
    int ClipDurationSeconds,
    int SongPositionSeconds,
    int SongDurationSeconds,
    int Mulligans,
    int Extenders,
    int Rerolls,
    int HintsRemaining,
    bool StreakEnabled,
    int Streak,
    bool StarPowerActive,
    double StarPowerBonus,
    bool TimerFrozen,
    bool ClipPaused)
{
    public Guid QuizId { get; init; }
    public GuestCompetitionState? Competition { get; init; }
}

public static class QuizMessages
{
    public const int MaximumGuessLength = 512;
    public const int MaximumGuestNameLength = 128;
    public const int MaximumResultRows = 20000;
    public const int MaximumArtworkBytes = 44 * 1024;

    public static byte[] Serialize<T>(T message) => JsonSerializer.SerializeToUtf8Bytes(message);

    public static bool IsValidGuestName(string name)
        => name.Length <= MaximumGuestNameLength && !name.Any(char.IsControl);

    public static GuestIdentity ReadGuestIdentity(byte[] payload)
    {
        GuestIdentity? identity;
        try { identity = JsonSerializer.Deserialize<GuestIdentity>(payload); }
        catch (JsonException exception) { throw new InvalidDataException("Invalid guest identity.", exception); }
        if (identity?.Name is null || !IsValidGuestName(identity.Name))
            throw new InvalidDataException("Invalid guest identity.");
        return identity with { Name = identity.Name.Trim() };
    }

    public static GuestGuess ReadGuess(byte[] payload)
    {
        GuestGuess? guess;
        try { guess = JsonSerializer.Deserialize<GuestGuess>(payload); }
        catch (JsonException exception) { throw new InvalidDataException("Invalid guest guess.", exception); }
        if (guess is null || guess.QuizId == Guid.Empty || guess.SongEpoch < 1 || guess.AnswerRevision < 0 || guess.Sequence < 1
            || guess.Text is null || guess.Text.Length > MaximumGuessLength)
            throw new InvalidDataException("Invalid guest guess.");
        return guess;
    }

    public static GuestActionRequest ReadActionRequest(byte[] payload)
    {
        GuestActionRequest? request;
        try { request = JsonSerializer.Deserialize<GuestActionRequest>(payload); }
        catch (JsonException exception) { throw new InvalidDataException("Invalid action request.", exception); }
        if (request is null || request.QuizId == Guid.Empty || request.SongEpoch < 1 || request.Sequence < 1
            || !Enum.IsDefined(request.Action))
            throw new InvalidDataException("Invalid action request.");
        return request;
    }

    public static GuestActionResponse ReadActionResponse(byte[] payload)
    {
        GuestActionResponse? response;
        try { response = JsonSerializer.Deserialize<GuestActionResponse>(payload); }
        catch (JsonException exception) { throw new InvalidDataException("Invalid action response.", exception); }
        if (response is null || response.QuizId == Guid.Empty || response.SongEpoch < 1
            || response.RequestId == Guid.Empty || response.Approved is null)
            throw new InvalidDataException("Invalid action response.");
        return response;
    }

    public static GuestHintArtwork ReadHintArtwork(byte[] payload)
    {
        GuestHintArtwork? artwork;
        try { artwork = JsonSerializer.Deserialize<GuestHintArtwork>(payload); }
        catch (JsonException exception) { throw new InvalidDataException("Invalid hint artwork.", exception); }
        if (artwork is null || artwork.QuizId == Guid.Empty || artwork.SongEpoch < 1
            || artwork.HintIndex is < 0 or >= 50 || artwork.Image is null
            || artwork.Image.Length is < 1 or > MaximumArtworkBytes)
            throw new InvalidDataException("Invalid hint artwork.");
        return artwork;
    }

    public static GuestQuizStarting ReadStarting(byte[] payload)
    {
        GuestQuizStarting? starting;
        try { starting = JsonSerializer.Deserialize<GuestQuizStarting>(payload); }
        catch (JsonException exception) { throw new InvalidDataException("Invalid quiz start.", exception); }
        if (starting is null || starting.QuizId == Guid.Empty)
            throw new InvalidDataException("Invalid quiz start.");
        return starting;
    }

    public static GuestCountdown ReadCountdown(byte[] payload)
    {
        GuestCountdown? countdown;
        try { countdown = JsonSerializer.Deserialize<GuestCountdown>(payload); }
        catch (JsonException exception) { throw new InvalidDataException("Invalid quiz countdown.", exception); }
        if (countdown is null || countdown.QuizId == Guid.Empty || countdown.Seconds is < 0 or > 30)
            throw new InvalidDataException("Invalid quiz countdown.");
        return countdown;
    }

    public static GuestResultRow[] ReadResultRows(byte[] payload)
    {
        GuestResultRow[]? rows;
        try { rows = JsonSerializer.Deserialize<GuestResultRow[]>(payload); }
        catch (JsonException exception) { throw new InvalidDataException("Invalid result rows.", exception); }
        if (rows is null || rows.Length is < 1 or > 32 || rows.Any(row => row is null || row.Number < 1
            || row.Title is null || row.Artist is null || row.Guess is null || row.ArtistGuess is null
            || row.Points is null || row.QuickBonus is null || row.StarBonus is null
            || row.TitleWinner is not ("" or "Host" or "Guest") || row.ArtistWinner is not ("" or "Host" or "Guest")
            || row.Status is not ("Correct" or "Partial" or "Missed" or "Mulligan")))
            throw new InvalidDataException("Invalid result rows.");
        return rows;
    }

    public static GuestQuizResults ReadResults(byte[] payload)
    {
        GuestQuizResults? results;
        try { results = JsonSerializer.Deserialize<GuestQuizResults>(payload); }
        catch (JsonException exception) { throw new InvalidDataException("Invalid quiz results.", exception); }
        if (results is null || !double.IsFinite(results.Points) || results.Points < 0
            || !double.IsFinite(results.Percentage) || results.Percentage < 0
            || results.Stars is < 0 or > 5 || !double.IsFinite(results.StarProgress)
            || results.StarProgress is < 0 or > 1 || results.DurationSeconds < 0
            || results.RowCount is < 1 or > MaximumResultRows
            || results.Competition is { } competition && (!ValidScores(competition.HostPoints, competition.GuestPoints)
                || !ValidPlayerNames(competition.HostName, competition.GuestName)))
            throw new InvalidDataException("Invalid quiz results.");
        return results;
    }

    public static GuestQuizState ReadState(byte[] payload)
    {
        GuestQuizState? state;
        try { state = JsonSerializer.Deserialize<GuestQuizState>(payload); }
        catch (JsonException exception) { throw new InvalidDataException("Invalid quiz state.", exception); }
        if (state is null || state.QuizId == Guid.Empty || state.SongEpoch < 1 || state.AnswerRevision < 0 || state.AcceptedGuestSequence < 0
            || state.SongNumber < 1 || state.TotalSongs < 1
            || state.SongNumber > state.TotalSongs || state.RemainingSeconds < 0
            || !double.IsFinite(state.Points) || state.Stars is < 0 or > 5
            || !double.IsFinite(state.StarProgress) || state.StarProgress is < 0 or > 1
            || state.Prompt is null || state.QuizTitle is null || state.Rows is null || state.Hints is null
            || state.TotalSongs > 5000 || state.Rows.Length > 32 || state.Hints.Length > 50
            || state.GridGroups is < 1 or > 4
            || state.ClipPositionSeconds < 0 || state.ClipDurationSeconds < 0
            || state.SongPositionSeconds < 0 || state.SongDurationSeconds < 0
            || state.Mulligans < -1 || state.Extenders < -1 || state.Rerolls < -1 || state.HintsRemaining < -1
            || state.Streak < 0 || !double.IsFinite(state.StarPowerBonus)
            || state.Rows.Any(row => row is null || row.Number < 1 || row.Number > state.TotalSongs
                || row.Title is null || row.Artist is null || row.Status is null)
            || state.Rows.Select(row => row.Number).Distinct().Count() != state.Rows.Length
            || state.Hints.Any(hint => hint is null)
            || state.Competition is { } competition
                && (!ValidScores(competition.HostPoints, competition.GuestPoints)
                    || !ValidPlayerNames(competition.HostName, competition.GuestName)
                    || competition.Pending is { } pending
                        && (pending.RequestId == Guid.Empty || pending.SongEpoch != state.SongEpoch
                            || !Enum.IsDefined(pending.Action) || pending.Action == HeadToHeadAction.Pass)))
            throw new InvalidDataException("Invalid quiz state.");
        return state;
    }

    private static bool ValidScores(double host, double guest)
        => double.IsFinite(host) && host >= 0 && double.IsFinite(guest) && guest >= 0;

    private static bool ValidPlayerNames(string? host, string? guest)
        => host is not null && guest is not null && IsValidGuestName(host) && IsValidGuestName(guest);
}

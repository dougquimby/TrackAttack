using TrackAttack.Engine;
using TrackAttack.Models;
using TrackAttack.Multiplayer;

namespace TrackAttack.Services;

internal enum HeadToHeadResolution { Stale, Declined, Approved, Unavailable }

/// <summary>Coordinates authoritative answer ownership and shared decisions for one match.</summary>
internal sealed class HeadToHeadCoordinator : IDisposable
{
    private readonly QuizEngine engine;
    private readonly QuizConfig config;
    private readonly HeadToHeadScore score;
    private readonly HeadToHeadConsent consent = new();
    private HeadToHeadPlayer? submittingPlayer;
    private bool executingAction;
    private int songNumber;
    private bool disposed;

    public long SongEpoch { get; private set; }
    public HeadToHeadRequest? Pending => consent.Pending;
    public bool IsExecutingAction => executingAction;
    public bool HostVotedToPass { get; private set; }
    public bool GuestVotedToPass { get; private set; }

    public HeadToHeadCoordinator(QuizEngine engine, QuizConfig config)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(config);
        if (config.TimerMode != TimerMode.PerSong || config.ClipPlaybackMode != ClipPlaybackMode.Loop
            || !config.SkipOnCorrectGuess || config.QuickGuessBonusEnabled || config.StarPowerEnabled)
            throw new ArgumentException("Head to Head requires per-song timing, looping, immediate advance, and no bonuses.", nameof(config));
        this.engine = engine;
        this.config = config.Clone();
        score = new HeadToHeadScore(config);
        engine.SongChanged += OnSongChanged;
        engine.SongCorrect += OnSongCorrect;
        engine.ArtistBonusGuessed += OnArtistGuessed;
        engine.MulliganUsed += OnMulliganUsed;
        engine.ExtenderUsed += OnExtenderUsed;
        engine.ClipRerollUsed += OnRerollUsed;
        engine.HintUsed += OnHintUsed;
    }

    public double Points(HeadToHeadPlayer player) => score.Points(player);
    public HeadToHeadResult CreateResult(bool completed) => score.CreateResult(completed);
    public bool CanRequest(HeadToHeadAction action)
        => !disposed && Pending is null && !executingAction && engine.IsRunning && !engine.IsPaused && CanUse(action);

    public bool CanVotePass(HeadToHeadPlayer player)
    {
        if (!Enum.IsDefined(player)) throw new ArgumentOutOfRangeException(nameof(player));
        return !disposed && Pending is null && !executingAction && engine.IsRunning && !engine.IsPaused
            && engine.CurrentSong is not null && !engine.IsCurrentSongCompleted
            && !(player == HeadToHeadPlayer.Host ? HostVotedToPass : GuestVotedToPass);
    }

    public bool TryVotePass(HeadToHeadPlayer player, long songEpoch)
    {
        if (songEpoch != SongEpoch || !CanVotePass(player))
            return false;
        if (player == HeadToHeadPlayer.Host) HostVotedToPass = true;
        else GuestVotedToPass = true;
        if (HostVotedToPass && GuestVotedToPass)
            engine.RetireCurrentSong();
        return true;
    }

    public void CancelGuestPassVote() => GuestVotedToPass = false;

    public bool SubmitGuess(HeadToHeadPlayer player, long songEpoch, string text)
    {
        if (!Enum.IsDefined(player)) throw new ArgumentOutOfRangeException(nameof(player));
        ArgumentNullException.ThrowIfNull(text);
        if (disposed || submittingPlayer is not null || executingAction || Pending is not null
            || songEpoch != SongEpoch || !engine.IsRunning || engine.IsPaused)
            return false;
        submittingPlayer = player;
        try { engine.SubmitGuess(text); }
        finally { submittingPlayer = null; }
        return true;
    }

    public bool TryRequest(HeadToHeadPlayer player, long songEpoch, HeadToHeadAction action,
        out HeadToHeadRequest? request)
    {
        if (!Enum.IsDefined(player)) throw new ArgumentOutOfRangeException(nameof(player));
        if (!Enum.IsDefined(action)) throw new ArgumentOutOfRangeException(nameof(action));
        request = null;
        if (disposed || Pending is not null || executingAction || songEpoch != SongEpoch
            || !engine.IsRunning || engine.IsPaused || !CanUse(action))
            return false;
        engine.Pause();
        if (!engine.IsRunning || SongEpoch != songEpoch || !engine.IsPaused)
        {
            if (engine.IsPaused) engine.Resume();
            return false;
        }
        request = consent.Request(songEpoch, player, action);
        return true;
    }

    public async Task<HeadToHeadResolution> ResolveAsync(Guid id, long songEpoch, HeadToHeadPlayer responder,
        bool approved, Func<Song, CancellationToken, Task<byte[]?>> fetchAlbumCover,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fetchAlbumCover);
        if (disposed || songEpoch != SongEpoch
            || !consent.TryResolve(id, songEpoch, responder, out var request))
            return HeadToHeadResolution.Stale;
        engine.Resume();
        if (!approved) return HeadToHeadResolution.Declined;
        if (request is null || !engine.IsRunning || SongEpoch != songEpoch || !CanUse(request.Action))
            return HeadToHeadResolution.Unavailable;

        executingAction = true;
        try
        {
            switch (request.Action)
            {
                case HeadToHeadAction.Mulligan: engine.UseMulligan(); break;
                case HeadToHeadAction.Extender: engine.UseExtender(); break;
                case HeadToHeadAction.Reroll: engine.UseClipReroll(); break;
                case HeadToHeadAction.Hint:
                    if (!await engine.UseHintAsync(fetchAlbumCover, cancellationToken))
                        return HeadToHeadResolution.Unavailable;
                    break;
                default: throw new InvalidOperationException("Unknown head-to-head action.");
            }
            return HeadToHeadResolution.Approved;
        }
        finally { executingAction = false; }
    }

    public void CancelPending() => consent.Cancel();

    private bool CanUse(HeadToHeadAction action) => action switch
    {
        HeadToHeadAction.Mulligan => engine.CanUseMulligan,
        HeadToHeadAction.Extender => engine.CanUseExtender,
        HeadToHeadAction.Reroll => engine.CanUseClipReroll,
        HeadToHeadAction.Hint => engine.CanUseHint,
        _ => false
    };

    private void OnSongChanged(object? sender, SongChangedEventArgs e)
    {
        SongEpoch++;
        songNumber = e.SongNumber;
        consent.Cancel();
        HostVotedToPass = GuestVotedToPass = false;
    }

    private void OnSongCorrect(object? sender, SongCorrectEventArgs e)
        => Award(config.QuizMode == QuizMode.GuessArtist ? HeadToHeadAnswer.Artist : HeadToHeadAnswer.Title);

    private void OnArtistGuessed(object? sender, SongCorrectEventArgs e) => Award(HeadToHeadAnswer.Artist);

    private void Award(HeadToHeadAnswer answer)
    {
        if (submittingPlayer is not { } player || !score.TryAward(songNumber, answer, player))
            throw new InvalidOperationException("An answer was accepted without a valid head-to-head player.");
    }

    private void OnMulliganUsed(object? sender, MulliganUsedEventArgs e)
    {
        score.AddPenalty(e.SongNumber, config.MulliganPenalty);
        score.ReplaceSong(e.SongNumber);
        SongEpoch++;
        songNumber = e.SongNumber;
        consent.Cancel();
        HostVotedToPass = GuestVotedToPass = false;
    }
    private void OnExtenderUsed(object? sender, int remaining) => score.AddPenalty(songNumber, config.ExtenderPenalty);
    private void OnRerollUsed(object? sender, int remaining) => score.AddPenalty(songNumber, config.ClipRerollPenalty);
    private void OnHintUsed(object? sender, HintUsedEventArgs e) => score.AddPenalty(songNumber, config.HintPenalty);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        consent.Cancel();
        engine.SongChanged -= OnSongChanged;
        engine.SongCorrect -= OnSongCorrect;
        engine.ArtistBonusGuessed -= OnArtistGuessed;
        engine.MulliganUsed -= OnMulliganUsed;
        engine.ExtenderUsed -= OnExtenderUsed;
        engine.ClipRerollUsed -= OnRerollUsed;
        engine.HintUsed -= OnHintUsed;
    }
}

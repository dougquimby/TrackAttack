using System.Windows;
using System.Windows.Controls;
using TrackAttack.Data;
using TrackAttack.Models;
using TrackAttack.Settings;
using TrackAttack.Services;

namespace TrackAttack.Views;

/// <summary>Provides one song's display values in quiz results.</summary>
/// <param name="Number">The one-based quiz slot number.</param>
/// <param name="Title">The song title.</param>
/// <param name="Artist">The formatted artist and year.</param>
/// <param name="Guess">The accepted title guess.</param>
/// <param name="ArtistGuess">The accepted artist guess.</param>
/// <param name="Points">The formatted points.</param>
/// <param name="QuickBonus">The quick-guess bonus awarded, when applicable.</param>
/// <param name="StarBonus">The star-power bonus awarded, when applicable.</param>
/// <param name="Status">The result status.</param>
public sealed record ResultsRow(int Number, string Title, string Artist, string Guess, string ArtistGuess, string Points, string QuickBonus, string StarBonus, string Status)
{
    /// <summary>Gets the player who guessed the title in a competitive match.</summary>
    public string TitleWinner { get; init; } = string.Empty;
    /// <summary>Gets the player who guessed the artist in a competitive match.</summary>
    public string ArtistWinner { get; init; } = string.Empty;
    /// <summary>Gets the local file path, when available.</summary>
    public string FilePath { get; init; } = string.Empty;
    /// <summary>Gets or sets the persistent metadata-review flag.</summary>
    public bool IsFlagged { get; set; }
    /// <summary>Gets or sets whether flags were loaded successfully.</summary>
    public bool FlagsLoaded { get; set; }
    /// <summary>Gets whether this row can be flagged.</summary>
    public bool CanFlag => FlagsLoaded && Path.IsPathFullyQualified(FilePath);
}

/// <summary>Displays a completed quiz and actions for playing again or viewing history.</summary>
public partial class ResultsView : UserControl
{
    private readonly QuizSession _session;
    private readonly IQuizHistoryRepository _history;
    private readonly IMetadataFlagRepository _metadataFlags;
    private readonly ResultsRow[] _rows;
    private readonly SemaphoreSlim _flagGate = new(1, 1);
    private int _flagLoadVersion;
    private static readonly string[] PerfectMessages =
    [
        "Flawless! The playlist never stood a chance.",
        "Perfect score. Somebody knows their choruses.",
        "Unstoppable! The answer key is impressed.",
        "Nailed every one. Save some hits for the rest of us.",
        "A legendary run. Not a single false note."
    ];

    private static readonly string[] GreatMessages =
    [
        "Show-off territory. Nicely played.",
        "You know your music. The jukebox fears you.",
        "That was a hit parade of correct answers.",
        "Excellent work. Your inner DJ is thriving.",
        "Nearly flawless. The playlist had to dig deep."
    ];

    private static readonly string[] GoodMessages =
    [
        "Solid set! You brought your A-side.",
        "Nice work. A few deep cuts got away.",
        "Good ears! The chorus was with you.",
        "A strong performance with just a couple of skips.",
        "You held your own against the playlist."
    ];

    private static readonly string[] MixedMessages =
    [
        "A few hits, a few mysteries. Keep listening!",
        "The playlist got some sneaky ones past you.",
        "Not bad, but the B-sides fought back.",
        "Some great calls—and some creative guesses.",
        "A mixed tape of triumphs and plot twists."
    ];

    private static readonly string[] LowMessages =
    [
        "The songs were giving hints. Very loud hints.",
        "That playlist just won this round. Rematch?",
        "A bold set of guesses. Let's call them experimental.",
        "The chorus was right there! Warm up those ears.",
        "The jukebox is feeling confident. Time for a rematch."
    ];

    private static readonly string[] VeryLowMessages =
    [
        "Were we listening to the same playlist? Rematch!",
        "The songs are filing a missing-person report for their titles.",
        "That was a tough round. Even the shuffle button knew more.",
        "The playlist took the win this time. Try again!",
        "A mysterious performance. The songs remain unidentified."
    ];

    /// <summary>Occurs when the player requests another quiz.</summary>
    public event Action? PlayAgainRequested;
    /// <summary>Occurs when the player requests quiz history.</summary>
    public event Action? HistoryRequested;

    /// <summary>Creates the results view for a quiz session.</summary>
    /// <param name="session">The quiz session to display.</param>
    /// <param name="history">The history repository supplied by the host.</param>
    /// <param name="metadataFlags">The metadata flag repository, or null to use the application database.</param>
    public ResultsView(QuizSession session, IQuizHistoryRepository history, IMetadataFlagRepository? metadataFlags = null)
    {
        _session = session;
        _history = history;
        _metadataFlags = metadataFlags ?? new SQLiteMetadataFlagRepository();
        InitializeComponent();
        ScoreText.Text = $"{ScoreDisplay.Format(session.TotalPoints)} pts";
        Stars.Rating = session.StarRating;
        PercentText.Text = $"{session.Percentage:F0}%";
        var (message, colorResource) = GetPerformanceMessage(session);
        PerformanceMessageText.Text = message;
        PerformanceMessageText.SetResourceReference(TextBlock.ForegroundProperty, colorResource);
        PercentText.SetResourceReference(TextBlock.ForegroundProperty, colorResource);
        ScoreText.SetResourceReference(TextBlock.ForegroundProperty, colorResource);
        DurationText.Text = $"{(session.Config.IsCooperative ? "Co-op\n" : string.Empty)}Time: {(int)session.Duration.TotalMinutes}:{session.Duration.Seconds:D2}";
        if (session.HeadToHead is { } competition)
        {
            ScoreText.Visibility = Visibility.Collapsed;
            Stars.Visibility = Visibility.Collapsed;
            PercentText.Visibility = Visibility.Collapsed;
            PerformanceMessageText.Visibility = Visibility.Collapsed;
            CompetitiveScoreboard.Visibility = Visibility.Visible;
            CompetitiveScoreboard.ShowScores(session.ProfileName,
                competition.GuestName ?? session.CooperativeGuestNames.LastOrDefault(),
                competition.HostPoints, competition.GuestPoints, competition.Completed);
            DurationText.Text = $"Head to Head\nTime: {(int)session.Duration.TotalMinutes}:{session.Duration.Seconds:D2}";
            TitleWinnerColumn.Visibility = Visibility.Visible;
            ArtistWinnerColumn.Visibility = Visibility.Visible;
            PointsColumn.Header = "Host / Guest";
            PointsColumn.Width = 100;
        }
        QuickBonusColumn.Visibility = session.Config.QuickGuessBonusEnabled
            ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        StarBonusColumn.Visibility = session.Config.StarPowerEnabled
            ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        _rows = CreateSessionRows(session).ToArray();
        ResultsGrid.ItemsSource = _rows;
        Loaded += (_, _) => _ = LoadMetadataFlagsAsync();
        Unloaded += (_, _) => _flagLoadVersion++;
        if (session.HeadToHead is null)
            _ = LoadRecordCelebrationsAsync(session, history);
    }

    internal void SetCooperativeConnection(bool? connected)
    {
        PlayAgainButton.Content = connected.HasValue
            ? _session.HeadToHead is null ? "New co-op quiz" : "New Head to Head"
            : "Play Again";
        CooperativeStatusText.Visibility = connected.HasValue ? Visibility.Visible : Visibility.Collapsed;
        CooperativeStatusText.Text = connected switch
        {
            true => "Guest connected. Leaving co-op closes the connection.",
            false => "Guest disconnected. They can reconnect with the same invitation.",
            null => string.Empty
        };
    }

    private async Task LoadMetadataFlagsAsync()
    {
        var version = ++_flagLoadVersion;
        foreach (var row in _rows)
            row.FlagsLoaded = false;
        ResultsGrid.Items.Refresh();
        try
        {
            await _flagGate.WaitAsync();
            IReadOnlySet<string> flagged;
            try { flagged = await _metadataFlags.GetFlaggedPathsAsync(); }
            finally { _flagGate.Release(); }
            if (version != _flagLoadVersion)
                return;
            foreach (var row in _rows)
            {
                row.FlagsLoaded = true;
                row.IsFlagged = row.CanFlag && flagged.Contains(Path.GetFullPath(row.FilePath));
            }
            ResultsGrid.Items.Refresh();
        }
        catch (Exception ex)
        {
            if (version != _flagLoadVersion)
                return;
            MessageBox.Show($"Could not load metadata review flags:\n{ex.Message}", "Metadata flags unavailable",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnToggleMetadataFlagClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ResultsRow { CanFlag: true } row })
            return;

        ResultsGrid.IsEnabled = false;
        try
        {
            var path = Path.GetFullPath(row.FilePath);
            var flagged = !row.IsFlagged;
            await _flagGate.WaitAsync();
            try { await _metadataFlags.SetFlaggedAsync([path], flagged); }
            finally { _flagGate.Release(); }
            foreach (var other in _rows.Where(other => other.CanFlag
                && string.Equals(Path.GetFullPath(other.FilePath), path, StringComparison.OrdinalIgnoreCase)))
                other.IsFlagged = flagged;
            ResultsGrid.Items.Refresh();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not update the metadata review flag:\n{ex.Message}", "Metadata flag failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { ResultsGrid.IsEnabled = true; }
    }

    private async Task LoadRecordCelebrationsAsync(QuizSession session, IQuizHistoryRepository history)
    {
        if (!QuizStatisticsCalculator.IsLocal(session))
            return;

        try
        {
            if (!AppSettings.Load().ShowRecordCelebrations)
                return;
            var previous = await history.GetAllAsync();
            var records = QuizRecordCalculator.Calculate(session, previous);
            var messages = new List<string>();
            var profileName = QuizStatisticsCalculator.ProfileName(session);
            if (records.ProfileAccuracy)
                messages.Add($"🏆 New profile best for {profileName}: {records.AccuracyPercentage:F1}% answer accuracy.");
            if (records.ProfileHighScore)
                messages.Add($"🏆 New profile high score for {profileName}: {records.TotalScore:F1} points.");
            if (records.AllProfilesAccuracy)
                messages.Add($"🌟 New all-profiles record: {records.AccuracyPercentage:F1}% answer accuracy.");
            if (records.AllProfilesHighScore)
                messages.Add($"🌟 New all-profiles high score: {records.TotalScore:F1} points.");

            if (messages.Count > 0)
            {
                RecordCelebrationText.Text = string.Join(Environment.NewLine, messages);
                RecordCelebrationPanel.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            RecordCelebrationText.Text =
                $"Personal-best records could not be checked:\n{ex.Message}";
            RecordCelebrationPanel.SetResourceReference(Border.BackgroundProperty, "MissedSurfaceBrush");
            RecordCelebrationText.SetResourceReference(TextBlock.ForegroundProperty, "MissedTextBrush");
            RecordCelebrationPanel.Visibility = Visibility.Visible;
        }
    }

    internal static IEnumerable<ResultsRow> CreateSessionRows(QuizSession session)
    {
        var slots = session.HeadToHead?.Slots.ToDictionary(slot => slot.Number);
        for (int index = 0; index < session.Results.Count; index++)
        {
            int number = index + 1;
            var slot = slots?.GetValueOrDefault(number);
            foreach (var row in CreateRows(session.Results[index], session.Config, number))
            {
                if (slots is null || row.Status == "Mulligan")
                {
                    yield return row;
                    continue;
                }
                var host = slot is null ? 0 : HeadToHeadScore.SlotPoints(slot, session.Config, HeadToHeadPlayer.Host);
                var guest = slot is null ? 0 : HeadToHeadScore.SlotPoints(slot, session.Config, HeadToHeadPlayer.Guest);
                yield return row with
                {
                    Points = $"{ScoreDisplay.Format(host)} / {ScoreDisplay.Format(guest)}",
                    TitleWinner = slot?.TitleWinner?.ToString() ?? string.Empty,
                    ArtistWinner = slot?.ArtistWinner?.ToString() ?? string.Empty
                };
            }
        }
    }

    internal static IEnumerable<ResultsRow> CreateRows(SongResult result, QuizConfig config, int number)
    {
        foreach (var song in result.MulliganSongs)
            yield return new ResultsRow(number, song.Title, song.DisplayArtistYear, "", "", "", "", "", "Mulligan")
            { FilePath = song.SourcePath };

        yield return new ResultsRow(
            number,
            result.Song.Title,
            result.Song.DisplayArtistYear,
            result.IsCorrect && config.QuizMode != QuizMode.GuessArtist
                ? result.UserGuess ?? string.Empty : string.Empty,
            config.QuizMode == QuizMode.GuessArtist && result.IsCorrect
                ? result.UserGuess ?? string.Empty
                : result.ArtistCorrect ? result.ArtistGuess ?? string.Empty : string.Empty,
            ScoreDisplay.Format(QuizSession.CalculatePoints(result, config)),
            config.QuickGuessBonusEnabled && result.QuickGuessBonusAwarded
                ? $"+{ScoreDisplay.Format(config.QuickGuessBonusPoints)}" : string.Empty,
            config.StarPowerEnabled && result.StarPowerBonusAwarded
                ? $"+{ScoreDisplay.Format(config.StarPowerBonusPoints)}" : string.Empty,
            result.IsCorrect && (config.QuizMode != QuizMode.GuessBoth || result.ArtistCorrect)
                ? "Correct"
                : result.IsCorrect || result.ArtistCorrect ? "Partial" : "Missed")
        {
            FilePath = string.Equals(result.Song.SourceType, "Local", StringComparison.OrdinalIgnoreCase)
                ? result.Song.SourcePath : string.Empty
        };
    }

    private void OnPlayAgainClick(object sender, System.Windows.RoutedEventArgs e)
        => PlayAgainRequested?.Invoke();

    private void OnHistoryClick(object sender, System.Windows.RoutedEventArgs e)
        => HistoryRequested?.Invoke();

    private void OnSaveResultCardClick(object sender, RoutedEventArgs e)
        => ResultCardExporter.PromptAndSave(this, _session, _history);

    private static (string Message, string ColorResource) GetPerformanceMessage(QuizSession session)
    {
        var percentage = session.Percentage;
        var (messages, color) = percentage switch
        {
            >= 100 => (PerfectMessages, "ResultPerfectBrush"),
            >= 80 => (GreatMessages, "ResultGreatBrush"),
            >= 60 => (GoodMessages, "ResultGoodBrush"),
            >= 40 => (MixedMessages, "ResultMixedBrush"),
            >= 20 => (LowMessages, "ResultLowBrush"),
            _ => (VeryLowMessages, "ResultVeryLowBrush")
        };
        var message = messages[Random.Shared.Next(messages.Length)];
        return (message, color);
    }
}

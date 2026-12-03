using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using TrackAttack.Models;
using TrackAttack.Multiplayer;

namespace TrackAttack.Views;

/// <summary>Shows the host's public quiz state without creating a local quiz engine.</summary>
public class CooperativeGuestQuizView : QuizSurface
{
    private sealed record GuestHint(string DisplayText, BitmapImage? Artwork = null);
    private sealed class GridRow(int groups)
    {
        public GuestSongRow?[] Cells { get; } = new GuestSongRow?[groups];
    }

    private readonly List<GridRow> gridRows = [];
    private GuestSongRow[] rows = [];
    private int groups;
    private int currentSong;
    private bool updating;
    private readonly Dictionary<int, BitmapImage> hintArtwork = [];
    private long artworkEpoch;
    private string[] displayedHints = [];
    private AlbumCoverWindow? albumCoverWindow;

    /// <summary>Occurs when the guest changes their answer.</summary>
    public event Action<string>? GuessChanged;
    internal event Action<HeadToHeadAction>? ActionRequested;
    /// <summary>Occurs when the guest changes their local audio volume.</summary>
    public event Action<float>? VolumeChanged;
    private double progress;
    private double lastVolume = 1;

    /// <summary>Initializes the shared surface with host-only controls disabled.</summary>
    public CooperativeGuestQuizView()
    {
        foreach (var button in new[] { QuizPauseButton, ClipPauseButton, ReplayButton, PassButton, EndButton,
                     MulliganButton, ExtenderButton, ClipRerollButton, HintButton })
        {
            button.IsEnabled = false;
            button.ToolTip = "Only the host can use this control.";
            ToolTipService.SetShowOnDisabled(button, true);
        }
        ClipProgress.Cursor = System.Windows.Input.Cursors.Arrow;
        ClipProgress.ToolTip = "Only the host can seek within the clip.";
        ShortcutText.Visibility = Visibility.Collapsed;
        AnswerText.MaxLength = QuizMessages.MaximumGuessLength;
        AnswerText.IsEnabled = false;
        ClipProgress.SizeChanged += (_, _) => UpdateProgress();
    }

    /// <summary>Clears the displayed state before joining or reconnecting.</summary>
    public void Reset()
    {
        ShowCountdown(0, false);
        rows = [];
        gridRows.Clear();
        groups = 0;
        currentSong = 0;
        hintArtwork.Clear();
        artworkEpoch = 0;
        displayedHints = [];
        albumCoverWindow?.Close();
        UpdatePassVoteStatus(false, false, "host");
        SongsGrid.ItemsSource = null;
        updating = true;
        AnswerText.Clear();
        AnswerText.IsEnabled = false;
        updating = false;
    }

    /// <summary>Applies the host's visible state and optional answer reset.</summary>
    /// <param name="state">The host's guest-safe quiz state.</param>
    /// <param name="clearGuess">Whether to clear the guest's current answer.</param>
    public void ApplyState(GuestQuizState state, bool clearGuess)
    {
        if (rows.Length != state.TotalSongs || groups != state.GridGroups)
            ConfigureGrid(state.TotalSongs, state.GridGroups);

        bool changed = false;
        foreach (var row in state.Rows)
        {
            int index = row.Number - 1;
            if (rows[index] == row) continue;
            rows[index] = row;
            int rowCount = gridRows.Count;
            gridRows[index % rowCount].Cells[index / rowCount] = row;
            changed = true;
        }
        if (changed) SongsGrid.Items.Refresh();
        if (currentSong != state.SongNumber)
        {
            currentSong = state.SongNumber;
            SongsGrid.ScrollIntoView(gridRows[(currentSong - 1) % gridRows.Count]);
        }

        updating = true;
        if (clearGuess) AnswerText.Clear();
        AnswerText.IsEnabled = state.CanGuess && !state.Paused;
        updating = false;
        if (clearGuess && AnswerText.IsEnabled) AnswerText.Focus();
        NowPlayingText.Text = $"Song {state.SongNumber} of {state.TotalSongs}";
        TimerText.Text = state.TimerFrozen ? "—" : $"{state.RemainingSeconds / 60:D2}:{state.RemainingSeconds % 60:D2}";
        QuizPauseButton.Content = state.Paused ? "▶" : "Ⅱ";
        ClipPauseButton.Content = state.ClipPaused ? "▶" : "Ⅱ";
        if (state.Competition is { } competition)
        {
            CompetitiveScoreboard.ShowScores(competition.HostName, competition.GuestName,
                competition.HostPoints, competition.GuestPoints);
            CompetitiveScoreboard.Visibility = Visibility.Visible;
            ScoreText.Visibility = Visibility.Collapsed;
            Stars.Visibility = Visibility.Collapsed;
            PassButton.IsEnabled = competition.CanPass;
            MulliganButton.IsEnabled = competition.CanMulligan;
            ExtenderButton.IsEnabled = competition.CanExtend;
            ClipRerollButton.IsEnabled = competition.CanReroll;
            HintButton.IsEnabled = competition.CanHint;
            PassButton.ToolTip = competition.GuestVotedToPass
                ? "You voted to pass this song." : "Vote to pass this song; both players must vote.";
            UpdatePassVoteStatus(competition.GuestVotedToPass, competition.HostVotedToPass, "host");
            MulliganButton.ToolTip = "Request a mulligan to replace this song; the host must approve.";
            ExtenderButton.ToolTip = "Request an extender to lengthen the clip; the host must approve.";
            ClipRerollButton.ToolTip = "Request a clip reroll to change the start position; the host must approve.";
            HintButton.ToolTip = "Request a hint; the host must approve.";
            ShortcutText.Text = "Ctrl+P or Tab votes to pass";
            ShortcutText.Visibility = Visibility.Visible;
        }
        else
        {
            ScoreText.Text = $"{ScoreDisplay.Format(state.Points)} pts";
            ScoreText.Visibility = Visibility.Visible;
            CompetitiveScoreboard.Visibility = Visibility.Collapsed;
            UpdatePassVoteStatus(false, false, "host");
            Stars.Rating = new QuizStarRating(state.Stars, state.GoldStars, state.StarProgress);
            Stars.Visibility = Visibility.Visible;
            foreach (var button in new[] { PassButton, MulliganButton, ExtenderButton, ClipRerollButton, HintButton })
            {
                button.IsEnabled = false;
                button.ToolTip = "Only the host can use this control.";
            }
            ShortcutText.Visibility = Visibility.Collapsed;
        }
        AnswerPrompt.Text = state.Paused ? "Quiz paused by the host." : state.Prompt;
        progress = state.ClipDurationSeconds == 0 ? 0
            : Math.Clamp((double)state.ClipPositionSeconds / state.ClipDurationSeconds, 0, 1);
        UpdateProgress();
        ClipTimeText.Text = $"{FormatTime(state.ClipPositionSeconds)} / {FormatTime(state.ClipDurationSeconds)}";
        SongTimeText.Text = $"Song {FormatTime(state.SongPositionSeconds)} / {FormatTime(state.SongDurationSeconds)}";
        if (state.SongEpoch > artworkEpoch)
        {
            artworkEpoch = state.SongEpoch;
            hintArtwork.Clear();
            albumCoverWindow?.Close();
        }
        displayedHints = state.Hints;
        UpdateHints();
        UpdatePower(MulliganButton, MulliganCountText, state.Mulligans);
        UpdatePower(ExtenderButton, ExtenderCountText, state.Extenders);
        UpdatePower(ClipRerollButton, ClipRerollCountText, state.Rerolls);
        UpdatePower(HintButton, HintCountText, state.HintsRemaining);
        PowerGroupPanel.Visibility = new[] { state.Mulligans, state.Extenders, state.Rerolls, state.HintsRemaining }
            .Any(count => count >= 0) ? Visibility.Visible : Visibility.Collapsed;
        StreakPanel.Visibility = state.StreakEnabled ? Visibility.Visible : Visibility.Collapsed;
        StreakText.Text = $"STREAK  {state.Streak}";
        StarPowerBanner.Visibility = state.StarPowerActive ? Visibility.Visible : Visibility.Collapsed;
        StarPowerBackdrop.Visibility = state.StarPowerActive ? Visibility.Visible : Visibility.Collapsed;
        StarPowerText.Text = $"STAR POWER ACTIVE  +{state.StarPowerBonus:0.##} / song";
    }

    /// <summary>Marks the guest's quiz as finished.</summary>
    public void Finish()
    {
        ShowCountdown(0, false);
        AnswerText.IsEnabled = false;
        AnswerPrompt.Text = "Quiz finished.";
    }

    internal void ApplyArtwork(long epoch, int index, BitmapImage image)
    {
        if (epoch < artworkEpoch) return;
        if (epoch > artworkEpoch)
        {
            artworkEpoch = epoch;
            hintArtwork.Clear();
            displayedHints = [];
            albumCoverWindow?.Close();
        }
        hintArtwork[index] = image;
        UpdateHints();
    }

    private void UpdateHints()
        => HintsList.ItemsSource = displayedHints.Select((hint, index) =>
            new GuestHint(hint, hintArtwork.GetValueOrDefault(index))).ToArray();

    protected override void OnEnlargeCoverClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: GuestHint { Artwork: { } image } }) return;
        albumCoverWindow?.Close();
        var window = new AlbumCoverWindow(image) { Owner = Window.GetWindow(this) };
        albumCoverWindow = window;
        window.Closed += (_, _) => { if (ReferenceEquals(albumCoverWindow, window)) albumCoverWindow = null; };
        window.Show();
    }

    private void ConfigureGrid(int totalSongs, int groupCount)
    {
        groups = groupCount;
        rows = Enumerable.Range(1, totalSongs).Select(number => new GuestSongRow(number, "", "", "")).ToArray();
        gridRows.Clear();
        int rowCount = (int)Math.Ceiling((double)totalSongs / groupCount);
        for (int i = 0; i < rowCount; i++) gridRows.Add(new GridRow(groupCount));
        for (int i = 0; i < rows.Length; i++) gridRows[i % rowCount].Cells[i / rowCount] = rows[i];
        SongsGrid.Columns.Clear();
        for (int group = 0; group < groupCount; group++)
        {
            var style = QuizView.CreateQuizCellStyle($"Cells[{group}].Status");
            SongsGrid.Columns.Add(new DataGridTextColumn { Header = "#", Binding = new Binding($"Cells[{group}].Number"), Width = 38, CellStyle = style });
            SongsGrid.Columns.Add(new DataGridTextColumn { Header = "Title", Binding = new Binding($"Cells[{group}].Title"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), CellStyle = style });
            SongsGrid.Columns.Add(new DataGridTextColumn { Header = "Artist", Binding = new Binding($"Cells[{group}].Artist"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), CellStyle = style });
        }
        SongsGrid.ItemsSource = gridRows;
        currentSong = 0;
    }

    private static string FormatTime(int seconds) => $"{seconds / 60:D2}:{seconds % 60:D2}";

    private static void UpdatePower(Button button, TextBlock countText, int count)
    {
        button.Visibility = count < 0 ? Visibility.Collapsed : Visibility.Visible;
        countText.Text = count < 0 ? "" : count.ToString();
    }

    private void UpdateProgress() => ClipProgressFill.Width = ClipProgress.ActualWidth * progress;

    protected override void OnAnswerTextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsSurfaceInitialized && !updating && AnswerText.IsEnabled) GuessChanged?.Invoke(AnswerText.Text);
    }

    protected override void OnPassClick(object sender, RoutedEventArgs e)
    { if (PassButton.IsEnabled) ActionRequested?.Invoke(HeadToHeadAction.Pass); }
    protected override void OnMulliganClick(object sender, RoutedEventArgs e)
    { if (MulliganButton.IsEnabled) ActionRequested?.Invoke(HeadToHeadAction.Mulligan); }
    protected override void OnExtenderClick(object sender, RoutedEventArgs e)
    { if (ExtenderButton.IsEnabled) ActionRequested?.Invoke(HeadToHeadAction.Extender); }
    protected override void OnClipRerollClick(object sender, RoutedEventArgs e)
    { if (ClipRerollButton.IsEnabled) ActionRequested?.Invoke(HeadToHeadAction.Reroll); }
    protected override void OnHintClick(object sender, RoutedEventArgs e)
    { if (HintButton.IsEnabled) ActionRequested?.Invoke(HeadToHeadAction.Hint); }

    protected override void OnQuizPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (CountdownOverlay.Visibility == Visibility.Visible) { e.Handled = true; return; }
        if (ShortcutText.Visibility != Visibility.Visible) return;
        if ((Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.P)
            || (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Tab))
        {
            OnPassClick(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    protected override void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsSurfaceInitialized) return;
        if (e.NewValue > 0) lastVolume = e.NewValue;
        MuteButton.Content = e.NewValue <= 0 ? "\uE74F" : "\uE767";
        MuteButton.ToolTip = e.NewValue <= 0 ? "Unmute your audio" : "Mute your audio";
        AutomationProperties.SetName(MuteButton, MuteButton.ToolTip.ToString());
        VolumeChanged?.Invoke((float)e.NewValue);
    }

    protected override void OnMuteClick(object sender, RoutedEventArgs e)
        => VolumeSlider.Value = VolumeSlider.Value > 0 ? 0 : lastVolume;
}

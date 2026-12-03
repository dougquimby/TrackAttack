using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace TrackAttack.Views;

/// <summary>Shared quiz presentation; actions are supplied by the host or guest view.</summary>
public partial class QuizSurface : UserControl
{
    protected bool IsSurfaceInitialized { get; private set; }

    /// <summary>Initializes the shared quiz controls.</summary>
    public QuizSurface()
    {
        InitializeComponent();
        IsSurfaceInitialized = true;
    }

    protected void UpdatePassVoteStatus(bool ownVote, bool otherVote, string otherPlayer)
    {
        PassVoteBanner.Visibility = ownVote || otherVote ? Visibility.Visible : Visibility.Collapsed;
        PassVoteText.Text = ownVote
            ? $"You voted to pass. Waiting for the {otherPlayer}."
            : otherVote ? $"The {otherPlayer} voted to pass. Press Pass to agree." : string.Empty;
    }

    internal void ShowCountdown(int seconds, bool starting)
    {
        if (seconds <= 0)
        {
            CountdownOverlay.Visibility = Visibility.Collapsed;
            CountdownNumberText.BeginAnimation(OpacityProperty, null);
            if (AnswerText.IsEnabled) AnswerText.Focus();
            return;
        }
        bool changed = CountdownNumberText.Text != seconds.ToString() || CountdownOverlay.Visibility != Visibility.Visible;
        CountdownNumberText.Text = seconds.ToString();
        CountdownLabelText.Text = starting ? "Quiz starts in" : "Quiz resumes in";
        CountdownOverlay.Visibility = Visibility.Visible;
        CountdownOverlay.Focus();
        if (changed)
            CountdownNumberText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(220)));
    }

    protected virtual void OnQuizPreviewKeyDown(object sender, KeyEventArgs e) { }
    protected virtual void OnMuteClick(object sender, RoutedEventArgs e) { }
    protected virtual void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { }
    protected virtual void OnQuizPauseClick(object sender, RoutedEventArgs e) { }
    protected virtual void OnClipProgressClick(object sender, MouseButtonEventArgs e) { }
    protected virtual void OnClipPauseClick(object sender, RoutedEventArgs e) { }
    protected virtual void OnReplayClick(object sender, RoutedEventArgs e) { }
    protected virtual void OnPassClick(object sender, RoutedEventArgs e) { }
    protected virtual void OnEndClick(object sender, RoutedEventArgs e) { }
    protected virtual void OnAnswerKeyDown(object sender, KeyEventArgs e) { }
    protected virtual void OnAnswerTextChanged(object sender, TextChangedEventArgs e) { }
    protected virtual void OnMulliganClick(object sender, RoutedEventArgs e) { }
    protected virtual void OnExtenderClick(object sender, RoutedEventArgs e) { }
    protected virtual void OnClipRerollClick(object sender, RoutedEventArgs e) { }
    protected virtual void OnHintClick(object sender, RoutedEventArgs e) { }
    protected virtual void OnSongGridMouseDown(object sender, MouseButtonEventArgs e) { }
    protected virtual void OnEnlargeCoverClick(object sender, RoutedEventArgs e) { }
}

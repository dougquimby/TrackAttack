using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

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

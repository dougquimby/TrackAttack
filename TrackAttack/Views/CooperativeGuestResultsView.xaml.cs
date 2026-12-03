using System.Windows;
using System.Windows.Controls;
using TrackAttack.Models;
using TrackAttack.Multiplayer;

namespace TrackAttack.Views;

/// <summary>Shows the host's completed results without accessing the guest's history or files.</summary>
public partial class CooperativeGuestResultsView : UserControl
{
    public CooperativeGuestResultsView() => InitializeComponent();

    internal void ShowResults(GuestQuizResults results, IReadOnlyList<GuestResultRow> rows)
    {
        ScoreText.Text = $"{ScoreDisplay.Format(results.Points)} pts";
        PercentText.Text = $"{results.Percentage:F0}%";
        Stars.Rating = new QuizStarRating(results.Stars, results.GoldStars, results.StarProgress);
        DurationText.Text = $"Co-op\nTime: {results.DurationSeconds / 60}:{results.DurationSeconds % 60:D2}";
        if (results.Competition is { } competition)
        {
            ScoreText.Visibility = Visibility.Collapsed;
            Stars.Visibility = Visibility.Collapsed;
            PercentText.Visibility = Visibility.Collapsed;
            CompetitiveScoreboard.Visibility = Visibility.Visible;
            CompetitiveScoreboard.ShowScores(competition.HostName, competition.GuestName,
                competition.HostPoints, competition.GuestPoints, competition.Completed);
            DurationText.Text = $"Head to Head\nTime: {results.DurationSeconds / 60}:{results.DurationSeconds % 60:D2}";
            TitleWinnerColumn.Visibility = Visibility.Visible;
            ArtistWinnerColumn.Visibility = Visibility.Visible;
            PointsColumn.Header = "Host / Guest";
            PointsColumn.Width = 100;
        }
        else
        {
            Stars.Visibility = Visibility.Visible;
            ScoreText.Visibility = Visibility.Visible;
            PercentText.Visibility = Visibility.Visible;
            CompetitiveScoreboard.Visibility = Visibility.Collapsed;
            TitleWinnerColumn.Visibility = Visibility.Collapsed;
            ArtistWinnerColumn.Visibility = Visibility.Collapsed;
            PointsColumn.Header = "Points";
            PointsColumn.Width = 70;
        }
        QuickBonusColumn.Visibility = results.QuickBonusEnabled ? Visibility.Visible : Visibility.Collapsed;
        StarBonusColumn.Visibility = results.StarBonusEnabled ? Visibility.Visible : Visibility.Collapsed;
        ResultsGrid.ItemsSource = rows;
    }
}

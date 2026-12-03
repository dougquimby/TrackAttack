using System.Windows;
using System.Windows.Controls;

namespace TrackAttack.Views;

public partial class HeadToHeadScoreboard : UserControl
{
    public HeadToHeadScoreboard() => InitializeComponent();

    internal void ShowScores(string? hostName, string? guestName, double hostPoints, double guestPoints, bool? completed = null)
    {
        hostName = string.IsNullOrWhiteSpace(hostName) ? "Host" : hostName.Trim();
        guestName = string.IsNullOrWhiteSpace(guestName) ? "Guest" : guestName.Trim();
        HostNameText.Text = hostName;
        HostNameText.ToolTip = hostName;
        GuestNameText.Text = guestName;
        GuestNameText.ToolTip = guestName;
        HostPointsText.Text = ScoreDisplay.Format(hostPoints);
        GuestPointsText.Text = ScoreDisplay.Format(guestPoints);
        SetLeader(HostCard, HostLeadText, hostPoints > guestPoints);
        SetLeader(GuestCard, GuestLeadText, guestPoints > hostPoints);
        HostLeadText.Text = GuestLeadText.Text = completed == true ? "WINNER" : "LEADING";
        OutcomeText.Visibility = completed.HasValue ? Visibility.Visible : Visibility.Collapsed;
        OutcomeText.Text = completed switch
        {
            false => "MATCH ENDED EARLY",
            true when hostPoints > guestPoints => $"{hostName} wins!",
            true when guestPoints > hostPoints => $"{guestName} wins!",
            true => "It's a tie!",
            _ => string.Empty
        };
        OutcomeText.ToolTip = OutcomeText.Text;
    }

    private static void SetLeader(Border card, TextBlock label, bool leading)
    {
        card.SetResourceReference(Border.BackgroundProperty, leading ? "CorrectSurfaceBrush" : "SubtleSurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, leading ? "CorrectTextBrush" : "SurfaceBorderBrush");
        label.Visibility = leading ? Visibility.Visible : Visibility.Collapsed;
    }
}

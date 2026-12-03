using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace TrackAttack.Views;

/// <summary>Displays guides to Track Attack's features.</summary>
public partial class HelpView : UserControl
{
    private sealed record HelpSection(TextBlock Heading, ScrollViewer Scroll);

    /// <summary>Creates the help view.</summary>
    public HelpView()
    {
        InitializeComponent();
        SetContents(SourcesContents, SourcesGuideContent, SourcesGuideScroll);
        SetContents(GuessingContents, GuessingGuideContent, GuessingGuideScroll);
        SetContents(MultiplayerContents, MultiplayerGuideContent, MultiplayerGuideScroll);
        var assembly = typeof(HelpView).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? throw new InvalidOperationException("The application version is missing.");
        var buildDate = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BuildDateUtc").Value
            ?? throw new InvalidOperationException("The application build date is missing.");
        BuildInfoText.Text = $"Version {version} · Built {buildDate} (UTC)";
    }

    private static IEnumerable<TextBlock> GetHeadings(Panel panel)
    {
        foreach (UIElement child in panel.Children)
        {
            if (child is TextBlock heading && Equals(heading.Tag, "HelpSection"))
                yield return heading;
            else if (child is Panel nested)
                foreach (var nestedHeading in GetHeadings(nested))
                    yield return nestedHeading;
        }
    }

    private static void SetContents(ItemsControl contents, Panel guide, ScrollViewer scroll)
        => contents.ItemsSource = GetHeadings(guide).Select(heading => new HelpSection(heading, scroll)).ToArray();

    private void OnContentsClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Hyperlink { DataContext: HelpSection section })
            throw new InvalidOperationException("The selected help section is unavailable.");
        var position = section.Heading.TransformToAncestor(section.Scroll).Transform(new Point()).Y;
        section.Scroll.ScrollToVerticalOffset(section.Scroll.VerticalOffset + position - section.Scroll.Padding.Top);
    }
}

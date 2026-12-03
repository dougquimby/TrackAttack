using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using TrackAttack.Views;

namespace TrackAttack.Tests;

[Collection("Metadata WPF")]
public sealed class HelpViewTests
{
    [Fact]
    public async Task AboutTabShowsAssemblyVersionAndBuildDate()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var view = new HelpView();
                var tabs = Assert.IsType<TabControl>(view.FindName("HelpTabs"));
                Assert.Equal("Scoring and stars", Assert.IsType<TabItem>(tabs.Items[0]).Header);
                var sources = Assert.IsType<TabItem>(tabs.Items[1]);
                Assert.Equal("Quiz sources", sources.Header);
                var guessing = Assert.IsType<TabItem>(tabs.Items[2]);
                Assert.Equal("Guessing", guessing.Header);
                tabs.SelectedItem = guessing;
                Assert.Same(guessing, tabs.SelectedItem);
                var guide = Assert.IsType<ScrollViewer>(view.FindName("GuessingGuideScroll"));
                Assert.Equal(ScrollBarVisibility.Auto, guide.VerticalScrollBarVisibility);
                Assert.Contains(guide, Assert.IsType<Grid>(guessing.Content).Children.Cast<UIElement>());
                var multiplayer = Assert.IsType<TabItem>(tabs.Items[3]);
                Assert.Equal("Multiplayer", multiplayer.Header);
                var about = Assert.IsType<TabItem>(tabs.Items[4]);
                Assert.Equal("About", about.Header);
                tabs.SelectedItem = about;
                Assert.Same(about, tabs.SelectedItem);

                void VerifyContents(TabItem tab, string prefix, int minimumHeadings)
                {
                    tabs.SelectedItem = tab;
                    view.Measure(new Size(460, 360));
                    view.Arrange(new Rect(0, 0, 460, 360));
                    view.UpdateLayout();
                    var content = Assert.IsType<StackPanel>(view.FindName($"{prefix}GuideContent"));
                    var contents = Assert.IsType<ItemsControl>(view.FindName($"{prefix}Contents"));
                    IEnumerable<TextBlock> FindHeadings(Panel panel)
                    {
                        foreach (UIElement child in panel.Children)
                        {
                            if (child is TextBlock heading && Equals(heading.Tag, "HelpSection"))
                                yield return heading;
                            else if (child is Panel nested)
                                foreach (var nestedHeading in FindHeadings(nested))
                                    yield return nestedHeading;
                        }
                    }
                    var headings = FindHeadings(content).ToArray();
                    Assert.True(headings.Length >= minimumHeadings);
                    Assert.Equal(headings, contents.Items.Cast<object>().Select(item =>
                        Assert.IsType<TextBlock>(item.GetType().GetProperty("Heading")!.GetValue(item))));
                    var scroll = Assert.IsType<ScrollViewer>(view.FindName($"{prefix}GuideScroll"));
                    Assert.True(scroll.ExtentHeight > scroll.ViewportHeight);
                    Assert.True(scroll.ViewportWidth > 150);

                    void ClickSection(int index)
                    {
                        var presenter = Assert.IsType<ContentPresenter>(contents.ItemContainerGenerator.ContainerFromIndex(index));
                        var link = Assert.IsType<Hyperlink>(presenter.ContentTemplate.FindName("SectionLink", presenter));
                        Assert.Equal(headings[index].Text, Assert.Single(link.Inlines.OfType<Run>()).Text);
                        link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
                        view.UpdateLayout();
                        var headingPosition = headings[index].TransformToAncestor(scroll).Transform(new Point()).Y;
                        Assert.InRange(headingPosition, scroll.Padding.Top - 1, scroll.Padding.Top + 1);
                    }
                    ClickSection(headings.Length - 1);
                    Assert.True(scroll.VerticalOffset > 0);
                    var lastOffset = scroll.VerticalOffset;
                    ClickSection(0);
                    Assert.True(scroll.VerticalOffset < lastOffset);
                    for (var index = 1; index < headings.Length - 1; index++)
                        ClickSection(index);
                    view.Measure(new Size(660, 620));
                    view.Arrange(new Rect(0, 0, 660, 620));
                    view.UpdateLayout();
                    ClickSection(headings.Length - 1);
                    ClickSection(0);
                    headings[0].Text = "Updated heading";
                    view.UpdateLayout();
                    ClickSection(0);
                }
                var sourcesContent = Assert.IsType<StackPanel>(view.FindName("SourcesGuideContent"));
                Assert.Contains(sourcesContent.Children.OfType<TextBlock>(),
                    heading => heading.Text == "Spotify setup" && Equals(heading.Tag, "HelpSection"));
                Assert.Contains(sourcesContent.Children.OfType<TextBlock>(),
                    heading => heading.Text == "Spotify playlists and access" && Equals(heading.Tag, "HelpSection"));
                Assert.Contains(sourcesContent.Children.OfType<TextBlock>(),
                    heading => heading.Text == "Spotify playback and filters" && Equals(heading.Tag, "HelpSection"));
                VerifyContents(sources, "Sources", 11);
                VerifyContents(guessing, "Guessing", 6);
                VerifyContents(multiplayer, "Multiplayer", 8);

                var assembly = typeof(HelpView).Assembly;
                var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
                var buildDate = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                    .Single(attribute => attribute.Key == "BuildDateUtc").Value;
                Assert.Equal($"Version {version} · Built {buildDate} (UTC)",
                    Assert.IsType<TextBlock>(view.FindName("BuildInfoText")).Text);
                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }
}

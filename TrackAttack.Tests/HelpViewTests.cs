using System.Reflection;
using System.Windows.Controls;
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
                var guessing = Assert.IsType<TabItem>(tabs.Items[1]);
                Assert.Equal("Guessing", guessing.Header);
                tabs.SelectedItem = guessing;
                Assert.Same(guessing, tabs.SelectedItem);
                var guide = Assert.IsType<ScrollViewer>(view.FindName("GuessingGuideScroll"));
                Assert.Equal(ScrollBarVisibility.Auto, guide.VerticalScrollBarVisibility);
                Assert.Same(guide, guessing.Content);
                var about = Assert.IsType<TabItem>(tabs.Items[2]);
                Assert.Equal("About", about.Header);
                tabs.SelectedItem = about;
                Assert.Same(about, tabs.SelectedItem);
                Assert.Equal("Multiplayer", Assert.IsType<TabItem>(tabs.Items[3]).Header);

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

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TrackAttack.Data;
using TrackAttack.Models;
using TrackAttack.Views;

namespace TrackAttack.Tests;

public sealed class CooperativeHistoryViewTests
{
    [Fact]
    public async Task HistoryDisplaysDistinctCooperativeIconAndGuestName()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var repository = new SQLiteQuizHistoryRepository(Path.Combine(Path.GetTempPath(), $"history-{Guid.NewGuid():N}.db"));
                var view = new HistoryView(repository, "Host");
                var solo = new HistoryRow(new QuizSession());
                var coop = new HistoryRow(new QuizSession
                {
                    Config = new QuizConfig { IsCooperative = true },
                    CooperativeGuestNames = ["Guest"]
                });
                var grid = Assert.IsType<DataGrid>(view.FindName("HistoryGrid"));
                grid.ItemsSource = new[] { solo, coop };
                view.Measure(new Size(1400, 900));
                view.Arrange(new Rect(0, 0, 1400, 900));
                view.UpdateLayout();
                var icons = Descendants(grid).OfType<Grid>()
                    .Where(icon => icon.Name is "LocalSourceIcon" or "CooperativeSourceIcon").ToArray();
                Assert.Contains(icons, icon => ReferenceEquals(icon.DataContext, solo)
                    && icon.Name == "LocalSourceIcon" && icon.Visibility == Visibility.Visible);
                Assert.Contains(icons, icon => ReferenceEquals(icon.DataContext, coop)
                    && icon.Name == "LocalSourceIcon" && icon.Visibility == Visibility.Collapsed);
                Assert.Contains(icons, icon => ReferenceEquals(icon.DataContext, coop)
                    && icon.Name == "CooperativeSourceIcon" && icon.Visibility == Visibility.Visible);
                Assert.Contains(Descendants(grid).OfType<TextBlock>(), text => text.Text == "Guest");
                Assert.Equal("Not recorded", new HistoryRow(new QuizSession
                {
                    Config = new QuizConfig { IsCooperative = true }
                }).GuestLabel);
                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}

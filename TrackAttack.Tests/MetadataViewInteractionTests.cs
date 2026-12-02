using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using TrackAttack.Data;
using TrackAttack.Models;
using TrackAttack.Settings;
using TrackAttack.Views;

namespace TrackAttack.Tests;

[CollectionDefinition("Metadata WPF", DisableParallelization = true)]
public sealed class MetadataWpfCollection { }

[Collection("Metadata WPF")]
public sealed class MetadataViewInteractionTests
{
    [Fact]
    public async Task CandidateMenusAndCheckboxesStageFieldsFromDifferentRows()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var application = new App();
            Exception? failure = null;
            try
            {
                application.InitializeComponent();
                var flags = new FakeMetadataFlags();
                var view = new MetadataView(new AppSettings(), flags);
                var candidates = new MetadataSuggestionSelectionSet(
                    [Suggestion("First", "1990"), Suggestion("Second", "2000")]);
                var entry = new MetadataEditEntry();
                var related = new MetadataEditEntry();
                foreach (var track in new[] { entry, related })
                {
                    SetOriginal(track, "OriginalAlbum", "Original album");
                    SetOriginal(track, "OriginalArtist", "Original artist");
                }
                var entries = Assert.IsType<ObservableCollection<MetadataEditEntry>>(
                    typeof(MetadataView).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view));
                entries.Add(entry);
                entries.Add(related);
                SetField(view, "_candidateSelections", candidates);
                SetField(view, "_candidateTarget", entry);

                var grid = Assert.IsType<DataGrid>(view.FindName("CandidatesGrid"));
                grid.ItemsSource = candidates.Selections;
                grid.SelectedItem = candidates.Selections[1];
                SetField(view, "_candidateContextTarget", candidates.Selections[1]);
                var checkAll = Assert.IsType<MenuItem>(view.FindName("CheckCandidateRowMenu"));
                checkAll.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.False(candidates.Selections[0].StageTitle);
                Assert.True(candidates.Selections[1].StageTitle && candidates.Selections[1].StageYear);
                var uncheckAll = Assert.IsType<MenuItem>(view.FindName("UncheckCandidateRowMenu"));
                uncheckAll.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.False(candidates.Selections[1].StageTitle || candidates.Selections[1].StageYear);

                candidates.SetAll(candidates.Selections[0], true);
                var artistColumn = Assert.IsType<DataGridTemplateColumn>(grid.Columns[2]);
                var cell = Assert.IsType<DockPanel>(artistColumn.CellTemplate.LoadContent());
                cell.DataContext = candidates.Selections[1];
                var checkbox = Assert.IsType<CheckBox>(cell.Children[0]);
                checkbox.IsChecked = true;
                checkbox.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.False(candidates.Selections[0].StageArtist);
                Assert.True(candidates.Selections[1].StageArtist);
                candidates.SetField(candidates.Selections[1], MetadataSuggestionField.Year, true);
                Assert.IsType<CheckBox>(view.FindName("PropagateAlbumFieldsCheck")).IsChecked = true;

                var stage = Assert.IsType<Button>(view.FindName("StageCandidateButton"));
                stage.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal("First title", entry.Title);
                Assert.Equal("Second artist", entry.Artist);
                Assert.Equal("2000", entry.Year);
                Assert.Null(entry.SuggestionMatchScore);
                Assert.Contains("multiple", entry.SuggestionReviewStatus);
                Assert.Equal("First genre", related.Genre);
                Assert.Equal("2000", related.Year);
                Assert.Null(related.SuggestionMatchScore);
                VerifyPunctuationFilter(view, entries);
                VerifyFlaggedFilterAndClearing(view, entries, flags);
                VerifyResultFlags(flags);
                VerifyFlaggedScan(flags);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                application.Shutdown();
            }
            if (failure is null)
                completion.SetResult();
            else
                completion.SetException(failure);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    private static void VerifyFlaggedScan(FakeMetadataFlags flags)
    {
        var directory = Path.Combine(Path.GetTempPath(), "TrackAttackFlagTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "unreadable.mp3");
        try
        {
            File.WriteAllBytes(path, [0]);
            flags.SetFlaggedAsync([path], true).GetAwaiter().GetResult();
            var view = new MetadataView(new AppSettings(), flags);
            var oldContext = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                var scan = Assert.IsAssignableFrom<Task>(
                    typeof(MetadataView).GetMethod("ScanFolderAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(view, [directory, null]));
                var frame = new DispatcherFrame();
                _ = scan.ContinueWith(_ => Dispatcher.CurrentDispatcher.BeginInvoke(
                    new Action(() => frame.Continue = false)), TaskScheduler.FromCurrentSynchronizationContext());
                Dispatcher.PushFrame(frame);
                scan.GetAwaiter().GetResult();
            }
            finally { SynchronizationContext.SetSynchronizationContext(oldContext); }

            var grid = Assert.IsType<DataGrid>(view.FindName("MetadataGrid"));
            var entry = Assert.IsType<MetadataEditEntry>(Assert.Single(grid.Items.Cast<object>()));
            Assert.Equal(path, entry.FilePath);
            Assert.True(entry.IsFlaggedForReview);
            Assert.False(entry.IsEditable);
            Assert.IsType<CheckBox>(view.FindName("FlaggedCheck")).IsChecked = true;
            Assert.Single(grid.Items.Cast<object>());
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    private static void VerifyFlaggedFilterAndClearing(
        MetadataView view, ObservableCollection<MetadataEditEntry> entries, FakeMetadataFlags flags)
    {
        entries.Clear();
        var flagged = Track("Flagged", "Artist", "Album");
        flagged.IsFlaggedForReview = true;
        var clean = Track("Clean", "Artist", "Album");
        entries.Add(flagged);
        entries.Add(clean);
        flags.SetFlaggedAsync([flagged.FilePath], true).GetAwaiter().GetResult();
        var grid = Assert.IsType<DataGrid>(view.FindName("MetadataGrid"));
        var review = Assert.IsType<CheckBox>(view.FindName("NeedsReviewCheck"));
        var flaggedOnly = Assert.IsType<CheckBox>(view.FindName("FlaggedCheck"));
        review.IsChecked = true;
        Assert.Equal(new[] { flagged }, grid.Items.Cast<MetadataEditEntry>());
        flaggedOnly.IsChecked = true;
        Assert.False(review.IsChecked);
        Assert.Equal(new[] { flagged }, grid.Items.Cast<MetadataEditEntry>());
        Assert.Contains("Flagged for review", flagged.Status);

        grid.SelectedItem = flagged;
        Assert.IsType<Button>(view.FindName("ClearFlagsButton"))
            .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.False(flagged.IsFlaggedForReview);
        Assert.DoesNotContain(flagged.FilePath, flags.Paths);
        Assert.Empty(grid.Items.Cast<MetadataEditEntry>());
        Assert.Contains(flagged, entries);
        flags.SetFlaggedAsync([flagged.FilePath], true).GetAwaiter().GetResult();
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Assert.True(flagged.IsFlaggedForReview);
        Assert.Equal(new[] { flagged }, grid.Items.Cast<MetadataEditEntry>());
    }

    private static void VerifyResultFlags(FakeMetadataFlags flags)
    {
        const string path = @"C:\Music\result.mp3";
        const string replacedPath = @"C:\Music\replaced.mp3";
        var session = new QuizSession
        {
            Config = new QuizConfig { SourceType = "Test" },
            Results =
            [
                new SongResult
                {
                    Song = new Song { Title = "Song", Artist = "Artist", SourcePath = path },
                    MulliganSongs =
                    [
                        new MulliganSong("Replaced", "Artist", 2000) { SourcePath = replacedPath },
                        new MulliganSong("Old result", "Artist", 2000)
                    ]
                }
            ]
        };
        var results = new ResultsView(session, new SQLiteQuizHistoryRepository(@"C:\unused-test-history.db"), flags);
        results.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        var grid = Assert.IsType<DataGrid>(results.FindName("ResultsGrid"));
        var rows = grid.Items.Cast<ResultsRow>().ToArray();
        Assert.True(rows[0].CanFlag);
        Assert.False(rows[1].CanFlag);
        Assert.True(rows[2].CanFlag);
        results.Measure(new Size(1100, 700));
        results.Arrange(new Rect(0, 0, 1100, 700));
        results.UpdateLayout();
        var column = Assert.Single(grid.Columns.OfType<DataGridTemplateColumn>());
        Assert.Same(column, grid.Columns.Last());
        Assert.Equal(36, column.Width.Value);
        var cell = Assert.IsAssignableFrom<DependencyObject>(column.GetCellContent(rows[2]));
        var button = FindButton(cell);
        Assert.Equal(28, button.ActualWidth);
        Assert.Equal(26, button.ActualHeight);
        Assert.Equal("Flag this track for metadata review", button.ToolTip);
        Assert.Equal("Flag track for metadata review", AutomationProperties.GetName(button));
        var icon = Assert.IsType<System.Windows.Shapes.Path>(button.Content);
        Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(icon.Fill).Color);
        var resultRow = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(rows[2]));
        Assert.True(resultRow.ActualHeight <= 32, $"Flag icon makes the row too tall: {resultRow.ActualHeight}");
        var unavailableCell = Assert.IsAssignableFrom<DependencyObject>(column.GetCellContent(rows[1]));
        var unavailableButton = FindButton(unavailableCell);
        Assert.False(unavailableButton.IsEnabled);
        Assert.Contains("file path", Assert.IsType<string>(unavailableButton.ToolTip));
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Contains(path, flags.Paths);
        Assert.True(rows[2].IsFlagged);
        results.UpdateLayout();
        cell = Assert.IsAssignableFrom<DependencyObject>(column.GetCellContent(rows[2]));
        button = FindButton(cell);
        Assert.Equal("Clear metadata review flag", button.ToolTip);
        Assert.Equal("Clear metadata review flag", AutomationProperties.GetName(button));
        icon = Assert.IsType<System.Windows.Shapes.Path>(button.Content);
        Assert.NotEqual(Colors.Transparent, Assert.IsType<SolidColorBrush>(icon.Fill).Color);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.False(rows[2].IsFlagged);
        Assert.DoesNotContain(path, flags.Paths);
        var click = typeof(ResultsView).GetMethod("OnToggleMetadataFlagClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        click.Invoke(results, [new Button { DataContext = rows[0] }, new RoutedEventArgs()]);
        Assert.Contains(replacedPath, flags.Paths);
        flags.SetFlaggedAsync([replacedPath], false).GetAwaiter().GetResult();
        results.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        results.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Assert.False(rows[0].IsFlagged);
    }

    private static Button FindButton(DependencyObject parent)
        => FindButtonOrNull(parent) ?? throw new InvalidOperationException("The result flag button was not realized.");

    private static Button? FindButtonOrNull(DependencyObject parent)
    {
        if (parent is Button button)
            return button;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var found = FindButtonOrNull(VisualTreeHelper.GetChild(parent, index));
            if (found is not null)
                return found;
        }
        return null;
    }

    private static void SetField(MetadataView view, string name, object value)
        => typeof(MetadataView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(view, value);

    private static void VerifyPunctuationFilter(MetadataView view, ObservableCollection<MetadataEditEntry> entries)
    {
        entries.Clear();
        var punctuation = Track("It's a Song", "Artist", "Album");
        var symbol = Track("Song", "Artist + Guest", "Album");
        var clean = Track("Song", "Artist", "Album");
        var needsReview = Track("Song!", "Artist", "");
        foreach (var entry in new[] { punctuation, symbol, clean, needsReview })
            entries.Add(entry);

        var grid = Assert.IsType<DataGrid>(view.FindName("MetadataGrid"));
        var review = Assert.IsType<CheckBox>(view.FindName("NeedsReviewCheck"));
        var filter = Assert.IsType<CheckBox>(view.FindName("PunctuationCheck"));
        Assert.True(review.IsChecked);
        filter.IsChecked = true;
        Assert.False(review.IsChecked);
        Assert.Equal(new[] { punctuation, symbol, needsReview }, grid.Items.Cast<MetadataEditEntry>());

        review.IsChecked = true;
        Assert.Equal(new[] { needsReview }, grid.Items.Cast<MetadataEditEntry>());
        review.IsChecked = false;
        punctuation.Title = "Its a Song";
        typeof(MetadataView).GetMethod("RefreshGrid", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(view, null);
        Assert.Equal(new[] { symbol, needsReview }, grid.Items.Cast<MetadataEditEntry>());
        Assert.True(punctuation.IsModified);
        Assert.Contains(punctuation, entries);
        Assert.Contains("2 shown", Assert.IsType<TextBlock>(view.FindName("SummaryText")).Text);

        filter.IsChecked = false;
        Assert.Equal(4, grid.Items.Count);
        Assert.Contains(punctuation, grid.Items.Cast<MetadataEditEntry>());

        foreach (var width in new[] { 684.0, 984.0 })
        {
            view.Measure(new Size(width, 600));
            view.Arrange(new Rect(0, 0, width, 600));
            view.UpdateLayout();
            var minimumScore = Assert.IsType<TextBox>(view.FindName("MinimumMatchScoreText"));
            var scoreRight = minimumScore.TranslatePoint(new Point(minimumScore.ActualWidth, 0), view).X;
            var filterLeft = filter.TranslatePoint(new Point(), view).X;
            var reviewLeft = review.TranslatePoint(new Point(), view).X;
            Assert.True(scoreRight <= filterLeft, $"Score field overlaps punctuation filter: {scoreRight} > {filterLeft}");
            Assert.Equal(reviewLeft, filterLeft, precision: 1);
            var allocatedWidth = filter.ActualWidth;
            Assert.True(filterLeft + allocatedWidth <= width,
                $"Punctuation filter extends past the toolbar at width {width}");
            filter.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(filter.DesiredSize.Width <= allocatedWidth,
                $"Punctuation filter is clipped: needs {filter.DesiredSize.Width}, has {allocatedWidth}");
            var clearFlags = Assert.IsType<Button>(view.FindName("ClearFlagsButton"));
            var flaggedOnly = Assert.IsType<CheckBox>(view.FindName("FlaggedCheck"));
            var clearRight = clearFlags.TranslatePoint(new Point(clearFlags.ActualWidth, 0), view).X;
            var flaggedLeft = flaggedOnly.TranslatePoint(new Point(), view).X;
            Assert.Equal(reviewLeft, flaggedLeft, precision: 1);
            Assert.True(clearRight <= flaggedLeft, "Clear flags button overlaps flagged-only filter.");
            var flaggedWidth = flaggedOnly.ActualWidth;
            Assert.True(flaggedLeft + flaggedWidth <= width, "Flagged-only filter extends past the toolbar.");
            flaggedOnly.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(flaggedOnly.DesiredSize.Width <= flaggedWidth, "Flagged-only filter text is clipped.");
        }
    }

    private static MetadataEditEntry Track(string title, string artist, string album)
    {
        var entry = new MetadataEditEntry
        {
            FilePath = $@"C:\Music\{title}.mp3", Title = title, Artist = artist, Album = album, Genre = "Rock", Year = "2000"
        };
        SetOriginal(entry, "OriginalTitle", title);
        SetOriginal(entry, "OriginalArtist", artist);
        SetOriginal(entry, "OriginalAlbum", album);
        SetOriginal(entry, "OriginalGenre", entry.Genre);
        SetOriginal(entry, "OriginalYear", entry.Year);
        return entry;
    }

    private static void SetOriginal(MetadataEditEntry entry, string name, string value)
        => typeof(MetadataEditEntry).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(entry, value);

    private static MetadataSuggestion Suggestion(string prefix, string year)
        => new("Test", $"{prefix} title", $"{prefix} artist", $"{prefix} album", $"{prefix} genre",
            year, null, 90, 0, "", "", null);

    private sealed class FakeMetadataFlags : IMetadataFlagRepository
    {
        public HashSet<string> Paths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlySet<string>> GetFlaggedPathsAsync()
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(Paths, StringComparer.OrdinalIgnoreCase));

        public Task SetFlaggedAsync(IReadOnlyCollection<string> paths, bool flagged)
        {
            foreach (var path in paths)
            {
                if (flagged) Paths.Add(path);
                else Paths.Remove(path);
            }
            return Task.CompletedTask;
        }
    }
}

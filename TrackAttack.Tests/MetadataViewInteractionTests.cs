using System.Collections.ObjectModel;
using System.Collections;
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
using TrackAttack.Services;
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
                VerifyThemedSubmenu(application);
                VerifyHostLobbyFitsByDefault();
                VerifyScanRequiredNotice();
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

    private static void VerifyScanRequiredNotice()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TrackAttackScanNotice-" + Guid.NewGuid().ToString("N"));
        var music = Path.Combine(directory, "music");
        var cache = Path.Combine(directory, "cache");
        Directory.CreateDirectory(Path.Combine(music, "keep"));
        Directory.CreateDirectory(Path.Combine(music, "exclude"));
        var oldContext = SynchronizationContext.Current;
        try
        {
            CreateTrack(Path.Combine(music, "keep", "first.mp3"), "First", "Rock");
            CreateTrack(Path.Combine(music, "exclude", "second.mp3"), "Second", "Jazz");
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            ThemeManager.Apply(true);
            var constructor = typeof(QuizSetupView).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
                null, [typeof(IMusicSource), typeof(IQuizHistoryRepository), typeof(AppSettings), typeof(bool)], null)!;
            var view = Assert.IsType<QuizSetupView>(constructor.Invoke([
                new LocalFileMusicSource(cache), new SQLiteQuizHistoryRepository(Path.Combine(directory, "history.db")),
                new AppSettings { MusicDirectory = music }, false
            ]));
            var notice = Assert.IsType<Border>(view.FindName("ScanRequiredNotice"));
            var button = Assert.IsType<Button>(view.FindName("ScanRequiredButton"));
            var message = Assert.IsType<TextBlock>(view.FindName("ScanRequiredMessage"));
            var tabs = Assert.IsType<TabControl>(view.FindName("SetupTabs"));
            var genres = Assert.IsType<ListBox>(view.FindName("GenreList"));
            var scan = typeof(QuizSetupView).GetMethod("ScanAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.Equal(Visibility.Collapsed, notice.Visibility);
            Assert.True(WaitForScan(Assert.IsAssignableFrom<Task<bool>>(scan.Invoke(view, [null]))));
            Assert.Equal(new[] { "Jazz", "Rock" }, genres.Items.Cast<FilterChoice>().Select(choice => choice.Value));
            tabs.SelectedIndex = 1;
            view.Measure(new Size(990, 600));
            view.Arrange(new Rect(0, 0, 990, 600));
            view.UpdateLayout();
            Assert.IsType<TextBox>(view.FindName("MinLengthText")).Text = "0:00";
            var count = Assert.IsType<TextBlock>(view.FindName("MatchCountText"));
            var changes = 0;
            var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                TextBlock.TextProperty, typeof(TextBlock));
            EventHandler countChanged = (_, _) => changes++;
            descriptor.AddValueChanged(count, countChanged);
            var selectAll = typeof(QuizSetupView).GetMethod("OnSelectAllGenresClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
            selectAll.Invoke(view, [view, new RoutedEventArgs()]);
            descriptor.RemoveValueChanged(count, countChanged);
            Assert.All(genres.Items.Cast<FilterChoice>(), choice => Assert.True(choice.IsChecked));
            Assert.Equal("2 matching tracks", count.Text);
            Assert.Equal(0, changes);
            var clearAll = typeof(QuizSetupView).GetMethod("OnSelectNoGenresClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
            clearAll.Invoke(view, [view, new RoutedEventArgs()]);
            tabs.SelectedIndex = 0;

            var tree = Assert.IsType<TreeView>(view.FindName("MusicFolderTree"));
            var root = Assert.Single(tree.Items.Cast<object>());
            var menu = Assert.IsType<ContextMenu>(tree.ContextMenu);
            menu.ApplyTemplate();
            var menuBorder = Assert.IsType<Border>(menu.Template.FindName("MenuBorder", menu));
            Assert.Equal(Assert.IsType<SolidColorBrush>(Application.Current.FindResource("SurfaceBrush")).Color,
                Assert.IsType<SolidColorBrush>(menuBorder.Background).Color);
            var expand = Assert.IsType<MenuItem>(menu.Items[0]);
            var collapse = Assert.IsType<MenuItem>(menu.Items[1]);
            foreach (var item in new[] { expand, collapse })
            {
                item.ApplyTemplate();
                Assert.NotNull(item.Template.FindName("ItemBorder", item));
                Assert.Equal(Assert.IsType<SolidColorBrush>(Application.Current.FindResource("TextBrush")).Color,
                    Assert.IsType<SolidColorBrush>(item.Foreground).Color);
            }
            var expanded = root.GetType().GetProperty("IsExpanded")!;
            collapse.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.False((bool)expanded.GetValue(root)!);
            expand.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True((bool)expanded.GetValue(root)!);
            var children = Assert.IsAssignableFrom<IEnumerable>(root.GetType().GetProperty("Children")!.GetValue(root));
            var excluded = children.Cast<object>().Single(child =>
                (string)child.GetType().GetProperty("Name")!.GetValue(child)! == "exclude");
            excluded.GetType().GetProperty("IsChecked")!.SetValue(excluded, false);
            Assert.Equal(Visibility.Visible, notice.Visibility);
            Assert.Contains(genres.Items.Cast<FilterChoice>(), choice => choice.Value == "Jazz");

            foreach (var width in new[] { 690.0, 990.0 })
            foreach (var tab in Enumerable.Range(0, tabs.Items.Count))
            {
                tabs.SelectedIndex = tab;
                view.Measure(new Size(width, 600));
                view.Arrange(new Rect(0, 0, width, 600));
                view.UpdateLayout();
                Assert.Equal(Visibility.Visible, notice.Visibility);
                var buttonRight = button.TranslatePoint(new Point(button.ActualWidth, 0), view).X;
                Assert.True(button.ActualWidth > 0 && buttonRight <= width, "The scan notice button is clipped.");
                var buttonLeft = button.TranslatePoint(new Point(), view).X;
                var messageRight = message.TranslatePoint(new Point(message.ActualWidth, 0), view).X;
                Assert.True(messageRight <= buttonLeft, "The scan notice overlaps its button.");
                var messageHeight = message.ActualHeight;
                message.Measure(new Size(message.ActualWidth, double.PositiveInfinity));
                Assert.True(message.DesiredSize.Height <= messageHeight, "The scan notice text is clipped.");
                Assert.True(notice.ActualHeight > 0 && notice.TranslatePoint(new Point(), view).Y >= 0);
            }

            tabs.SelectedIndex = 1;
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.False(button.IsEnabled);
            var completion = Assert.IsType<TaskCompletionSource>(
                typeof(QuizSetupView).GetField("_scanCompletion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view));
            WaitForScan(completion.Task);
            Assert.Equal(Visibility.Collapsed, notice.Visibility);
            Assert.True(button.IsEnabled);
            Assert.Equal(new[] { "Rock" }, genres.Items.Cast<FilterChoice>().Select(choice => choice.Value));

            root = Assert.Single(tree.Items.Cast<object>());
            root.GetType().GetProperty("IsChecked")!.SetValue(root, true);
            Assert.Equal(Visibility.Visible, notice.Visibility);
            var source = Assert.IsType<ComboBox>(view.FindName("SourceCombo"));
            source.SelectedIndex = 2;
            Assert.Equal(Visibility.Collapsed, notice.Visibility);
            source.SelectedIndex = 0;
            Assert.Equal(Visibility.Visible, notice.Visibility);
            completion = Assert.IsType<TaskCompletionSource>(
                typeof(QuizSetupView).GetField("_scanCompletion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view));
            WaitForScan(completion.Task);
            Assert.Equal(Visibility.Collapsed, notice.Visibility);
        }
        finally
        {
            ThemeManager.Apply(false);
            SynchronizationContext.SetSynchronizationContext(oldContext);
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static void CreateTrack(string path, string title, string genre)
    {
        var frame = new byte[417];
        frame[0] = 0xff;
        frame[1] = 0xfb;
        frame[2] = 0x90;
        frame[3] = 0x64;
        using (var stream = File.Create(path))
            for (var index = 0; index < 50; index++)
                stream.Write(frame);
        using var tag = TagLib.File.Create(path);
        tag.Tag.Title = title;
        tag.Tag.Performers = ["Artist"];
        tag.Tag.Genres = [genre];
        tag.Save();
    }

    private static T WaitForScan<T>(Task<T> task)
    {
        WaitForScan((Task)task);
        return task.GetAwaiter().GetResult();
    }

    private static void WaitForScan(Task task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => Dispatcher.CurrentDispatcher.BeginInvoke(
                new Action(() => frame.Continue = false)), TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }

    private static void VerifyThemedSubmenu(App application)
    {
        var header = new MenuItem { Header = "Check Genre", Style = (Style)application.FindResource("ThemedSubmenuHeader") };
        var item = new MenuItem { Header = "Rock", Style = (Style)application.FindResource("ThemedSubmenuItem") };
        var menu = new Menu();
        menu.Items.Add(header);
        var window = new Window { Content = menu };
        header.Items.Add(item);
        header.ApplyTemplate();
        item.ApplyTemplate();
        var popup = Assert.IsType<Popup>(header.Template.FindName("PART_Popup", header));
        var border = Assert.IsType<Border>(popup.Child);
        border.Measure(new Size(400, 400));
        border.Arrange(new Rect(0, 0, border.DesiredSize.Width, border.DesiredSize.Height));
        Assert.True(item.ActualWidth > 0 && item.ActualHeight > 0);

        try
        {
            foreach (var dark in new[] { true, false, true })
            {
                ThemeManager.Apply(dark);
                var surface = Assert.IsType<SolidColorBrush>(application.FindResource("SurfaceBrush"));
                var text = Assert.IsType<SolidColorBrush>(application.FindResource("TextBrush"));
                var contextMenu = new ContextMenu { Style = (Style)application.FindResource("ThemedContextMenu") };
                var rootItem = new MenuItem { Header = "Select all", Style = (Style)application.FindResource("ThemedSubmenuItem") };
                contextMenu.Items.Add(rootItem);
                contextMenu.ApplyTemplate();
                var menuBorder = Assert.IsType<Border>(contextMenu.Template.FindName("MenuBorder", contextMenu));
                menuBorder.Measure(new Size(400, 400));
                menuBorder.Arrange(new Rect(0, 0, menuBorder.DesiredSize.Width, menuBorder.DesiredSize.Height));
                Assert.True(rootItem.ActualWidth > 0 && rootItem.ActualHeight > 0);
                Assert.Equal(surface.Color, Assert.IsType<SolidColorBrush>(menuBorder.Background).Color);
                Assert.Equal(surface.Color, Assert.IsType<SolidColorBrush>(border.Background).Color);
                Assert.Equal(text.Color, Assert.IsType<SolidColorBrush>(header.Foreground).Color);
                Assert.Equal(text.Color, Assert.IsType<SolidColorBrush>(item.Foreground).Color);
                Assert.NotEqual(surface.Color, text.Color);
            }
        }
        finally
        {
            window.Content = null;
            ThemeManager.Apply(false);
        }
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

    private static void VerifyHostLobbyFitsByDefault()
    {
        var window = new CooperativeHostWindow(_ => { });
        try
        {
            Assert.IsType<Border>(window.FindName("ReadyBanner")).Visibility = Visibility.Visible;
            Assert.IsType<TextBlock>(window.FindName("CopyStatusText")).Text = "Invitation copied. Share it privately.";
            Assert.IsType<TextBlock>(window.FindName("StatusText")).Text = "Guest connected. Configure a local quiz when ready.";
            var scroll = Assert.IsType<ScrollViewer>(window.Content);
            var clientSize = new Size(window.Width - 8, window.Height - 40);
            scroll.Measure(clientSize);
            scroll.Arrange(new Rect(clientSize));
            scroll.UpdateLayout();
            Assert.True(scroll.ExtentHeight <= scroll.ViewportHeight,
                $"Host lobby needs {scroll.ExtentHeight:F0} pixels but its viewport is {scroll.ViewportHeight:F0} pixels high.");
        }
        finally { window.Close(); }
    }

    private static void VerifyResultFlags(FakeMetadataFlags flags)
    {
        var competitive = new QuizSession
        {
            ProfileName = "Alice", CooperativeGuestNames = ["Bob"],
            Config = new QuizConfig { IsCooperative = true },
            HeadToHead = new HeadToHeadResult(1.5, 2, [], true) { GuestName = "Bob" }
        };
        var competitiveResults = new ResultsView(competitive, new SQLiteQuizHistoryRepository(@"C:\unused-test-history.db"), flags);
        var scoreboard = Assert.IsType<HeadToHeadScoreboard>(competitiveResults.FindName("CompetitiveScoreboard"));
        Assert.Equal("Bob wins!", Assert.IsType<TextBlock>(scoreboard.FindName("OutcomeText")).Text);
        Assert.Equal(Visibility.Collapsed, Assert.IsType<TextBlock>(competitiveResults.FindName("ScoreText")).Visibility);
        var scoreboardWindow = new Window { Content = competitiveResults };
        try
        {
            foreach (var dark in new[] { true, false })
            {
                ThemeManager.Apply(dark);
                var winner = Assert.IsType<Border>(scoreboard.FindName("GuestCard"));
                Assert.Equal(Assert.IsType<SolidColorBrush>(Application.Current.FindResource("CorrectSurfaceBrush")).Color,
                    Assert.IsType<SolidColorBrush>(winner.Background).Color);
            }
        }
        finally { scoreboardWindow.Content = null; ThemeManager.Apply(false); }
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
        var playAgain = Assert.IsType<Button>(results.FindName("PlayAgainButton"));
        var cooperativeStatus = Assert.IsType<TextBlock>(results.FindName("CooperativeStatusText"));
        bool requested = false;
        results.PlayAgainRequested += () => requested = true;
        results.SetCooperativeConnection(true);
        Assert.Equal("New co-op quiz", playAgain.Content);
        Assert.Contains("Guest connected", cooperativeStatus.Text);
        playAgain.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.True(requested);
        results.SetCooperativeConnection(false);
        Assert.Contains("reconnect", cooperativeStatus.Text);
        results.SetCooperativeConnection(null);
        Assert.Equal("Play Again", playAgain.Content);
        Assert.Equal(Visibility.Collapsed, cooperativeStatus.Visibility);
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

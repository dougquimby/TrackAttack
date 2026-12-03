using System.Collections;
using System.IO;
using System.Reflection;
using TrackAttack.Models;
using TrackAttack.Services;
using TrackAttack.Views;

namespace TrackAttack.Tests;

public sealed class FolderTreeExpansionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"TrackAttack-folder-tree-{Guid.NewGuid():N}");
    private static readonly Type NodeType = typeof(QuizSetupView).Assembly.GetType("TrackAttack.Views.MusicFolderNode", true)!;
    private static readonly MethodInfo Create = NodeType.GetMethod("Create")!;
    private static readonly MethodInfo SetInitialExpansion = typeof(QuizSetupView)
        .GetMethod("SetInitialFirstRootExpansion", BindingFlags.NonPublic | BindingFlags.Static)!;

    [Fact]
    public void FirstRootWithChildrenStartsExpandedButOtherNodesStayCollapsed()
    {
        var first = CreateRoot("first", withChild: true);
        var second = CreateRoot("second", withChild: true);
        SetExpansion([first, second], null);

        Assert.True(IsExpanded(first));
        Assert.False(IsExpanded(second));
        Assert.False(IsExpanded(Assert.Single(Children(first))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RefreshRetainsFirstRootsExpansion(bool expanded)
    {
        var previous = CreateRoot("first", withChild: true);
        NodeType.GetProperty("IsExpanded")!.SetValue(previous, expanded);
        var current = CreateRoot("first", withChild: true);
        SetExpansion([current], previous);

        Assert.Equal(expanded, IsExpanded(current));
    }

    [Fact]
    public void NewOrPreviouslyChildlessRootStartsExpandedWhenItHasChildren()
    {
        var previous = CreateRoot("first", withChild: false);
        var current = CreateRoot("first", withChild: true);
        SetExpansion([current], previous);
        Assert.True(IsExpanded(current));

        var replacement = CreateRoot("replacement", withChild: true);
        SetExpansion([replacement], previous);
        Assert.True(IsExpanded(replacement));
    }

    [Fact]
    public void EmptyAndChildlessTreesStayCollapsed()
    {
        var root = CreateRoot("first", withChild: false);
        SetExpansion([], null);
        SetExpansion([root], null);
        Assert.False(IsExpanded(root));
    }

    [Fact]
    public void CompiledFolderRulesMatchClosestRuleAndPreserveFirstDuplicate()
    {
        var root = Path.GetFullPath(_directory);
        var album = Path.Combine(root, "Artist", "Album");
        var rules = new[]
        {
            new MusicFolderRule { Path = root, Included = false },
            new MusicFolderRule { Path = Path.Combine(root, "artist"), Included = true },
            new MusicFolderRule { Path = album, Included = false },
            new MusicFolderRule { Path = album.ToUpperInvariant(), Included = true },
            new MusicFolderRule { Path = " ", Included = false }
        };
        var matcher = new MusicFolderSelection.Matcher(rules);
        foreach (var path in new[] { root, Path.Combine(root, "ARTIST"), album,
                     Path.Combine(album, "disc"), Path.Combine(root, "Artist2"), Path.GetPathRoot(root)! })
            Assert.Equal(MusicFolderSelection.IsIncluded(path, rules), matcher.IsIncluded(path));
        Assert.False(matcher.IsIncluded(album));
        Assert.True(new MusicFolderSelection.Matcher([]).IsIncluded(album));
    }

    [Fact]
    public void FolderTreeKeepsNestedReincludedAndExcludedSelections()
    {
        var included = Path.Combine(_directory, "artist", "album");
        var excluded = Path.Combine(included, "disc");
        Directory.CreateDirectory(excluded);
        var rules = new[]
        {
            new MusicFolderRule { Path = _directory, Included = false },
            new MusicFolderRule { Path = included, Included = true },
            new MusicFolderRule { Path = excluded, Included = false }
        };
        var issues = new List<LibraryScanIssue>();
        var tree = MusicFolderNode.Create(_directory, rules, issues);
        var actual = new List<MusicFolderRule>();
        tree.AddRules(actual);
        Assert.Empty(issues);
        Assert.Equal(rules.Select(rule => (rule.Path, rule.Included)),
            actual.Select(rule => (rule.Path, rule.Included)));
    }

    private object CreateRoot(string name, bool withChild)
    {
        var path = Path.Combine(_directory, name);
        Directory.CreateDirectory(withChild ? Path.Combine(path, "child", "grandchild") : path);
        var issues = new List<LibraryScanIssue>();
        var node = Create.Invoke(null, [path, Array.Empty<MusicFolderRule>(), issues])!;
        Assert.Empty(issues);
        return node;
    }

    private static void SetExpansion(object[] nodes, object? previous)
    {
        var typedNodes = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(NodeType))!;
        foreach (var node in nodes)
            typedNodes.Add(node);
        SetInitialExpansion.Invoke(null, [typedNodes, previous]);
    }

    private static bool IsExpanded(object node) => (bool)NodeType.GetProperty("IsExpanded")!.GetValue(node)!;
    private static IEnumerable<object> Children(object node)
        => ((IEnumerable)NodeType.GetProperty("Children")!.GetValue(node)!).Cast<object>();

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }
}

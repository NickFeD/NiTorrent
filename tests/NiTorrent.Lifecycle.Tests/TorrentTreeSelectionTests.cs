using NiTorrent.Domain.Torrents;
using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Presentation.Features.Torrents;
using NiTorrent.Presentation.Features.Torrents.Tree;
using Xunit;
using System.Collections.Specialized;

namespace NiTorrent.Lifecycle.Tests;

public class TorrentTreeSelectionTests
{
    [Theory]
    [InlineData(0, TorrentFilePriority.High)]
    [InlineData(1, TorrentFilePriority.Normal)]
    [InlineData(2, TorrentFilePriority.Low)]
    [InlineData(3, TorrentFilePriority.DoNotDownload)]
    public async Task FolderPriorityAppliesToUnloadedFilesAndSurvivesExpansion(int index, TorrentFilePriority priority)
    {
        var tree = new TorrentTreeModel([
            new TorrentFileEntry("folder/a.bin", 100, true),
            new TorrentFileEntry("folder/nested/b.bin", 200, false),
            new TorrentFileEntry("other.bin", 50, true)
        ]);
        var folder = TorrentTreeItemViewModel.CreateRootItems(tree).Single(x => x.IsFolder);
        folder.PriorityIndex = index;

        Assert.True(folder.Children.Single().IsPlaceholder);
        Assert.Equal(priority, folder.Priority);
        Assert.Equal(priority == TorrentFilePriority.DoNotDownload ? 50 : 350, tree.Root.SelectedSize);
        Assert.All(tree.GetFiles().Where(x => x.FullPath.StartsWith("folder/")), x => Assert.Equal(priority, x.Priority));
        Assert.Equal(TorrentFilePriority.Normal, tree.GetFiles().Single(x => x.FullPath == "other.bin").Priority);
        await folder.EnsureChildrenLoadedAsync();
        var nested = folder.Children.Single(x => x.IsFolder);
        await nested.EnsureChildrenLoadedAsync();
        Assert.Equal(index, nested.Children.Single().PriorityIndex);
    }

    [Fact]
    public async Task FilePriorityUpdatesMixedAncestorsAndLoadedSiblingsWithoutRebuildingTree()
    {
        var tree = new TorrentTreeModel([
            new TorrentFileEntry("folder/a.bin", 100, true),
            new TorrentFileEntry("folder/nested/b.bin", 200, true)
        ]);
        var folder = Assert.Single(TorrentTreeItemViewModel.CreateRootItems(tree));
        await folder.EnsureChildrenLoadedAsync();
        var nested = folder.Children.Single(x => x.IsFolder);
        await nested.EnsureChildrenLoadedAsync();
        var file = Assert.Single(nested.Children);
        var changed = new List<string?>();
        folder.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        file.PriorityIndex = 0;

        Assert.Equal("Разные", folder.PriorityText);
        Assert.Equal(-1, folder.PriorityIndex);
        Assert.Equal("Высокий", nested.PriorityText);
        Assert.Contains(nameof(folder.PriorityIndex), changed);
        Assert.Equal(300, tree.Root.SelectedSize);
        folder.PriorityIndex = 2;
        Assert.Same(file, Assert.Single(nested.Children));
        Assert.Equal("Низкий", file.PriorityText);
        Assert.Equal("Низкий", nested.PriorityText);
        Assert.All(tree.GetFiles(), x => Assert.Equal(TorrentFilePriority.Low, x.Priority));
    }

    [Fact]
    public void SkippingAllFilesDisablesConfirmationAndRestoringPriorityEnablesIt()
    {
        var vm = new TorrentPreviewViewModel(new TorrentPreview(false, "test", "hash", 100,
            [new TorrentFileEntry("a.bin", 100, true)]));
        var file = Assert.Single(vm.RootItems);
        file.PriorityIndex = 3;
        Assert.False(vm.CanConfirm);
        Assert.Equal(0, vm.Tree.Root.SelectedFileCount);
        Assert.False(Assert.Single(vm.GetFiles()).IsSelected);
        file.PriorityIndex = 2;
        Assert.True(vm.CanConfirm);
        Assert.Equal(100, vm.Tree.Root.SelectedSize);
        Assert.Equal(TorrentFilePriority.Low, Assert.Single(vm.GetFiles()).Priority);
    }

    [Fact]
    public async Task PreviewPrioritiesSurviveCatalogReload()
    {
        using var storage = new TemporaryStorage();
        var repository = new NiTorrent.Infrastructure.Torrents.JsonTorrentRepository(storage);
        var vm = new TorrentPreviewViewModel(new TorrentPreview(false, "test", "hash", 400, [
            new TorrentFileEntry("high.bin", 100, true) { Priority = TorrentFilePriority.High },
            new TorrentFileEntry("low.bin", 100, true) { Priority = TorrentFilePriority.Low },
            new TorrentFileEntry("normal.bin", 100, true),
            new TorrentFileEntry("skip.bin", 100, false)
        ]));
        var item = new TorrentDownload(Guid.NewGuid(), "hash", "test", storage.Root) { FileEntries = vm.GetFiles() };
        await repository.AddAsync(item, new NiTorrent.Application.Torrents.TorrentSource.TorrentBytes([1]), default);
        await repository.FlushAsync(default);
        var restored = await new NiTorrent.Infrastructure.Torrents.JsonTorrentRepository(storage).GetByIdAsync(item.Id, default);
        var files = restored!.FileEntries.ToDictionary(x => x.FullPath);
        Assert.Equal(TorrentFilePriority.High, files["high.bin"].Priority);
        Assert.Equal(TorrentFilePriority.Low, files["low.bin"].Priority);
        Assert.Equal(TorrentFilePriority.Normal, files["normal.bin"].Priority);
        Assert.Equal(TorrentFilePriority.DoNotDownload, files["skip.bin"].Priority);
        Assert.False(files["skip.bin"].IsSelected);
    }

    [Fact]
    public async Task NestedFileSelectionUpdatesAncestorTotalsWithoutLoadingSibling()
    {
        var tree = new TorrentTreeModel([
            new TorrentFileEntry("folder/a.bin", 100, true),
            new TorrentFileEntry("folder/nested/b.bin", 200, true),
            new TorrentFileEntry("other/c.bin", 300, false)
        ]);
        var roots = TorrentTreeItemViewModel.CreateRootItems(tree);
        var folder = roots.Single(x => x.Name == "folder");
        var other = roots.Single(x => x.Name == "other");
        Assert.True(other.Children.Single().IsPlaceholder);
        Assert.Equal(300, tree.Root.SelectedSize);

        await folder.EnsureChildrenLoadedAsync();
        var nested = folder.Children.Single(x => x.Name == "nested");
        await nested.EnsureChildrenLoadedAsync();
        nested.Children.Single().ToggleCommand.Execute(false);

        Assert.Equal(100, tree.Root.SelectedSize);
        Assert.Equal(600, tree.Root.TotalSize);
        Assert.Equal(1, tree.Root.SelectedFileCount);
        Assert.Equal("100 B", folder.SizeText);
        Assert.True(other.Children.Single().IsPlaceholder);
    }

    [Fact]
    public void SelectingCollapsedFolderUpdatesTotalsForUnloadedDescendants()
    {
        var tree = new TorrentTreeModel([
            new TorrentFileEntry("folder/a.bin", 100, true),
            new TorrentFileEntry("folder/nested/b.bin", 200, true),
            new TorrentFileEntry("other.bin", 50, true)
        ]);
        var folder = TorrentTreeItemViewModel.CreateRootItems(tree).Single(x => x.Name == "folder");
        folder.ToggleCommand.Execute(false);

        Assert.Equal(50, tree.Root.SelectedSize);
        Assert.Equal(1, tree.Root.SelectedFileCount);
        Assert.Equal("0 B", folder.SizeText);
        Assert.True(folder.Children.Single().IsPlaceholder);
        Assert.All(tree.GetFiles().Where(x => x.FullPath.StartsWith("folder/")), x => Assert.False(x.IsSelected));
        folder.ToggleCommand.Execute(true);
        Assert.Equal(350, tree.Root.SelectedSize);
        Assert.Equal(3, tree.Root.SelectedFileCount);
    }

    [Fact]
    public void SelectedSizeUsesDecimalUnitsAndZeroForUnselectedFile()
    {
        var tree = new TorrentTreeModel([
            new TorrentFileEntry("large.iso", 1_002_000_000, true),
            new TorrentFileEntry("small.txt", 500, false)
        ]);
        var items = TorrentTreeItemViewModel.CreateRootItems(tree);
        Assert.Equal("1 GB", items.Single(x => x.Name == "large.iso").SizeText);
        Assert.Equal("0 B", items.Single(x => x.Name == "small.txt").SizeText);
    }

    [Fact]
    public async Task ChangingSelectionKeepsTreeOrderAndDoesNotReloadOtherFolders()
    {
        TorrentFileEntry[] files = [
            new("folder/z.bin", 500, true),
            new("folder/a.bin", 100, true),
            new("later/c.bin", 300, true),
            new("later/b.bin", 200, true),
            new("root-z.bin", 400, true),
            new("root-a.bin", 50, true)
        ];
        var vm = new TorrentPreviewViewModel(new TorrentPreview(false, "test", "hash", 1550, files));
        var folder = vm.RootItems.Single(x => x.Name == "folder");
        var later = vm.RootItems.Single(x => x.Name == "later");
        await folder.EnsureChildrenLoadedAsync();
        var before = vm.RootItems.ToArray();
        var childrenBefore = folder.Children.ToArray();
        var changes = new List<NotifyCollectionChangedAction>();
        vm.RootItems.CollectionChanged += (_, e) => changes.Add(e.Action);
        folder.Children.CollectionChanged += (_, e) => changes.Add(e.Action);
        folder.Children.Single(x => x.Name == "a.bin").ToggleCommand.Execute(false);
        Assert.Equal(before, vm.RootItems);
        Assert.Equal(childrenBefore, folder.Children);
        Assert.Empty(changes);
        Assert.True(later.Children.Single().IsPlaceholder);
        Assert.Equal(1450, vm.Tree.Root.SelectedSize);
    }
}

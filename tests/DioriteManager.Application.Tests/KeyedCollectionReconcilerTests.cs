using System.Collections.ObjectModel;
using System.Collections.Specialized;
using DioriteManager.Application.Collections;

namespace DioriteManager.Application.Tests;

public sealed class KeyedCollectionReconcilerTests
{
    private sealed class Item(string key, int value)
    {
        public string Key { get; } = key;
        public int Value { get; set; } = value;
    }

    [Fact]
    public void Reconcile_UnchangedSource_RaisesNoCollectionChangesAndKeepsInstances()
    {
        var first = new Item("a", 1);
        var second = new Item("b", 2);
        var target = new ObservableCollection<Item> { first, second };
        var changes = RecordChanges(target);
        var created = 0;
        var updated = 0;

        KeyedCollectionReconciler.Reconcile(
            target,
            new[] { new Item("a", 1), new Item("b", 2) },
            item => item.Key,
            item => item.Key,
            _ => { created++; return new Item("new", 0); },
            (item, source) => { updated++; item.Value = source.Value; });

        Assert.Empty(changes);
        Assert.Equal(0, created);
        Assert.Equal(2, updated);
        Assert.Same(first, target[0]);
        Assert.Same(second, target[1]);
    }

    [Fact]
    public void Reconcile_ChangedExistingItem_UpdatesInstanceWithoutCollectionChange()
    {
        var existing = new Item("a", 1);
        var target = new ObservableCollection<Item> { existing };
        var changes = RecordChanges(target);

        KeyedCollectionReconciler.Reconcile(
            target,
            new[] { new Item("a", 9) },
            item => item.Key,
            item => item.Key,
            _ => throw new InvalidOperationException("Existing item must be reused."),
            (item, source) => item.Value = source.Value);

        Assert.Empty(changes);
        Assert.Same(existing, Assert.Single(target));
        Assert.Equal(9, existing.Value);
    }

    [Fact]
    public void Reconcile_AddsAndRemovesOnlyChangedKeys()
    {
        var first = new Item("a", 1);
        var stale = new Item("stale", 0);
        var third = new Item("c", 3);
        var target = new ObservableCollection<Item> { first, stale, third };
        var changes = RecordChanges(target);
        var created = 0;

        KeyedCollectionReconciler.Reconcile(
            target,
            new[] { new Item("a", 1), new Item("b", 2), new Item("c", 3) },
            item => item.Key,
            item => item.Key,
            source => { created++; return new Item(source.Key, source.Value); },
            (item, source) => item.Value = source.Value);

        Assert.Equal(1, created);
        Assert.Equal(["a", "b", "c"], target.Select(item => item.Key));
        Assert.Same(first, target[0]);
        Assert.Same(third, target[2]);
        Assert.Contains(changes, change => change.Action == NotifyCollectionChangedAction.Add);
        Assert.DoesNotContain(changes, change => change.Action == NotifyCollectionChangedAction.Reset);
    }

    [Fact]
    public void Reconcile_ReorderedSource_MovesExistingInstanceWithoutReset()
    {
        var first = new Item("a", 1);
        var second = new Item("b", 2);
        var target = new ObservableCollection<Item> { first, second };
        var changes = RecordChanges(target);

        KeyedCollectionReconciler.Reconcile(
            target,
            new[] { new Item("b", 2), new Item("a", 1) },
            item => item.Key,
            item => item.Key,
            _ => throw new InvalidOperationException("Existing items must be reused."),
            (item, source) => item.Value = source.Value);

        Assert.Equal(["b", "a"], target.Select(item => item.Key));
        Assert.Same(second, target[0]);
        Assert.Same(first, target[1]);
        Assert.Contains(changes, change => change.Action == NotifyCollectionChangedAction.Move);
        Assert.DoesNotContain(changes, change => change.Action == NotifyCollectionChangedAction.Reset);
    }

    [Fact]
    public void Reconcile_ReplacingWholeList_RemovesOldItemsBeforeInsertingNewOnes()
    {
        var target = new ObservableCollection<Item> { new("a", 1), new("b", 2) };
        var changes = RecordChanges(target);

        KeyedCollectionReconciler.Reconcile(
            target,
            new[] { new Item("c", 3), new Item("d", 4) },
            item => item.Key,
            item => item.Key,
            source => new Item(source.Key, source.Value),
            (item, source) => item.Value = source.Value);

        Assert.Equal(["c", "d"], target.Select(item => item.Key));
        Assert.Equal(
            [
                NotifyCollectionChangedAction.Remove,
                NotifyCollectionChangedAction.Remove,
                NotifyCollectionChangedAction.Add,
                NotifyCollectionChangedAction.Add
            ],
            changes.Select(change => change.Action));
    }

    private static List<NotifyCollectionChangedEventArgs> RecordChanges(ObservableCollection<Item> target)
    {
        var changes = new List<NotifyCollectionChangedEventArgs>();
        target.CollectionChanged += (_, args) => changes.Add(args);
        return changes;
    }
}

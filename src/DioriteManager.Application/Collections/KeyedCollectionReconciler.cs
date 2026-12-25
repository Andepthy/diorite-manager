using System.Collections.ObjectModel;
using System.Diagnostics;

namespace DioriteManager.Application.Collections;

/// <summary>
/// Updates an observable collection to match a keyed source while keeping existing
/// item instances and their realized UI containers. Only added, removed, moved, or
/// changed items raise collection notifications; an unchanged refresh raises none.
/// </summary>
public static class KeyedCollectionReconciler
{
    public static void Reconcile<TItem, TSource, TKey>(
        ObservableCollection<TItem> target,
        IReadOnlyList<TSource> desired,
        Func<TItem, TKey> itemKeySelector,
        Func<TSource, TKey> sourceKeySelector,
        Func<TSource, TItem> createItem,
        Action<TItem, TSource> updateItem)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(itemKeySelector);
        ArgumentNullException.ThrowIfNull(sourceKeySelector);
        ArgumentNullException.ThrowIfNull(createItem);
        ArgumentNullException.ThrowIfNull(updateItem);

        var desiredKeys = new HashSet<TKey>(desired.Select(sourceKeySelector));
        for (var index = target.Count - 1; index >= 0; index--)
        {
            if (!desiredKeys.Contains(itemKeySelector(target[index])))
            {
                // Remove stale items before inserting or moving desired items. This
                // avoids sliding old rows around during a playlist/list switch.
                target.RemoveAt(index);
            }
        }

        for (var desiredIndex = 0; desiredIndex < desired.Count; desiredIndex++)
        {
            var source = desired[desiredIndex];
            var key = sourceKeySelector(source);
            if (desiredIndex < target.Count &&
                EqualityComparer<TKey>.Default.Equals(itemKeySelector(target[desiredIndex]), key))
            {
                updateItem(target[desiredIndex], source);
                continue;
            }

            var existingIndex = FindExistingIndex(target, desiredIndex + 1, key, itemKeySelector);
            if (existingIndex >= 0)
            {
                target.Move(existingIndex, desiredIndex);
                updateItem(target[desiredIndex], source);
                continue;
            }

            target.Insert(desiredIndex, createItem(source));
            updateItem(target[desiredIndex], source);
        }

        Debug.Assert(target.Count == desired.Count, "Reconciliation must preserve exactly the desired item count.");
    }

    private static int FindExistingIndex<TItem, TKey>(
        ObservableCollection<TItem> target,
        int startIndex,
        TKey key,
        Func<TItem, TKey> itemKeySelector)
    {
        for (var index = startIndex; index < target.Count; index++)
        {
            if (EqualityComparer<TKey>.Default.Equals(itemKeySelector(target[index]), key))
            {
                return index;
            }
        }

        return -1;
    }
}

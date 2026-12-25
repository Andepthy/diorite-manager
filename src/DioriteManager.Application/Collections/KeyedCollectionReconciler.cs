using System.Collections.ObjectModel;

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

        for (var desiredIndex = 0; desiredIndex < desired.Count; desiredIndex++)
        {
            var source = desired[desiredIndex];
            var key = sourceKeySelector(source);
            var existingIndex = FindExistingIndex(target, desiredIndex, key, itemKeySelector);

            if (existingIndex < 0)
            {
                target.Insert(desiredIndex, createItem(source));
                continue;
            }

            if (existingIndex != desiredIndex)
            {
                target.Move(existingIndex, desiredIndex);
            }

            updateItem(target[desiredIndex], source);
        }

        // Anything left after the desired prefix is stale, including items that were
        // shifted to the tail while matching the desired order.
        while (target.Count > desired.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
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

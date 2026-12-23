namespace Koda.Core;

public enum PlaylistSort { Artist, Album }

public static class PlaylistOrder
{
    public static int Destination(int from, int anchor, bool after)
    {
        var slot = anchor + (after ? 1 : 0);
        return slot > from ? slot - 1 : slot;
    }

    // Keep the user's order within each group. Unknown credits go last.
    public static int[] SortedIndices(IReadOnlyList<Song> songs, PlaylistSort sort)
    {
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var indices = Enumerable.Range(0, songs.Count);
        string Artist(int i) => Taste.LeadArtist(songs[i]).Trim();
        string Album(int i) => songs[i].Album?.Title.Trim() ?? "";
        var ordered = sort == PlaylistSort.Artist
            ? indices.OrderBy(i => Artist(i).Length == 0).ThenBy(Artist, comparer)
                .ThenBy(i => Album(i).Length == 0).ThenBy(Album, comparer)
            : indices.OrderBy(i => Album(i).Length == 0).ThenBy(Album, comparer);
        return ordered.ToArray();
    }

    internal static bool Validate(int count, IReadOnlyList<int> order)
    {
        if (order.Count != count) throw new ArgumentException("Incomplete playlist order.");
        var seen = new bool[count];
        var changed = false;
        for (var i = 0; i < count; i++)
        {
            var index = order[i];
            if ((uint)index >= count || seen[index]) throw new ArgumentException("Invalid playlist order.");
            seen[index] = true;
            changed |= i != index;
        }
        return changed;
    }

    internal readonly record struct Move(string Id, string Before);

    // The order contains original row indices, never video IDs. Repeated videos have
    // distinct occurrence IDs. Keep a longest increasing subsequence in place, O(n log n).
    internal static List<Move> Plan(string?[] ids, int[] order)
    {
        var n = ids.Length;
        if (!Validate(n, order)) return [];
        var unique = new HashSet<string>(n, StringComparer.Ordinal);
        foreach (var id in ids)
            if (string.IsNullOrWhiteSpace(id) || !unique.Add(id))
                throw new InvalidOperationException("Some tracks have no unique playlist ID.");

        // A single drag usually changes only a few rows. Keep the unchanged
        // prefix and suffix out of the subsequence calculation.
        var start = 0;
        while (order[start] == start) start++;
        var end = n;
        while (order[end - 1] == end - 1) end--;
        n = end - start;
        var tails = new int[n];
        var previous = new int[n];
        var length = 0;
        for (var i = 0; i < n; i++)
        {
            int low = 0, high = length;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (order[start + tails[middle]] < order[start + i]) low = middle + 1;
                else high = middle;
            }
            previous[i] = low == 0 ? -1 : tails[low - 1];
            tails[low] = i;
            if (low == length) length++;
        }

        var last = tails[length - 1];
        var keep = new bool[n];
        for (var i = last; i >= 0; i = previous[i]) keep[i] = true;
        var moves = new List<Move>(n - length + 1);
        string At(int i) => ids[order[start + i]]!;
        // YouTube accepts moves before another occurrence. To append, build the
        // tail before the last anchor and put the anchor back in front of it.
        // This also keeps any unloaded continuation after the visible rows.
        var hasSuccessor = end < order.Length;
        for (var i = last + 1; i < n; i++) moves.Add(new(At(i), At(hasSuccessor ? n : last)));
        if (!hasSuccessor && last + 1 < n) moves.Add(new(At(last), At(last + 1)));
        for (var i = last - 1; i >= 0; i--)
            if (!keep[i]) moves.Add(new(At(i), At(i + 1)));
        return moves;
    }
}

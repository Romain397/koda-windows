namespace Koda.Core.Tests;

public class PlaylistOrderTests
{
    private static Song Track(string id, string artist, string? album) =>
        new(id, id, artist, [], album is null ? null : new AlbumRef(album, album), 60, null, false, null);

    [Fact]
    public void SortGroupsArtistsAndAlbumsStablyWithMissingCreditsLast()
    {
        Song[] songs =
        [
            Track("0", "Zoey", "C"),
            Track("1", "alex", "B"),
            Track("2", "Alex", null),
            Track("3", "Alex", "A"),
            Track("4", "Alex", "b"),
            Track("5", "", "A"),
            Track("6", "With guests", "B") with { Artists = [new(null, "Alex"), new(null, "Zoey")] },
        ];
        Assert.Equal([3, 1, 4, 6, 2, 0, 5], PlaylistOrder.SortedIndices(songs, PlaylistSort.Artist));
        Assert.Equal([3, 5, 1, 4, 6, 0, 2], PlaylistOrder.SortedIndices(songs, PlaylistSort.Album));
    }

    [Fact]
    public void AutoSortPersistsOnAlreadySortedListsAndManualMovesOverrideIt()
    {
        var folder = Path.Combine(Fixtures.Scratch, Guid.NewGuid().ToString());
        var library = new Library(folder);
        var list = library.CreatePlaylist("Local", [Track("a", "C", "B"), Track("b", "D", "A")]);
        Assert.True(library.ReorderPlaylist(list, [0, 1], autoSort: true));
        library.SetAutoSort("VLPLsample", true);
        library = new Library(folder);
        Assert.True(library.AutoSortEnabled("PLsample"));
        Assert.False(library.AutoSortEnabled("PLother"));
        library.AddToPlaylist([Track("c", "C", "A"), Track("d", "A", null)], list.Id);
        Assert.Equal(["d", "c", "a", "b"], library.UserPlaylist(list.Id)!.Songs.Select(s => s.Id));
        library.MoveSongs([0], 4, list.Id);
        library.AddToPlaylist([Track("e", "A", "A")], list.Id);
        var result = new Library(folder).UserPlaylist(list.Id)!;
        Assert.False(result.AutoSort);
        Assert.Equal(["c", "a", "b", "d", "e"], result.Songs.Select(s => s.Id));
    }

    [Fact]
    public void LargeVideoTilesUseTheFullPublicFrameAndLeaveSmallRowsAlone()
    {
        var small = new Uri("https://i.ytimg.com/vi/abcdefghijk/hqdefault.jpg?sqp=small");
        Assert.Equal(small, new Artwork(small).Resized(96));
        Assert.Equal(small, new Artwork(small, 400, 225).Resized(640));
        Assert.Equal("https://i.ytimg.com/vi/abcdefghijk/mqdefault.jpg", new Artwork(small).Resized(384).AbsoluteUri);
        Assert.Equal("https://i.ytimg.com/vi/abcdefghijk/hqdefault.jpg", new Artwork(small).Resized(640).AbsoluteUri);
    }

    [Fact]
    public void DragInsertionMatchesEveryGapIncludingBothEndsAndNeighbours()
    {
        for (int from = 0; from < 9; from++)
        for (int anchor = 0; anchor < 9; anchor++)
        foreach (bool after in new[] { false, true })
        {
            var expected = Enumerable.Range(0, 9).ToList();
            expected[from] = -1;
            expected.Insert(anchor + (after ? 1 : 0), from);
            expected.Remove(-1);
            Assert.Equal(expected.IndexOf(from), PlaylistOrder.Destination(from, anchor, after));
        }
    }

    [Fact]
    public void LocalOrderPersistsOnceAndRejectsStaleOrIncompleteEdits()
    {
        var folder = Path.Combine(Fixtures.Scratch, Guid.NewGuid().ToString());
        var library = new Library(folder);
        var list = library.CreatePlaylist("Local", [Track("a", "C", null), Track("b", "A", null), Track("c", "B", null)]);
        var changes = 0;
        library.Changed += () => changes++;
        Assert.False(library.ReorderPlaylist(list, [0, 1, 2]));
        Assert.Throws<ArgumentException>(() => library.ReorderPlaylist(list, [0, 1]));
        Assert.Throws<ArgumentException>(() => library.ReorderPlaylist(list, [0, 1, 1]));
        Assert.True(library.ReorderPlaylist(list, [1, 2, 0]));
        Assert.False(library.ReorderPlaylist(list, [2, 1, 0]));
        Assert.Equal(1, changes);
        Assert.Equal(["b", "c", "a"], new Library(folder).UserPlaylist(list.Id)!.Songs.Select(s => s.Id));
    }

    [Fact]
    public void MovesReproduceEveryPermutationOfSevenRowsWithoutTouchingTheNextPage()
    {
        var ids = Enumerable.Range(0, 7).Select(i => i.ToString()).ToArray();
        var order = Enumerable.Range(0, ids.Length).ToArray();
        void Check(int start)
        {
            if (start == order.Length)
            {
                var result = ids.Append("next page").ToList();
                foreach (var move in PlaylistOrder.Plan(ids, order))
                {
                    Assert.True(result.Remove(move.Id));
                    result.Insert(result.IndexOf(move.Before), move.Id);
                }
                Assert.Equal(order.Select(i => ids[i]).Append("next page"), result);
                return;
            }
            for (var i = start; i < order.Length; i++)
            {
                (order[i], order[start]) = (order[start], order[i]);
                Check(start + 1);
                (order[i], order[start]) = (order[start], order[i]);
            }
        }
        Check(0);
    }

    [Fact]
    public void LargePlaylistOnlySendsNecessaryMovesAndRejectsAmbiguousIds()
    {
        var ids = Enumerable.Range(0, 10000).Select(i => i.ToString()).ToArray();
        var order = Enumerable.Range(0, ids.Length).ToArray();
        Assert.Empty(PlaylistOrder.Plan(ids, order));
        (order[1], order[2]) = (order[2], order[1]);
        Assert.Single(PlaylistOrder.Plan(ids, order));
        Assert.Throws<InvalidOperationException>(() => PlaylistOrder.Plan(["a", null], [1, 0]));
        Assert.Throws<InvalidOperationException>(() => PlaylistOrder.Plan(["a", "a"], [1, 0]));
        Assert.Throws<ArgumentException>(() => PlaylistOrder.Plan(["a", "b"], [-1, 0]));
    }
}

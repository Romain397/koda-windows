namespace Koda.Core.Tests;

public class AlbumHighlightsTests
{
    private static SongStats Row(string id, string? album, int plays, double seconds, bool hasCover = true)
    {
        var art = hasCover ? new Artwork(new Uri($"https://example.test/{id}.jpg")) : null;
        var song = new Song(id, id, "Test", [], album is null ? null : new AlbumRef(album, "Same title"),
            180, art, false, 2026);
        return new SongStats(song, plays, seconds, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public void RanksWholeReleasesEvenWhenSomeSongsHaveNoArtwork()
    {
        SongStats[] rows =
        [
            Row("a", "one", 4, 250), Row("b", "two", 7, 450),
            Row("c", "one", 5, 400, false), Row("d", "three", 8, 100, false),
            Row("e", null, 100, 8000), Row("f", "other", 0, 60),
        ];
        var albums = AlbumHighlights.MostPlayed(rows);
        Assert.Equal(["one", "two"], albums.Select(a => a.Id));
        Assert.Equal(rows[0].Song.Artwork, albums[0].Artwork);
    }

    [Fact]
    public void UsesListeningTimeForTiesAndKeepsTheMostPlayedCover()
    {
        SongStats[] rows = [Row("a", "one", 1, 120), Row("b", "two", 4, 40), Row("c", "one", 3, 80)];
        var album = Assert.Single(AlbumHighlights.MostPlayed(rows, 1));
        Assert.Equal("one", album.Id);
        Assert.Equal(rows[2].Song.Artwork, album.Artwork);
        Assert.Empty(AlbumHighlights.MostPlayed([]));
    }
}

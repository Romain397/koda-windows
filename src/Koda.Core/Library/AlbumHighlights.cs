namespace Koda.Core;

/// <summary>Rank each release by the sum of plays of its tracks in this profile.</summary>
public static class AlbumHighlights
{
    public static AlbumSummary[] MostPlayed(IEnumerable<SongStats> stats, int limit = 10)
    {
        var albums = new Dictionary<string, (long Plays, double Seconds, SongStats? Cover)>(StringComparer.Ordinal);
        foreach (var row in stats)
        {
            if (row.Plays <= 0 || row.Song.Album is not { Id.Length: > 0 } album) continue;
            var value = albums.GetValueOrDefault(album.Id);
            value.Plays += row.Plays;
            value.Seconds += row.Seconds;
            if (row.Song.Artwork is not null && (value.Cover is null || row.Plays > value.Cover.Plays))
                value.Cover = row;
            albums[album.Id] = value;
        }
        return albums.Values.Where(a => a.Cover is not null)
            .OrderByDescending(a => a.Plays).ThenByDescending(a => a.Seconds)
            .ThenByDescending(a => a.Cover!.LastPlayed).Take(limit)
            .Select(a =>
            {
                var song = a.Cover!.Song;
                var album = song.Album!;
                return new AlbumSummary(album.Id, album.Title, song.ArtistLine, song.Artists, song.Year, null, song.Artwork);
            }).ToArray();
    }
}

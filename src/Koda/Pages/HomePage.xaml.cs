using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Koda.Core;
using Koda.Helpers;
using Koda.Playback;
using Koda.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Koda.Pages;

/// <summary>
/// Home, ported from the iOS/Mac HomeModel: the listener's own page first.
/// Daily mix (radios of the top artists' favourite songs, woven by Taste) above Quick
/// picks (songs like the last one played), then Recently played, Your top artists,
/// Charts, and YouTube Music's own shelves below. Someone new gets trending songs in
/// both places ("Start Here"). The last Home is a per-profile snapshot, shown on a
/// cold start and refreshed in place; one under half an hour old is not refetched.
/// </summary>
public sealed partial class HomePage : Page
{
    private sealed record Mix(string[] Artists, Song[] Songs, bool IsPersonal);

    private sealed record Saved(
        Mix? Mix, Song[] Picks, bool PicksPersonal, PlaylistSummary[] Charts, Song[] Trending,
        Shelf[] YouTube, Dictionary<string, Artwork> ArtistPhotos, DateTimeOffset LoadedAt, int Version);

    private const int SnapshotVersion = 1;
    private static readonly JsonSerializerOptions SnapshotJson = new() { PropertyNameCaseInsensitive = true };

    private Saved? _state;
    private int _navigation;
    private ArtistRef[] _topArtists = [];
    private AlbumSummary[] _albums = [];
    private int _albumIndex;
    private int _profileVersion = -1;
    private bool _loading;
    private Mix? _mix;
    private int _pickCount = 12;
    private double _topWidth;

    public HomePage()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateThemeButton();
        ActualThemeChanged += (_, _) => UpdateThemeButton();
        SongMenu.Attach(Picks, () => _state?.Picks ?? []);
    }

    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        Greeting.Text = DateTime.Now.Hour switch
        {
            >= 5 and < 12 => "Good morning",
            >= 12 and < 17 => "Good afternoon",
            >= 17 and < 22 => "Good evening",
            _ => "Up late",
        };

        _ = OpenAsync(++_navigation);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs args)
    {
        _navigation++;
        base.OnNavigatedFrom(args);
    }

    private async Task OpenAsync(int navigation)
    {
        var version = Profiles.HomeVersion;
        var path = Path.Combine(Profiles.ActiveFolder, "home-snapshot.json");
        var library = App.Library;
        RefreshButton.IsEnabled = false;
        // Compute the listening ranking once, away from the UI thread, for both
        // the cached page and the refreshed mix and artist photos.
        var cached = _profileVersion == version ? _state : null;
        var (saved, taste, artists, albums) = await Task.Run(() =>
        {
            var ranking = Taste.From(library);
            var stats = library.SongStats.Values;
            return (cached ?? ReadSnapshot(path), ranking, TopArtists(stats, ranking), AlbumHighlights.MostPlayed(stats));
        });
        if (navigation != _navigation) return;
        RefreshButton.IsEnabled = true;
        if (Profiles.IsSwitching) return;
        if (version != Profiles.HomeVersion)
        {
            _state = null;
            _albumIndex = 0;
            await RefreshAsync();
            return;
        }
        if (_profileVersion != version) _albumIndex = 0;
        _profileVersion = version;
        _topArtists = artists;
        _albums = albums;
        _state = saved;
        // A listener can still reach their music if the online Home is unavailable.
        if (_state is null && library.Recent is { Length: > 0 } recent)
        {
            _state = new Saved(new Mix(taste.Artists.Take(3).ToArray(), recent, true), recent, true, [], [], [], [],
                DateTimeOffset.MinValue, SnapshotVersion);
        }
        if (_state is not null)
        {
            Show(_state);
        }

        var fresh = _state is { } s && DateTimeOffset.Now - s.LoadedAt < TimeSpan.FromMinutes(30);
        if (!fresh)
        {
            await RefreshAsync(taste);
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        EngineHost.Music.ClearPageCache();
        _ = RefreshAsync();
    }

    private async Task RefreshAsync(Taste? ranking = null)
    {
        if (_loading || Profiles.IsSwitching)
        {
            return;
        }

        var version = Profiles.HomeVersion;
        var navigation = _navigation;
        var snapshotPath = Path.Combine(Profiles.ActiveFolder, "home-snapshot.json");
        var music = EngineHost.Music;
        var accountScope = music.Accounts.CacheScope;
        bool StillCurrent() => navigation == _navigation && version == Profiles.HomeVersion && !Profiles.IsSwitching
            && accountScope == music.Accounts.CacheScope;

        _loading = true;
        RefreshButton.IsEnabled = false;
        var hadContent = _state is not null;
        Error.Visibility = Visibility.Collapsed;
        if (!hadContent)
        {
            MixSkeleton.Content = Skeletons.Breathe(Skeletons.Block(380, 300, 20));
            PicksSkeleton.Content = Skeletons.Rows(4);
            SkeletonHost.Content = Skeletons.Shelves(2);
        }

        var library = App.Library;
        var recent = library.Recent;
        try
        {
            if (ranking is null)
            {
                var (updated, artists, albums) = await Task.Run(() =>
                {
                    var taste = Taste.From(library);
                    var stats = library.SongStats.Values;
                    return (taste, TopArtists(stats, taste), AlbumHighlights.MostPlayed(stats));
                });
                if (!StillCurrent()) return;
                ranking = updated;
                _topArtists = artists;
                _albums = albums;
            }
            _profileVersion = version;
            var taste = ranking;
            var explore = Try(music.ExploreAsync());
            var home = Try(music.HomeAsync());
            var charts = Try(music.ChartPlaylistsAsync());
            var picks = QuickPicksAsync(recent);
            await Task.WhenAll(explore, home, charts, picks);
            if (!StillCurrent()) return;
            if (explore.Result is null && home.Result is null && picks.Result.Length == 0)
            {
                throw MusicException.Network("home");
            }

            var trending = Trending(explore.Result);
            var youtube = (home.Result?.Shelves ?? []).Concat(
                (explore.Result?.Shelves ?? []).Where(s => s.Title != "Trending")).ToArray();
            var personal = picks.Result.Length > 0;
            var state = new Saved(_state?.Mix, personal ? picks.Result : trending, personal, charts.Result ?? [],
                trending, DedupeShelves(youtube), _state?.ArtistPhotos ?? [], DateTimeOffset.Now, SnapshotVersion);
            if (state.Mix is null && taste.IsEmpty && trending.Length > 0)
            {
                state = state with { Mix = StartHere(trending) };
            }

            _state = state;
            Show(state);
            ClearSkeletons();

            // The mix and the artist photos come after the page is up.
            var mix = await BuildMixAsync(taste, recent);
            if (!StillCurrent()) return;
            var photos = await ArtistPhotosAsync(state.ArtistPhotos, _topArtists);
            if (!StillCurrent()) return;
            _state = _state with
            {
                Mix = mix ?? _state.Mix ?? (trending.Length > 0 ? StartHere(trending) : null),
                ArtistPhotos = photos,
            };
            Show(_state);
            await WriteSnapshotAsync(snapshotPath, _state, StillCurrent);
        }
        catch (Exception error)
        {
            if (!StillCurrent()) return;
            if (hadContent)
            {
                App.Shell?.Note($"Home didn't refresh. {Errors.Describe(error)}");
            }
            else
            {
                Error.ShowError(error, () => _ = RefreshAsync());
            }
        }
        finally
        {
            ClearSkeletons();
            RefreshButton.IsEnabled = true;
            _loading = false;
        }
    }

    private void ClearSkeletons()
    {
        MixSkeleton.Content = null;
        PicksSkeleton.Content = null;
        SkeletonHost.Content = null;
    }

    private static async Task<T?> Try<T>(Task<T> task) where T : class
    {
        try
        {
            return await task;
        }
        catch (MusicException)
        {
            return null;
        }
    }

    // MARK: building

    /// <summary>Songs like the last one played; with no history yet, nothing (trending fills in).</summary>
    private static async Task<Song[]> QuickPicksAsync(Song[] recent)
    {
        if (recent.Length == 0)
        {
            return [];
        }

        try
        {
            var radio = await EngineHost.Music.RadioAsync(recent[0].Id);
            // What the listener asked to hear less of stays out of everything Home suggests.
            return [.. App.Library.Offerable(radio.Songs.Where(s => s.Id != recent[0].Id)).Take(20)];
        }
        catch (MusicException)
        {
            return [];
        }
    }

    /// <summary>Daily mix: a radio from each top artist's favourite song, woven together; the seeds
    /// and the last few songs played are left out, so the mix is something to go on to.</summary>
    private static async Task<Mix?> BuildMixAsync(Taste taste, Song[] recent)
    {
        if (taste.IsEmpty)
        {
            return null;
        }

        var radios = await Task.WhenAll(taste.Seeds.Select(async seed =>
        {
            try
            {
                return (await EngineHost.Music.RadioAsync(seed.Id)).Songs;
            }
            catch (MusicException)
            {
                return Array.Empty<Song>();
            }
        }));
        var skip = taste.Seeds.Select(s => s.Id).Concat(recent.Take(10).Select(s => s.Id));
        var songs = App.Library.Offerable(Taste.Weave(radios, skip));
        return songs.Length == 0 ? null : new Mix([.. taste.Artists.Take(3)], songs, true);
    }

    private static Mix StartHere(Song[] trending) =>
        new([.. trending.Select(Taste.LeadArtist).Distinct().Order().Take(3)], trending, false);

    private static Song[] Trending(ShelfPage? explore) =>
        App.Library.Offerable(explore?.Shelves.FirstOrDefault(s => s.Title == "Trending")?.Items
            .OfType<MusicItem.SongRecord>().Select(s => s.Value) ?? []);

    private static Shelf[] DedupeShelves(Shelf[] shelves)
    {
        var seen = new HashSet<string>();
        return [.. shelves.Where(s => seen.Add(s.Title))];
    }

    /// <summary>The listener's most-played artists that can be opened, strongest first.</summary>
    private static ArtistRef[] TopArtists(IEnumerable<SongStats> history, Taste ranking, int limit = 10)
    {
        var refs = new Dictionary<string, ArtistRef>();
        foreach (var stats in history)
        {
            if (stats.Song.Artists.FirstOrDefault() is { Id: not null } artist) refs[artist.Name] = artist;
        }

        return [.. ranking.Artists.Where(refs.ContainsKey).Select(n => refs[n]).Take(limit)];
    }

    private static async Task<Dictionary<string, Artwork>> ArtistPhotosAsync(Dictionary<string, Artwork> known, ArtistRef[] top)
    {
        var photos = new Dictionary<string, Artwork>();
        foreach (var artist in top)
            if (known.TryGetValue(artist.Id!, out var photo)) photos[artist.Id!] = photo;
        var missing = top.Select(a => a.Id!).Where(id => !photos.ContainsKey(id)).Distinct().ToArray();
        var found = await Task.WhenAll(missing.Select(async id =>
        {
            try
            {
                return (id, (await EngineHost.Music.ArtistAsync(id)).Artist.Artwork);
            }
            catch (MusicException)
            {
                return (id, (Artwork?)null);
            }
        }));
        foreach (var (id, art) in found)
        {
            if (art is not null) photos[id] = art;
        }

        return photos;
    }

    // MARK: drawing

    private void Show(Saved state)
    {
        Error.Visibility = Visibility.Collapsed;
        ShowMix(state.Mix ?? (state.Picks.Length > 0 && (state.PicksPersonal || App.Settings.ShowsGlobalContent)
            ? new Mix([], state.Picks, state.PicksPersonal) : null));
        var showGlobal = App.Settings.ShowsGlobalContent;
        var showPicks = state.Picks.Length > 0 && (state.PicksPersonal || showGlobal);
        PicksPanel.Visibility = showPicks ? Visibility.Visible : Visibility.Collapsed;
        Picks.ItemsSource = showPicks ? state.Picks.Take(_pickCount).ToArray() : [];

        var shelves = new List<ShelfView>();
        if (_albums.Length > 0)
            shelves.Add(ShelfView.Of("Most played albums", _albums.Select(a => (MusicItem)new MusicItem.AlbumRecord(a))));
        var recent = App.Library.Recent;
        if (recent.Length > 0)
        {
            shelves.Add(ShelfView.Of("Recently played", recent.Take(12).Select(s => (MusicItem)new MusicItem.SongRecord(s))));
        }

        var yours = _topArtists;
        if (yours.Length >= 3)
        {
            shelves.Add(new ShelfView("Your top artists", "Based on your listening", [.. yours.Select(a => CardItem.From(
                new MusicItem.ArtistRecord(new ArtistSummary(a.Id!, a.Name, null, state.ArtistPhotos.GetValueOrDefault(a.Id!)))) with { Subtitle = "" })]));
        }

        if (App.Settings.ShowsGlobalContent && state.Charts.Length > 0)
        {
            shelves.Add(new ShelfView("Charts", "Global and near you", [.. state.Charts.Select(p => CardItem.From(new MusicItem.PlaylistRecord(p)))]));
        }

        var ytShelves = state.YouTube;
        if (!App.Settings.ShowsGlobalContent)
        {
            ytShelves = ytShelves.Where(s => !s.Title.Contains("trend", StringComparison.OrdinalIgnoreCase)
                && !s.Title.Contains("chart", StringComparison.OrdinalIgnoreCase)
                && !s.Title.Contains("global", StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        shelves.AddRange(ytShelves.Select(ShelfView.From));
        Shelves.Shelves = shelves;
    }

    private bool HasMix => _mix is { Songs.Length: > 0 };
    private int FeatureCount => _albums.Length + (HasMix ? 1 : 0);
    private AlbumSummary? FeaturedAlbum => _albums.ElementAtOrDefault(_albumIndex - (HasMix ? 1 : 0));

    private void ShowMix(Mix? mix)
    {
        _mix = mix;
        MixCard.Visibility = FeatureCount == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (FeatureCount > 0) MixSkeleton.Content = null;
        ShowArtwork();
    }

    private void PreviousAlbum(object sender, RoutedEventArgs args) => TurnAlbum(-1);
    private void NextAlbum(object sender, RoutedEventArgs args) => TurnAlbum(1);

    private void TurnAlbum(int direction)
    {
        if (FeatureCount < 2) return;
        _albumIndex = (_albumIndex + direction + FeatureCount) % FeatureCount;
        ShowArtwork();
        GlassMotion.Scale(Sleeves, 0.94f, 1, 320);
    }

    private void ShowArtwork()
    {
        if (_albumIndex >= FeatureCount) _albumIndex = 0;
        var active = FeaturedAlbum;
        AlbumSwitcher.Visibility = FeatureCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        MixShuffle.Visibility = active is null ? Visibility.Visible : Visibility.Collapsed;
        MixTitle.Text = active?.Title ?? (_mix?.IsPersonal == true ? "Daily mix" : "Discover");
        MixArtists.Text = active?.ArtistLine ?? (_mix is { Artists.Length: > 0 } mix
            ? string.Join("  ·  ", mix.Artists) : $"{_mix?.Songs.Length ?? 0} songs");
        var primary = active?.Artwork ?? _mix?.Songs.FirstOrDefault(song => song.Artwork is not null)?.Artwork;
        Art.SetSource(FocusArt, primary);
        Backdrop.Paint(MixBackdrop, primary);
        var hint = active is null ? "View mix songs" : $"{active.Title} · {active.ArtistLine}";
        ToolTipService.SetToolTip(ArtworkButton, hint);
        ToolTipService.SetToolTip(MixTitle, hint);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ArtworkButton, hint);
        LayoutTop();
    }

    private void UpdateThemeButton()
    {
        var dark = ActualTheme == ElementTheme.Dark;
        ThemeLabel.Text = dark ? "Light mode" : "Dark mode";
        ThemeIcon.Glyph = dark ? "\uE706" : "\uE708";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ThemeButton, ThemeLabel.Text);
    }

    private void OnThemeClick(object sender, RoutedEventArgs args) =>
        ShellChrome.SetTheme(ActualTheme == ElementTheme.Dark ? Theme.Light : Theme.Dark);

    private async void OnFeaturedClick(object sender, RoutedEventArgs args)
    {
        if (FeaturedAlbum is not { } album)
        {
            OnMixPlayClick(sender, args);
            return;
        }
        var version = _navigation;
        FeaturedPlay.IsEnabled = false;
        try
        {
            var page = await EngineHost.Music.AlbumAsync(album.Id);
            if (version != _navigation || Profiles.IsSwitching || FeaturedAlbum?.Id != album.Id) return;
            if (page.Songs.Length == 0) { App.Shell?.Note("This album has no playable songs."); return; }
            await PlaybackService.Instance.PlayNowAsync(page.Songs[0], page.Songs);
        }
        catch (Exception error)
        {
            if (version == _navigation) App.Shell?.Note(Errors.Describe(error));
        }
        finally { FeaturedPlay.IsEnabled = true; }
    }

    private void OnArtClick(object sender, RoutedEventArgs args)
    {
        if (FeaturedAlbum is { } album) Navigator.Go(typeof(AlbumPage), album.Id);
        else OpenMix();
    }

    private void OnArtEnter(object sender, PointerRoutedEventArgs args) => GlassMotion.Scale(Sleeves, 0, 1.055f, 260);
    private void OnArtExit(object sender, PointerRoutedEventArgs args) => GlassMotion.Scale(Sleeves, 0, 1, 200);

    private void OnTopSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _topWidth = e.NewSize.Width;
        LayoutTop();
        if (e.PreviousSize.Height == 0 && e.NewSize.Height > 0) GlassMotion.Scale(Sleeves, 0.88f, 1, 550);
    }

    private void LayoutTop()
    {
        var width = _topWidth;
        if (width <= 0) return;
        var compact = width < 486;
        var size = width < 700 ? 146 : 196;
        ArtColumn.Width = new GridLength(compact ? 0 : size);
        ArtworkButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Sleeves.Height = size;
        HeroLayout.ColumnSpacing = compact ? 0 : width < 700 ? 16 : 26;
        HeroLayout.Padding = new Thickness(width < 700 ? 16 : 24);
        MixTitle.FontSize = width < 700 ? (MixTitle.Text.Length > 20 ? 23 : 30) : (MixTitle.Text.Length > 22 ? 32 : 42);
        MixCard.Height = width < 700 ? 198 : 246;
        var columns = Math.Clamp((int)(width / 278), 1, 4);
        if (Picks.ItemsPanelRoot is ItemsWrapGrid grid)
            grid.ItemWidth = Math.Max(160, Math.Floor(width / columns) - 1);
        var count = columns * (columns == 1 ? 4 : 3);
        if (count != _pickCount)
        {
            _pickCount = count;
            if (_state is { } state) Picks.ItemsSource = state.Picks.Take(count).ToArray();
        }
    }

    /// <summary>The picks' panel exists only once the list is loaded; its columns are sized then.</summary>
    private void OnPicksLoaded(object sender, RoutedEventArgs e) => LayoutTop();

    private void OnPickClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Song song && _state is { } state)
        {
            _ = PlaybackService.Instance.PlayNowAsync(song, state.Picks);
        }
    }

    private void OnMixPlayClick(object sender, RoutedEventArgs e)
    {
        if (_mix is { Songs.Length: > 0 } mix) _ = PlaybackService.Instance.PlayNowAsync(mix.Songs[0], mix.Songs);
    }

    private void OnMixShuffleClick(object sender, RoutedEventArgs e)
    {
        if (_mix is { } mix) _ = PlaybackService.Instance.ShuffleAsync(mix.Songs);
    }


    private void OpenMix()
    {
        if (_mix is { Songs.Length: > 0 } mix)
        {
            App.MixSongs = mix.Songs;
            Navigator.Go(typeof(SongsPage), "mix");
        }
    }

    // MARK: snapshot

    private static Saved? ReadSnapshot(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            var saved = JsonSerializer.Deserialize<Saved>(stream, SnapshotJson);
            // Older snapshots could have been written by a refresh from a different profile.
            return saved is { Version: SnapshotVersion, Picks: not null, Charts: not null, Trending: not null,
                YouTube: not null, ArtistPhotos: not null }
                ? saved
                : null;
        }
        catch (Exception)
        {
            return null; // an old or damaged snapshot only costs the fast start
        }
    }

    private static async Task WriteSnapshotAsync(string path, Saved state, Func<bool> stillCurrent)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await Task.Run(() =>
            {
                using var stream = File.Create(temporary);
                JsonSerializer.Serialize(stream, state, SnapshotJson);
            });
            if (stillCurrent()) File.Move(temporary, path, overwrite: true);
        }
        catch (Exception)
        {
            // Next launch loads from the network instead.
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.SeerrRequestRules.Services;

/// <summary>How far someone is in a season, counting only episodes that are in the library.</summary>
/// <param name="Total">Episodes in the library.</param>
/// <param name="Played">Episodes watched to the end.</param>
/// <param name="Started">Episodes watched or begun.</param>
/// <param name="Furthest">Place in the season (1 is the first episode) of the last one watched or begun.</param>
/// <param name="FurthestPlayed">The same, for ones watched to the end.</param>
public record Progress(int Total, int Played, int Started, int Furthest, int FurthestPlayed);

/// <summary>Reads watch history straight from Jellyfin.</summary>
public class WatchProgress(ILibraryManager library, IUserManager users, IUserDataManager data)
{
    public bool HasUser(Guid userId) => users.GetUserById(userId) is not null;

    /// <summary>Every copy of a show in the library: it can be in more than one, and Seerr's own link to it can be out of date.</summary>
    public IReadOnlyList<Series> Find(int tmdbId, int? tvdbId, Guid? jellyfinId)
    {
        var ids = new Dictionary<string, string> { [nameof(MetadataProvider.Tmdb)] = tmdbId.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (tvdbId is > 0)
        {
            ids[nameof(MetadataProvider.Tvdb)] = tvdbId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var found = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Series], Recursive = true, HasAnyProviderId = ids }).OfType<Series>().ToList();
        if (found.Count == 0 && jellyfinId is { } id && library.GetItemById(id) is Series linked)
        {
            found.Add(linked);
        }

        return found;
    }

    public Series? Series(Guid id) => library.GetItemById(id) as Series;

    /// <summary>Progress in one season. An episode that is there twice, or in several libraries, counts once.</summary>
    public Progress Read(IReadOnlyList<Series> shows, Guid userId, int season)
    {
        var user = users.GetUserById(userId);
        if (shows.Count == 0 || user is null)
        {
            return new Progress(0, 0, 0, 0, 0);
        }

        var episodes = library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            AncestorIds = shows.Select(s => s.Id).ToArray(),
            ParentIndexNumber = season,
            IsVirtualItem = false,
            Recursive = true
        }).OfType<Episode>().Where(e => e.IndexNumber is not null).ToList();
        if (episodes.Count == 0)
        {
            return new Progress(0, 0, 0, 0, 0);
        }

        var watched = data.GetUserDataBatch(episodes, user);
        var byNumber = new SortedDictionary<int, (bool Played, bool Started)>();
        foreach (var e in episodes)
        {
            watched.TryGetValue(e.Id, out var d);
            var played = d?.Played == true;
            var started = played || d?.PlaybackPositionTicks > 0;
            // One file can hold several episodes.
            var last = Math.Clamp(e.IndexNumberEnd ?? 0, e.IndexNumber!.Value, e.IndexNumber.Value + 50);
            for (var n = e.IndexNumber.Value; n <= last; n++)
            {
                byNumber.TryGetValue(n, out var known);
                byNumber[n] = (known.Played || played, known.Started || started);
            }
        }

        var places = byNumber.Values.Select((v, i) => (v.Played, v.Started, Place: i + 1)).ToList();
        return new Progress(
            places.Count,
            places.Count(p => p.Played),
            places.Count(p => p.Started),
            places.Where(p => p.Started).Select(p => p.Place).DefaultIfEmpty().Max(),
            places.Where(p => p.Played).Select(p => p.Place).DefaultIfEmpty().Max());
    }
}

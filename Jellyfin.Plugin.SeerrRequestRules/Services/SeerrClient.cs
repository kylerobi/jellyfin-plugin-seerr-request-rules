using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.SeerrRequestRules.Configuration;

namespace Jellyfin.Plugin.SeerrRequestRules.Services;

/// <summary>What Seerr calls the states of a request.</summary>
public enum RequestStatus
{
    Pending = 1,
    Approved = 2,
    Declined = 3,
    Failed = 4,
    Completed = 5
}

/// <summary>Seerr's permission bits this plugin looks at.</summary>
[Flags]
public enum Permissions
{
    None = 0,
    Admin = 2,
    ManageRequests = 16,
    AutoApprove = 128,
    AutoApproveMovie = 256,
    AutoApproveTv = 512,
    AutoApprove4k = 32768,
    AutoApprove4kMovie = 65536,
    AutoApprove4kTv = 131072
}

public record SeerrUser(int Id, string Name, Permissions Permissions, Guid? JellyfinId, DateTimeOffset Created)
{
    public bool IsAdmin => Permissions.HasFlag(Permissions.Admin);

    /// <summary>Seerr approves everything these people request, whatever their other permissions are.</summary>
    public bool AlwaysApproved => (Permissions & (Permissions.Admin | Permissions.ManageRequests)) != 0;
}

/// <summary>A show request.</summary>
public record SeerrRequest(int Id, RequestStatus Status, bool Is4k, int TmdbId, int MediaId, Guid? JellyfinSeriesId, SeerrUser By, IReadOnlyList<int> Seasons, DateTimeOffset Updated, JsonObject Raw);

public record SeerrSeason(int Number, int Episodes, DateOnly? Aired);

public record SeerrShow(string Title, int? TvdbId, IReadOnlyList<SeerrSeason> Seasons, IReadOnlyDictionary<int, int> Status, IReadOnlyList<SeerrRequest> Requests);

/// <summary>A default request limit. Limit 0 is no limit; Days 0 is a limit that never resets.</summary>
public record Quota(int Limit, int Days)
{
    public override string ToString() => Limit == 0 ? "no limit" : Days == 0 ? $"{Limit} in total" : $"{Limit} per {Days} {(Days == 1 ? "day" : "days")}";
}

public record Quotas(Quota Movie, Quota Tv);

/// <summary>Seerr answered, but not with what was asked for.</summary>
public class SeerrException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>Talks to Seerr (or Jellyseerr, its older name) with its API key.</summary>
public class SeerrClient(IHttpClientFactory http, SeerrSource source)
{
    private const int PageSize = 100;

    /// <summary>Whether there is an address and key to use at all.</summary>
    public bool Ready => source.Resolve(Plugin.Instance!.Configuration) is { } c && !string.IsNullOrWhiteSpace(c.SeerrUrl) && !string.IsNullOrWhiteSpace(c.SeerrApiKey);

    /// <summary>Checks an address and key. Returns the Seerr version or throws with a readable reason.</summary>
    public async Task<string> TestAsync(PluginConfiguration config, CancellationToken ct)
    {
        await SendAsync(HttpMethod.Get, "auth/me", null, ct, config: config).ConfigureAwait(false);
        var about = await SendAsync(HttpMethod.Get, "settings/about", null, ct, config: config).ConfigureAwait(false);
        return Text(about?["version"]) ?? "unknown";
    }

    /// <summary>How many requests wait for approval, movies included. Much lighter for Seerr than listing them.</summary>
    public async Task<int> PendingCountAsync(CancellationToken ct) =>
        Number((await SendAsync(HttpMethod.Get, "request/count", null, ct).ConfigureAwait(false))?["pending"]);

    /// <summary>Show requests, oldest first.</summary>
    public async Task<List<SeerrRequest>> RequestsAsync(string filter, int? userId, CancellationToken ct)
    {
        var found = await PagesAsync($"request?mediaType=tv&filter={filter}&sort=added{(userId is null ? string.Empty : "&requestedBy=" + userId)}", ct).ConfigureAwait(false);
        // A request made while the pages were read can move another one to the next page, where it's listed again.
        return found.Select(ReadRequest).OfType<SeerrRequest>().DistinctBy(r => r.Id).OrderBy(r => r.Id).ToList();
    }

    /// <summary>One request as it is now, or null when it's gone.</summary>
    public async Task<SeerrRequest?> RequestAsync(int id, CancellationToken ct)
    {
        try
        {
            return ReadRequest(await SendAsync(HttpMethod.Get, $"request/{id}", null, ct).ConfigureAwait(false));
        }
        catch (SeerrException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<SeerrShow> ShowAsync(int tmdbId, CancellationToken ct)
    {
        var tv = await SendAsync(HttpMethod.Get, $"tv/{tmdbId}", null, ct).ConfigureAwait(false);
        var info = tv?["mediaInfo"] as JsonObject;
        var seasons = Items(tv?["seasons"])
            .Select(s => new SeerrSeason(Number(s["seasonNumber"]), Number(s["episodeCount"]), DateOnly.TryParse(Text(s["airDate"]), CultureInfo.InvariantCulture, out var d) ? d : null))
            .ToList();
        var status = new Dictionary<int, int>();
        foreach (var s in Items(info?["seasons"]))
        {
            status[Number(s["seasonNumber"])] = Number(s["status"]);
        }

        return new SeerrShow(
            Text(tv?["name"]) ?? $"TMDB {tmdbId}",
            NumberOrNull(tv?["externalIds"]?["tvdbId"]),
            seasons,
            status,
            Items(info?["requests"]).Select(r => ReadRequest(r, tmdbId)).OfType<SeerrRequest>().ToList());
    }

    /// <summary>Leaves only these seasons in a request. Returns the seasons Seerr kept.</summary>
    public async Task<IReadOnlyList<int>> KeepSeasonsAsync(SeerrRequest request, IReadOnlyList<int> seasons, CancellationToken ct)
    {
        // Seerr empties every one of these that isn't sent along.
        var body = new JsonObject
        {
            ["mediaType"] = "tv",
            ["is4k"] = request.Is4k,
            ["seasons"] = new JsonArray(seasons.Select(s => (JsonNode)s).ToArray())
        };
        foreach (var name in new[] { "serverId", "profileId", "rootFolder", "languageProfileId", "tags" })
        {
            if (request.Raw[name] is { } value)
            {
                body[name] = value.DeepClone();
            }
        }

        var saved = ReadRequest(await SendAsync(HttpMethod.Put, $"request/{request.Id}", body, ct).ConfigureAwait(false), request.TmdbId, request.By);
        return saved?.Seasons ?? [];
    }

    public Task ApproveAsync(int id, CancellationToken ct) => SendAsync(HttpMethod.Post, $"request/{id}/approve", null, ct);

    public Task DeclineAsync(int id, CancellationToken ct) => SendAsync(HttpMethod.Post, $"request/{id}/decline", null, ct);

    public Task RetryAsync(int id, CancellationToken ct) => SendAsync(HttpMethod.Post, $"request/{id}/retry", null, ct);

    /// <summary>
    /// Requests a season as this person, so their own permissions and limits in Seerr count. Returns the request's id, or null
    /// when the season was already requested or is already there.
    /// </summary>
    public async Task<int?> RequestSeasonAsync(int seerrUserId, int tmdbId, int season, CancellationToken ct)
    {
        var body = new JsonObject { ["mediaType"] = "tv", ["mediaId"] = tmdbId, ["is4k"] = false, ["seasons"] = new JsonArray(season) };
        try
        {
            return NumberOrNull((await SendAsync(HttpMethod.Post, "request", body, ct, asUser: seerrUserId).ConfigureAwait(false))?["id"]);
        }
        catch (SeerrException ex) when (ex.Status == HttpStatusCode.Conflict)
        {
            return null;
        }
    }

    public async Task<List<SeerrUser>> UsersAsync(CancellationToken ct) =>
        (await PagesAsync("user?sort=created", ct).ConfigureAwait(false)).Select(ReadUser).OfType<SeerrUser>().DistinctBy(u => u.Id).ToList();

    /// <summary>The address on someone's Seerr account. Not part of <see cref="SeerrUser"/>, so it can't end up in a file or log.</summary>
    public async Task<string?> EmailAsync(int userId, CancellationToken ct) =>
        Text((await SendAsync(HttpMethod.Get, $"user/{userId}", null, ct).ConfigureAwait(false))?["email"]);

    public Task SetPermissionsAsync(int userId, Permissions permissions, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"user/{userId}/settings/permissions", new JsonObject { ["permissions"] = (int)permissions }, ct);

    /// <summary>The permissions new people get, and the request limits for everyone without their own.</summary>
    public async Task<(Permissions Permissions, Quotas Quotas)> DefaultsAsync(CancellationToken ct)
    {
        var main = await SendAsync(HttpMethod.Get, "settings/main", null, ct).ConfigureAwait(false);
        if (main?["defaultPermissions"] is null)
        {
            throw new InvalidOperationException("Seerr didn't return its default settings.");
        }

        Quota Read(string kind) => new(Number(main["defaultQuotas"]?[kind]?["quotaLimit"]), Number(main["defaultQuotas"]?[kind]?["quotaDays"]));
        return ((Permissions)Number(main["defaultPermissions"]), new Quotas(Read("movie"), Read("tv")));
    }

    // Seerr only changes the settings that are sent.
    public Task SetDefaultPermissionsAsync(Permissions permissions, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "settings/main", new JsonObject { ["defaultPermissions"] = (int)permissions }, ct);

    public Task SetDefaultQuotasAsync(Quotas quotas, CancellationToken ct)
    {
        static JsonObject Write(Quota q) => new() { ["quotaLimit"] = q.Limit, ["quotaDays"] = q.Days };
        return SendAsync(HttpMethod.Post, "settings/main", new JsonObject { ["defaultQuotas"] = new JsonObject { ["movie"] = Write(quotas.Movie), ["tv"] = Write(quotas.Tv) } }, ct);
    }

    private async Task<List<JsonObject>> PagesAsync(string path, CancellationToken ct)
    {
        var all = new List<JsonObject>();
        for (var skip = 0; ; skip += PageSize)
        {
            var page = await SendAsync(HttpMethod.Get, $"{path}&take={PageSize}&skip={skip}", null, ct).ConfigureAwait(false);
            var results = Items(page?["results"]).ToList();
            all.AddRange(results);
            if (results.Count == 0 || skip + PageSize >= Number(page?["pageInfo"]?["results"]))
            {
                return all;
            }
        }
    }

    private static SeerrRequest? ReadRequest(JsonObject? r) => ReadRequest(r, 0);

    private static SeerrRequest? ReadRequest(JsonObject? r, int tmdbId, SeerrUser? by = null)
    {
        by = ReadUser(r?["requestedBy"] as JsonObject) ?? by;
        if (r is null || by is null || Text(r["type"]) == "movie")
        {
            return null;
        }

        var media = r["media"];
        return new SeerrRequest(
            Number(r["id"]),
            (RequestStatus)Number(r["status"]),
            Text(r["is4k"]) == "true",
            NumberOrNull(media?["tmdbId"]) ?? tmdbId,
            Number(media?["id"]),
            Id(media?["jellyfinMediaId"]) ?? Id(media?["jellyfinMediaId4k"]),
            by,
            Items(r["seasons"]).Select(s => Number(s["seasonNumber"])).Distinct().Order().ToList(),
            Date(r["updatedAt"]),
            r);
    }

    private static SeerrUser? ReadUser(JsonObject? u) => NumberOrNull(u?["id"]) is not { } id ? null : new SeerrUser(
        id,
        new[] { "displayName", "username", "jellyfinUsername", "plexUsername" }.Select(n => Text(u![n])).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n) && !n.Contains('@', StringComparison.Ordinal)) ?? $"User {id}",
        (Permissions)Number(u!["permissions"]),
        Id(u["jellyfinUserId"]),
        Date(u["createdAt"]));

    private static IEnumerable<JsonObject> Items(JsonNode? node) => (node as JsonArray)?.OfType<JsonObject>() ?? [];

    private static int Number(JsonNode? node) => NumberOrNull(node) ?? 0;

    private static int? NumberOrNull(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

    private static string? Text(JsonNode? node) => node is JsonValue ? node.ToString() : null;

    private static Guid? Id(JsonNode? node) => Guid.TryParse(Text(node), out var id) ? id : null;

    private static DateTimeOffset Date(JsonNode? node) =>
        DateTimeOffset.TryParse(Text(node), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : default;

    private async Task<JsonObject?> SendAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct, int? asUser = null, PluginConfiguration? config = null)
    {
        var c = source.Resolve(config ?? Plugin.Instance!.Configuration);
        if (string.IsNullOrWhiteSpace(c.SeerrUrl) || string.IsNullOrWhiteSpace(c.SeerrApiKey))
        {
            throw new InvalidOperationException("Enter Seerr's address and API key first.");
        }

        if (!Uri.TryCreate(c.SeerrUrl.Trim().TrimEnd('/') + "/api/v1/", UriKind.Absolute, out var address)
            || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("Seerr's address must start with http:// or https://.");
        }

        // Checked here so that an error about the header can't put the key in the log.
        var key = c.SeerrApiKey.Trim();
        if (key.Any(ch => ch is <= ' ' or > '~'))
        {
            throw new InvalidOperationException("Seerr's API key has a space or a character that can't be part of a key.");
        }

        using var client = http.CreateClient(SameHostRedirects.ClientName);
        client.Timeout = TimeSpan.FromSeconds(100); // Seerr asks Sonarr and Radarr for their profiles whenever it lists requests
        client.MaxResponseContentBufferSize = 20 * 1024 * 1024;
        using var request = new HttpRequestMessage(method, new Uri(address, path));
        request.Headers.Add("X-Api-Key", key);
        request.Headers.Accept.ParseAdd("application/json");
        if (asUser is { } user)
        {
            request.Headers.Add("X-API-User", user.ToString(CultureInfo.InvariantCulture));
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        JsonObject? json = null;
        try
        {
            json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException) when (!response.IsSuccessStatusCode)
        {
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("Something other than Seerr answers at that address.");
        }

        if (!response.IsSuccessStatusCode)
        {
            var message = Text(json?["message"]) ?? Text(json?["error"]);
            throw new SeerrException(response.StatusCode, (int)response.StatusCode switch
            {
                401 => "Seerr refused the API key.",
                403 when message is null || message.Contains("access this endpoint", StringComparison.Ordinal) => "Seerr refused the API key.",
                404 when message is null => "Seerr wasn't found at that address.",
                _ => $"Seerr answered {(int)response.StatusCode}{(message is null ? "." : ": " + message)}"
            });
        }

        return json;
    }
}

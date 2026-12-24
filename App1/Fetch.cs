using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace App1;

public enum ReleaseFilter
{
    All,
    Stable,
    Beta,
    Alpha
}

public sealed class GitHubReleaseService
{
    private const string RepositoryApi = "https://api.github.com/repos/safeswing/blitzdx";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(3);
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly SemaphoreSlim _latestLock = new(1, 1);
    private readonly SemaphoreSlim _allLock = new(1, 1);

    private GitHubRelease? _latestCache;
    private DateTimeOffset _latestCacheTime;
    private IReadOnlyList<GitHubRelease>? _allCache;
    private DateTimeOffset _allCacheTime;

    public async Task<GitHubRelease> GetLatestReleaseAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && IsCacheFresh(_latestCacheTime) && _latestCache is not null)
        {
            return _latestCache;
        }

        await _latestLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && IsCacheFresh(_latestCacheTime) && _latestCache is not null)
            {
                return _latestCache;
            }

            _latestCache = await GetJsonAsync<GitHubRelease>(
                $"{RepositoryApi}/releases/latest",
                cancellationToken);
            _latestCacheTime = DateTimeOffset.UtcNow;
            return _latestCache;
        }
        finally
        {
            _latestLock.Release();
        }
    }

    public async Task<IReadOnlyList<GitHubRelease>> GetAllReleasesAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && IsCacheFresh(_allCacheTime) && _allCache is not null)
        {
            return _allCache;
        }

        await _allLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && IsCacheFresh(_allCacheTime) && _allCache is not null)
            {
                return _allCache;
            }

            var releases = new List<GitHubRelease>();

            // Paginate so the browser is not limited to just the first 100 releases.
            for (int page = 1; page <= 10; page++)
            {
                List<GitHubRelease> pageReleases = await GetJsonAsync<List<GitHubRelease>>(
                    $"{RepositoryApi}/releases?per_page=100&page={page}",
                    cancellationToken);

                releases.AddRange(pageReleases);
                if (pageReleases.Count < 100)
                {
                    break;
                }
            }

            _allCache = releases
                .OrderByDescending(release => release.PublishedAtUtc)
                .ToArray();
            _allCacheTime = DateTimeOffset.UtcNow;
            return _allCache;
        }
        finally
        {
            _allLock.Release();
        }
    }

    public static IEnumerable<GitHubRelease> FilterReleases(
        IEnumerable<GitHubRelease> releases,
        ReleaseFilter filter)
    {
        IEnumerable<GitHubRelease> ordered = releases
            .OrderByDescending(release => release.PublishedAtUtc);

        return filter switch
        {
            ReleaseFilter.Stable => ordered.Where(release =>
                !release.IsPrerelease &&
                !release.HasKeyword("beta") &&
                !release.HasKeyword("alpha")),

            // Every GitHub prerelease is included in both experimental filters,
            // even when its tag does not explicitly contain the matching word.
            ReleaseFilter.Beta => ordered.Where(release =>
                release.IsPrerelease || release.HasKeyword("beta")),

            ReleaseFilter.Alpha => ordered.Where(release =>
                release.IsPrerelease || release.HasKeyword("alpha")),

            _ => ordered
        };
    }

    private static bool IsCacheFresh(DateTimeOffset cachedAt)
    {
        return cachedAt != default && DateTimeOffset.UtcNow - cachedAt < CacheDuration;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd("BlitzX-Hub/1.0");
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    private static async Task<T> GetJsonAsync<T>(string url, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await Http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            string details = await response.Content.ReadAsStringAsync(cancellationToken);
            string message = BuildApiErrorMessage(response, details);
            throw new HttpRequestException(message, null, response.StatusCode);
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        T? result = await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken);
        return result ?? throw new InvalidDataException("GitHub returned an empty or invalid response.");
    }

    private static string BuildApiErrorMessage(HttpResponseMessage response, string responseBody)
    {
        if (response.StatusCode == HttpStatusCode.Forbidden &&
            response.Headers.TryGetValues("X-RateLimit-Remaining", out IEnumerable<string>? remainingValues) &&
            string.Equals(remainingValues.FirstOrDefault(), "0", StringComparison.Ordinal))
        {
            if (response.Headers.TryGetValues("X-RateLimit-Reset", out IEnumerable<string>? resetValues) &&
                long.TryParse(resetValues.FirstOrDefault(), out long resetUnix))
            {
                DateTimeOffset resetTime = DateTimeOffset.FromUnixTimeSeconds(resetUnix).ToLocalTime();
                return $"GitHub's unauthenticated API limit has been reached. Try again after {resetTime:HH:mm}.";
            }

            return "GitHub's unauthenticated API limit has been reached. Try again later.";
        }

        string detail = string.IsNullOrWhiteSpace(responseBody)
            ? response.ReasonPhrase ?? "Unknown error"
            : responseBody;

        if (detail.Length > 220)
        {
            detail = detail[..220] + "...";
        }

        return $"GitHub returned {(int)response.StatusCode} ({response.ReasonPhrase}): {detail}";
    }
}

public sealed class GitHubRelease
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = string.Empty;

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = string.Empty;

    [JsonPropertyName("published_at")]
    public string? PublishedAt { get; set; }

    [JsonPropertyName("created_at")]
    public string? CreatedAt { get; set; }

    [JsonPropertyName("prerelease")]
    public bool IsPrerelease { get; set; }

    [JsonPropertyName("draft")]
    public bool IsDraft { get; set; }

    [JsonPropertyName("assets")]
    public List<GitHubReleaseAsset> Assets { get; set; } = new();

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? TagName : Name.Trim();

    [JsonIgnore]
    public DateTimeOffset PublishedAtUtc
    {
        get
        {
            if (DateTimeOffset.TryParse(PublishedAt, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out DateTimeOffset published))
            {
                return published.ToUniversalTime();
            }

            if (DateTimeOffset.TryParse(CreatedAt, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out DateTimeOffset created))
            {
                return created.ToUniversalTime();
            }

            return DateTimeOffset.MinValue;
        }
    }

    [JsonIgnore]
    public string PublishedLabel => PublishedAtUtc == DateTimeOffset.MinValue
        ? "Publication date unavailable"
        : $"Published {PublishedAtUtc.ToLocalTime():MMM d, yyyy}";

    [JsonIgnore]
    public GitHubReleaseAsset? PreferredAsset =>
        Assets.FirstOrDefault(asset => asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        ?? Assets.FirstOrDefault();

    [JsonIgnore]
    public bool HasDownloadAsset => PreferredAsset is not null;

    [JsonIgnore]
    public string AssetLabel => PreferredAsset is null
        ? "No downloadable assets"
        : $"{PreferredAsset.Name}  ·  {PreferredAsset.SizeLabel}";

    [JsonIgnore]
    public string BadgeLabel
    {
        get
        {
            if (HasKeyword("beta")) return "BETA";
            if (HasKeyword("alpha")) return "ALPHA";
            return IsPrerelease ? "PRE-RELEASE" : "STABLE";
        }
    }

    public bool HasKeyword(string keyword)
    {
        return DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
               TagName.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class GitHubReleaseAsset
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("browser_download_url")]
    public string BrowserDownloadUrl { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonIgnore]
    public string SizeLabel => Size <= 0
        ? "Size unavailable"
        : $"{Size / (1024d * 1024d):0.#} MB";
}

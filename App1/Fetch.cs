using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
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

            // Untagged prereleases default to beta; alpha releases stay in the alpha channel.
            ReleaseFilter.Beta => ordered.Where(release =>
                release.HasKeyword("beta") ||
                (release.IsPrerelease && !release.HasKeyword("alpha"))),

            ReleaseFilter.Alpha => ordered.Where(release => release.HasKeyword("alpha")),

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

    [JsonPropertyName("body")]
    public string? Body { get; set; }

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
    public GitHubReleaseAsset? PreferredAsset => Assets
        .Where(asset => ReleaseAssetFiles.IsSupported(asset.Name) &&
                        Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out Uri? uri) &&
                        uri.Scheme == Uri.UriSchemeHttps)
        .OrderBy(asset => ReleaseAssetFiles.Preference(asset.Name))
        .FirstOrDefault();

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

public sealed record DownloadProgress(long BytesDownloaded, long? TotalBytes);

public static class ReleaseDownloader
{
    private static readonly HttpClient Http = CreateHttpClient();

    public static async Task<string> DownloadAsync(
        string downloadUrl,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken,
        long maxBytesPerSecond = 1_572_864)
    {
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidDataException("The release download URL must use HTTPS.");
        }

        string downloadDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BlitzX Hub", "Downloads");
        Directory.CreateDirectory(downloadDirectory);

        string key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(downloadUrl)));
        string partialPath = Path.Combine(downloadDirectory, $"{key}.partial");
        string extension = Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? downloadUri)
            ? Path.GetExtension(downloadUri.AbsolutePath)
            : string.Empty;
        if (string.IsNullOrWhiteSpace(extension) || extension.Length > 12)
        {
            extension = ".bin";
        }
        string completedPath = Path.Combine(downloadDirectory, $"{key}{extension}");
        if (File.Exists(completedPath))
        {
            return completedPath;
        }

        long existingBytes = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
        using HttpResponseMessage response = await SendWithRetryAsync(uri, existingBytes, cancellationToken);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existingBytes > 0)
        {
            File.Delete(partialPath);
            return await DownloadAsync(downloadUrl, progress, cancellationToken);
        }
        response.EnsureSuccessStatusCode();

        bool append = existingBytes > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        if (append && response.Content.Headers.ContentRange?.From != existingBytes)
        {
            throw new InvalidDataException("The server returned an unexpected download range. Try again to restart the download.");
        }
        if (!append)
        {
            existingBytes = 0;
        }

        long? totalBytes = response.Content.Headers.ContentRange?.Length ??
            (response.Content.Headers.ContentLength is long contentLength
                ? contentLength + existingBytes
                : null);
        progress?.Report(new DownloadProgress(existingBytes, totalBytes));

        await using Stream input = await response.Content.ReadAsStreamAsync(cancellationToken);
        long downloaded = existingBytes;
        var speedLimitClock = System.Diagnostics.Stopwatch.StartNew();
        long newlyDownloaded = 0;
        await using (var output = new FileStream(
            partialPath,
            append ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            byte[] buffer = new byte[128 * 1024];
            while (true)
            {
                int read = await input.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    break;
                }

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                downloaded += read;
                newlyDownloaded += read;
                progress?.Report(new DownloadProgress(downloaded, totalBytes));

                if (maxBytesPerSecond > 0)
                {
                    TimeSpan expectedElapsed = TimeSpan.FromSeconds(newlyDownloaded / (double)maxBytesPerSecond);
                    TimeSpan remainingDelay = expectedElapsed - speedLimitClock.Elapsed;
                    if (remainingDelay > TimeSpan.Zero)
                    {
                        await Task.Delay(remainingDelay, cancellationToken);
                    }
                }
            }

            await output.FlushAsync(cancellationToken);
        }

        if (totalBytes is long expectedBytes && downloaded != expectedBytes)
        {
            throw new EndOfStreamException("The download stopped before the complete release was received. Try again to resume it.");
        }

        File.Move(partialPath, completedPath, overwrite: true);
        return completedPath;
    }

    private static async Task<HttpResponseMessage> SendWithRetryAsync(
        Uri uri,
        long existingBytes,
        CancellationToken cancellationToken)
    {
        const int maxRetries = 4;
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (existingBytes > 0)
            {
                request.Headers.Range = new RangeHeaderValue(existingBytes, null);
            }

            try
            {
                return await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }
            catch (HttpRequestException) when (!cancellationToken.IsCancellationRequested && attempt < maxRetries)
            {
                int delayMilliseconds = 500 * (1 << attempt);
                await Task.Delay(delayMilliseconds, cancellationToken);
            }
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BlitzX-Hub/1.0");
        return client;
    }
}

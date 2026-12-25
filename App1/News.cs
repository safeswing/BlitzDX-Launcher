using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;

namespace App1;

public sealed class GitHubNewsService
{
    private const string NewsFolderApi = "https://api.github.com/repos/safeswing/blitzdx/contents/News?ref=Master_x64";
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(15);

    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private IReadOnlyList<GitHubNewsItem>? _cache;
    private DateTimeOffset _cacheTime;

    public async Task<IReadOnlyList<GitHubNewsItem>> GetNewsAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && _cache is not null && DateTimeOffset.UtcNow - _cacheTime < CacheDuration)
        {
            return _cache;
        }

        await _loadLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && _cache is not null && DateTimeOffset.UtcNow - _cacheTime < CacheDuration)
            {
                return _cache;
            }

            using HttpResponseMessage response = await Http.GetAsync(NewsFolderApi, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            List<NewsFileEntry> entries = await JsonSerializer.DeserializeAsync<List<NewsFileEntry>>(
                stream, JsonOptions, cancellationToken) ?? new List<NewsFileEntry>();

            NewsFileEntry[] files = entries
                .Where(entry => string.Equals(entry.Type, "file", StringComparison.OrdinalIgnoreCase) &&
                                entry.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) &&
                                Uri.TryCreate(entry.DownloadUrl, UriKind.Absolute, out Uri? uri) &&
                                uri.Scheme == Uri.UriSchemeHttps &&
                                string.Equals(uri.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var items = new List<GitHubNewsItem>(files.Length);
            foreach (NewsFileEntry file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string contents = await Http.GetStringAsync(file.DownloadUrl, cancellationToken);
                DateTimeOffset modifiedAt = await GetLastModifiedAsync(file.Path, cancellationToken);
                GitHubNewsItem item = GitHubNewsItem.Parse(file.Name, contents, modifiedAt);
                if (item.HasContent)
                {
                    items.Add(item);
                }
            }

            _cache = items;
            _cacheTime = DateTimeOffset.UtcNow;
            return _cache;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private static async Task<DateTimeOffset> GetLastModifiedAsync(string path, CancellationToken cancellationToken)
    {
        string url = $"https://api.github.com/repos/safeswing/blitzdx/commits?path={Uri.EscapeDataString(path)}&per_page=1";
        try
        {
            using HttpResponseMessage response = await Http.GetAsync(url, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            List<CommitEntry> commits = await JsonSerializer.DeserializeAsync<List<CommitEntry>>(
                stream, JsonOptions, cancellationToken) ?? new List<CommitEntry>();
            CommitEntry? latest = commits.FirstOrDefault();
            return latest?.Commit?.Committer?.Date ??
                   latest?.Commit?.Author?.Date ??
                   DateTimeOffset.MinValue;
        }
        catch (HttpRequestException)
        {
            return DateTimeOffset.MinValue;
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BlitzX-Hub/1.0");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    private sealed class NewsFileEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("type")]
        public string Type { get; set; } = string.Empty;

        [JsonPropertyName("path")]
        public string Path { get; set; } = string.Empty;

        [JsonPropertyName("download_url")]
        public string DownloadUrl { get; set; } = string.Empty;
    }

    private sealed class CommitEntry
    {
        [JsonPropertyName("commit")]
        public CommitDetails? Commit { get; set; }
    }

    private sealed class CommitDetails
    {
        [JsonPropertyName("author")]
        public CommitPerson? Author { get; set; }

        [JsonPropertyName("committer")]
        public CommitPerson? Committer { get; set; }
    }

    private sealed class CommitPerson
    {
        [JsonPropertyName("date")]
        public DateTimeOffset? Date { get; set; }
    }
}

public sealed class GitHubNewsItem
{
    private static readonly string[] RecognizedTags =
    {
        "Engine", "Blog", "Community", "Launcher", "Major", "Release", "Technology", "Code", "Programming", "Tech"
    };

    private GitHubNewsItem(
        string sourceName,
        string? title,
        string? description,
        IReadOnlyList<string> tags,
        DateTimeOffset lastModifiedUtc)
    {
        SourceName = sourceName;
        Title = title;
        Description = description;
        Tags = tags;
        LastModifiedUtc = lastModifiedUtc;
    }

    public string SourceName { get; }
    public string? Title { get; }
    public string? Description { get; }
    public IReadOnlyList<string> Tags { get; }
    public static IReadOnlyList<string> SupportedTags => RecognizedTags;
    public DateTimeOffset LastModifiedUtc { get; }
    public string ModifiedLabel => LastModifiedUtc == DateTimeOffset.MinValue
        ? string.Empty
        : $"Updated {LastModifiedUtc.ToLocalTime():MMM d, yyyy}";
    public bool HasContent => !string.IsNullOrWhiteSpace(Title) ||
                              !string.IsNullOrWhiteSpace(Description) || Tags.Count > 0;
    public Visibility TitleVisibility => string.IsNullOrWhiteSpace(Title) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility DescriptionVisibility => string.IsNullOrWhiteSpace(Description) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility TagsVisibility => Tags.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ModifiedVisibility => LastModifiedUtc == DateTimeOffset.MinValue ? Visibility.Collapsed : Visibility.Visible;

    public static GitHubNewsItem Parse(string sourceName, string contents, DateTimeOffset lastModifiedUtc)
    {
        var fields = new Dictionary<string, StringBuilder>(StringComparer.OrdinalIgnoreCase);
        string? activeField = null;

        foreach (string rawLine in contents.TrimStart('\uFEFF').Replace("\r\n", "\n").Split('\n'))
        {
            int colon = rawLine.IndexOf(':');
            if (colon > 0)
            {
                string field = rawLine[..colon].Trim();
                if (field.Equals("Title", StringComparison.OrdinalIgnoreCase) ||
                    field.Equals("Description", StringComparison.OrdinalIgnoreCase) ||
                    field.Equals("Tags", StringComparison.OrdinalIgnoreCase))
                {
                    activeField = field;
                    fields[field] = new StringBuilder(rawLine[(colon + 1)..].Trim());
                    continue;
                }
            }

            if (string.Equals(activeField, "Description", StringComparison.OrdinalIgnoreCase))
            {
                StringBuilder descriptionBuilder = fields["Description"];
                if (descriptionBuilder.Length > 0)
                {
                    descriptionBuilder.AppendLine();
                }
                descriptionBuilder.Append(rawLine.TrimEnd());
            }
        }

        string? title = GetField(fields, "Title");
        string? description = GetField(fields, "Description");
        string[] tags = (GetField(fields, "Tags") ?? string.Empty)
            .Split(new[] { ',', ';', '|' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeTag)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new GitHubNewsItem(sourceName, title, description, tags, lastModifiedUtc);
    }

    private static string? GetField(IReadOnlyDictionary<string, StringBuilder> fields, string key)
    {
        return fields.TryGetValue(key, out StringBuilder? value)
            ? NullIfEmpty(value.ToString().Trim())
            : null;
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string NormalizeTag(string tag)
    {
        if (tag.Equals("Techonoly", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("Technolgy", StringComparison.OrdinalIgnoreCase))
        {
            return "Technology";
        }

        return RecognizedTags.FirstOrDefault(known => known.Equals(tag, StringComparison.OrdinalIgnoreCase)) ?? tag;
    }
}

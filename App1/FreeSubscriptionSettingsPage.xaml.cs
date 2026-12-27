using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace App1;

public sealed partial class FreeSubscriptionSettingsPage : UserControl
{
    private const string LatestReleaseUrl = "https://api.github.com/repos/safeswing/BlitzDX-Launcher/releases/latest";
    private static readonly HttpClient Http = CreateHttpClient();

    private string? _assetUrl;
    private string? _assetName;
    private string? _downloadedPath;
    private CancellationTokenSource? _downloadCancellation;
    private bool _loadingRelease;

    public FreeSubscriptionSettingsPage()
    {
        InitializeComponent();
        Loaded += FreeSubscriptionSettingsPage_Loaded;
        Unloaded += FreeSubscriptionSettingsPage_Unloaded;
    }

    private void FreeSubscriptionSettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= FreeSubscriptionSettingsPage_Loaded;
        _ = LoadLatestProReleaseAsync();
    }

    private void FreeSubscriptionSettingsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _downloadCancellation?.Cancel();
    }

    private async void CheckProReleaseButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadLatestProReleaseAsync(forceRefresh: true);
    }

    private async void ReadRequirementsButton_Click(object sender, RoutedEventArgs e)
    {
        var content = new StackPanel { Spacing = 12, MaxWidth = 560 };
        content.Children.Add(new TextBlock
        {
            Text = "Social media posts must have at least 500 followers or subscribers, at least 25,000 views, and about 3–4% engagement. For other platforms, the view requirements below apply.",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = "Promotion term by views:\n25,000 views — 1 month\n31,250 views (+25%) — 3 months\n36,250 views (+45%) — 6 months\n43,750 views (+75%) — 1 year",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = "Contact one of these accounts after meeting the requirements. Double-check the username and share a link to your post. Review and a reply or license code can take 1 to 4 weeks, so please be patient.",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock { Text = "TikTok: @safeswing5", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Text = "Telegram: @Safeswing4", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Text = "Discord Server: (link to be added)", TextWrapping = TextWrapping.Wrap });

        var dialog = new ContentDialog
        {
            Title = "Requirements Promotion Pro",
            Content = new ScrollViewer { Content = content, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };
        await dialog.ShowAsync();
    }

    private async Task LoadLatestProReleaseAsync(bool forceRefresh = false)
    {
        if (_loadingRelease)
        {
            return;
        }

        _loadingRelease = true;
        CheckProReleaseButton.IsEnabled = false;
        DownloadProButton.IsEnabled = false;
        LaunchProButton.Visibility = Visibility.Collapsed;
        ProReleaseStatusText.Text = "Checking for the latest Pro release...";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
            if (forceRefresh)
            {
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            }

            using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                _assetUrl = null;
                _assetName = null;
                ProReleaseStatusText.Text = "No Pro release has been published yet.";
                return;
            }

            response.EnsureSuccessStatusCode();
            await using Stream body = await response.Content.ReadAsStreamAsync();
            using JsonDocument document = await JsonDocument.ParseAsync(body);
            JsonElement release = document.RootElement;
            string releaseName = GetString(release, "name");
            string tagName = GetString(release, "tag_name");
            if (string.IsNullOrWhiteSpace(releaseName))
            {
                releaseName = string.IsNullOrWhiteSpace(tagName) ? "Latest Pro release" : tagName;
            }

            _assetUrl = null;
            _assetName = null;
            if (release.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assets.EnumerateArray())
                {
                    string name = GetString(asset, "name");
                    string url = GetString(asset, "browser_download_url");
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps)
                    {
                        _assetName = name;
                        _assetUrl = url;
                        break;
                    }
                }
            }

            ProReleaseStatusText.Text = _assetUrl is null
                ? $"{releaseName} is published, but it doesn't include a downloadable .exe yet."
                : $"{releaseName} · {_assetName}";
            DownloadProButton.IsEnabled = _assetUrl is not null;
        }
        catch (Exception ex)
        {
            ProReleaseStatusText.Text = $"Couldn't check for Pro: {ex.Message}";
        }
        finally
        {
            _loadingRelease = false;
            CheckProReleaseButton.IsEnabled = true;
        }
    }

    private async void DownloadProButton_Click(object sender, RoutedEventArgs e)
    {
        if (_assetUrl is null || _assetName is null)
        {
            return;
        }

        _downloadCancellation?.Dispose();
        _downloadCancellation = new CancellationTokenSource();
        DownloadProButton.IsEnabled = false;
        CheckProReleaseButton.IsEnabled = false;
        CancelProDownloadButton.Visibility = Visibility.Visible;
        ProReleaseProgressBar.Value = 0;
        ProReleaseProgressBar.Visibility = Visibility.Visible;
        try
        {
            string downloadsDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "BlitzX Hub Pro");
            Directory.CreateDirectory(downloadsDirectory);
            string safeName = Path.GetFileName(_assetName);
            string destinationPath = Path.Combine(downloadsDirectory, safeName);
            string temporaryPath = destinationPath + ".partial";

            using HttpResponseMessage response = await Http.GetAsync(
                _assetUrl,
                HttpCompletionOption.ResponseHeadersRead,
                _downloadCancellation.Token);
            response.EnsureSuccessStatusCode();
            long? totalBytes = response.Content.Headers.ContentLength;
            await using Stream input = await response.Content.ReadAsStreamAsync(_downloadCancellation.Token);
            await using var output = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, true);
            byte[] buffer = new byte[131072];
            long receivedBytes = 0;
            while (true)
            {
                int count = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), _downloadCancellation.Token);
                if (count == 0)
                {
                    break;
                }

                await output.WriteAsync(buffer.AsMemory(0, count), _downloadCancellation.Token);
                receivedBytes += count;
                if (totalBytes is long total && total > 0)
                {
                    ProReleaseProgressBar.Value = Math.Clamp(receivedBytes * 100d / total, 0, 100);
                    ProReleaseStatusText.Text = $"Downloaded {receivedBytes / (1024d * 1024d):0.0} MB of {total / (1024d * 1024d):0.0} MB";
                }
                else
                {
                    ProReleaseStatusText.Text = $"Downloaded {receivedBytes / (1024d * 1024d):0.0} MB";
                }
            }

            await output.FlushAsync(_downloadCancellation.Token);
            File.Move(temporaryPath, destinationPath, overwrite: true);
            _downloadedPath = destinationPath;
            ProReleaseProgressBar.Value = 100;
            ProReleaseStatusText.Text = $"Pro is downloaded to {destinationPath}";
            LaunchProButton.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
            ProReleaseStatusText.Text = "Pro download canceled.";
        }
        catch (Exception ex)
        {
            ProReleaseStatusText.Text = $"Pro download failed: {ex.Message}";
        }
        finally
        {
            CancelProDownloadButton.Visibility = Visibility.Collapsed;
            CheckProReleaseButton.IsEnabled = true;
            DownloadProButton.IsEnabled = _assetUrl is not null;
            _downloadCancellation?.Dispose();
            _downloadCancellation = null;
        }
    }

    private void CancelProDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        _downloadCancellation?.Cancel();
    }

    private void LaunchProButton_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadedPath is null || !File.Exists(_downloadedPath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(_downloadedPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ProReleaseStatusText.Text = $"Couldn't open Pro: {ex.Message}";
        }
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BlitzX-Hub/1.0");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }
}

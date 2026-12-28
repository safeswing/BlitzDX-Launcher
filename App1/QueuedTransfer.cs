namespace App1;

public sealed class QueuedTransfer
{
    public QueuedTransfer(
        GitHubRelease release,
        string destinationPath,
        bool isUpgrade,
        string assetName,
        long assetSize,
        bool isProDownload = false,
        FreeSubscriptionSettingsPage? proPage = null)
    {
        Release = release;
        DestinationPath = destinationPath;
        IsUpgrade = isUpgrade;
        AssetName = assetName;
        AssetSize = assetSize;
        IsProDownload = isProDownload;
        ProPage = proPage;
    }

    public GitHubRelease Release { get; }

    public string DestinationPath { get; }

    public bool IsUpgrade { get; }

    public string AssetName { get; }

    public long AssetSize { get; }

    public bool IsProDownload { get; }

    public FreeSubscriptionSettingsPage? ProPage { get; }

    public string DisplayTitle => IsProDownload
        ? "Download: BlitzX Hub Pro"
        : $"{(IsUpgrade ? "Update" : "Download")}: {Release.DisplayName}";

    public string DisplayDetail => AssetSize > 0
        ? $"{AssetName} · {AssetSize / (1024d * 1024d):0.0} MB"
        : AssetName;
}

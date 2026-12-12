using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace PDFinium.App.Services;

/// <summary>
/// Where updates come from: the list of releases is read from the repository's <c>updates</c>
/// branch, and each package is downloaded from the GitHub release it belongs to (tag v{version}).
/// Reading the list from the branch keeps update checks out of the releases' download counts and
/// away from GitHub's API limit (60 calls an hour per address). The Packages workflow copies
/// each release's list to the branch.
/// GitHub's file server keeps a copy of the list for up to 5 minutes, whatever the query string,
/// so a release just made could be missed. The list is first read through GitHub's API, which
/// is never stale; past the API's limit it is read from the file server as before.
/// </summary>
internal sealed class ReleaseFeedSource(string repository, string feedUrl) : IUpdateSource
{
    private const string RawHost = "https://raw.githubusercontent.com/";

    private readonly SimpleWebSource _feed = new(feedUrl);
    private readonly HttpClientFileDownloader _downloader = new();

    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel,
        Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        if (ApiUrl(feedUrl, channel) is { } api)
        {
            try
            {
                var headers = new Dictionary<string, string>
                {
                    ["Accept"] = "application/vnd.github.raw+json",
                    ["User-Agent"] = "PDFinium",
                    ["X-GitHub-Api-Version"] = "2022-11-28",
                };
                return VelopackAssetFeed.FromJson(await _downloader.DownloadString(api, headers, _feed.Timeout).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                logger.LogWarning($"Reading the update list through the API failed ({ex.Message}); reading the cached copy.");
            }
        }

        return await _feed.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease).ConfigureAwait(false);
    }

    /// <summary>
    /// https://raw.githubusercontent.com/{owner}/{repo}/{branch}/ becomes
    /// https://api.github.com/repos/{owner}/{repo}/contents/releases.{channel}.json?ref={branch};
    /// null for any other feed, such as the update test's local one.
    /// </summary>
    public static string? ApiUrl(string feed, string channel)
    {
        if (!feed.StartsWith(RawHost, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var parts = feed[RawHost.Length..].Trim('/').Split('/');
        return parts.Length == 3
            ? $"https://api.github.com/repos/{parts[0]}/{parts[1]}/contents/releases.{Uri.EscapeDataString(channel)}.json?ref={Uri.EscapeDataString(parts[2])}"
            : null;
    }

    public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile,
        Action<int> progress, CancellationToken cancelToken = default) =>
        _downloader.DownloadFile(PackageUrl(repository, releaseEntry), localFile, progress, null, _feed.Timeout, cancelToken);

    /// <summary>https://github.com/{owner}/{repo}/releases/download/v{version}/{file}</summary>
    public static string PackageUrl(string repository, VelopackAsset asset) =>
        $"{repository.TrimEnd('/')}/releases/download/v{asset.Version}/{Uri.EscapeDataString(asset.FileName)}";
}

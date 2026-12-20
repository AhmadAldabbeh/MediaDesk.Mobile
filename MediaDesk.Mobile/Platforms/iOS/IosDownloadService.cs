using System.Net;
using MediaDesk.Core;

namespace MediaDesk.Mobile;

internal sealed class IosDownloadService(MediaService media)
{
    internal async Task<string> DownloadYouTubeAsync(Uri url, string folder, MediaDownloadOptions? options,
        IProgress<double> progress, IProgress<DownloadTransfer> transfer, CancellationToken token)
    {
        var downloader = new YouTubeDownloader(media);
        Task<string> DownloadAsync() => downloader.DownloadAsync(url, folder, progress, token,
            transfer: transfer, allowExternalMerge: false, mobileMerge: IosVideoMerge.MergeAsync, options: options);

        try
        {
            return await DownloadAsync().ConfigureAwait(false);
        }
        catch (HttpRequestException error) when (!token.IsCancellationRequested &&
            error.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
        {
            // Reuse the saved partial streams and keep the selected output format.
            await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
            return await DownloadAsync().ConfigureAwait(false);
        }
    }

    internal Task<string> DownloadFileAsync(Uri url, string destination, IProgress<double> progress,
        IProgress<DownloadTransfer> transfer, CancellationToken token) =>
        media.DownloadAsync(url, destination, progress, token, transfer, useServerFileName: true);
}

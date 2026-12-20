using Win32Exception = System.ComponentModel.Win32Exception;
using System.Text;
using System.Net.Http;
using YoutubeExplode.Exceptions;
using YoutubeExplode;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.Streams;

namespace MediaDesk.Core;

public sealed class YouTubeDownloader(MediaService media)
{
    private static readonly YoutubeClient Youtube = new();

    public static bool Supports(Uri uri) =>
        uri.Scheme is "http" or "https" &&
        (uri.IdnHost is "youtu.be" or "youtube.com" ||
         uri.IdnHost.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase));

    public async Task<string> DownloadAsync(Uri link, string destination,
        IProgress<double> progress, CancellationToken token, string ffmpeg = "ffmpeg",
        IProgress<DownloadTransfer>? transfer = null, string? fallbackExecutable = null, string? node = null, bool allowExternalMerge = true, Func<string, string, string, CancellationToken, Task>? mobileMerge = null, MediaDownloadOptions? options = null)
    {
        if (!Supports(link) || ParseId(link) is not { } id)
            throw new InvalidDataException("A single YouTube video URL is required.");

        try
        {
            return await DownloadNativeAsync(id, destination, progress, token, ffmpeg, transfer, allowExternalMerge, mobileMerge, options).ConfigureAwait(false);
        }
        catch (Exception error) when (!token.IsCancellationRequested && fallbackExecutable is not null && options is null &&
            error is YoutubeExplodeException or HttpRequestException or NotSupportedException or InvalidDataException or OperationCanceledException)
        {
            var canonical = new Uri($"https://www.youtube.com/watch?v={id}");
            return await new PlatformVideoDownloader().DownloadAsync(canonical, destination, fallbackExecutable,
                ffmpeg, progress, transfer, token, node).ConfigureAwait(false);
        }
    }

    private static IEnumerable<IAudioStreamInfo> MobileAudioTracks(StreamManifest manifest) =>
        manifest.GetAudioOnlyStreams().Where(stream => stream.Container == Container.Mp4 &&
            stream.AudioCodec.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase));

    private static VideoId? ParseId(Uri link)
    {
        var segments = link.AbsolutePath.Trim('/').Split('/');
        if (segments.Length == 2 && segments[0] is "shorts" or "live" or "embed")
            return VideoId.TryParse(segments[1]);
        return VideoId.TryParse(link.AbsoluteUri);
    }

    private async Task<string> DownloadNativeAsync(VideoId id, string destination, IProgress<double> progress,
        CancellationToken token, string ffmpeg, IProgress<DownloadTransfer>? transfer, bool allowExternalMerge, Func<string, string, string, CancellationToken, Task>? mobileMerge, MediaDownloadOptions? options)
    {
        using var discovery = CancellationTokenSource.CreateLinkedTokenSource(token);
        discovery.CancelAfter(TimeSpan.FromSeconds(options is null ? 20 : 45));
        StreamManifest manifest;
        try
        {
            manifest = await Youtube.Videos.Streams.GetManifestAsync(id, discovery.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException error) when (!discovery.IsCancellationRequested &&
            (error.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.ServiceUnavailable ||
             error.StatusCode is null))
        {
            await Task.Delay(TimeSpan.FromSeconds(1), discovery.Token).ConfigureAwait(false);
            manifest = await Youtube.Videos.Streams.GetManifestAsync(id, discovery.Token).ConfigureAwait(false);
        }
        var muxed = manifest.GetMuxedStreams()
            .Where(stream => options?.Format != DownloadFormat.Mp4 || stream.Container == Container.Mp4)
            .Where(stream => options?.MaxHeight is not { } height || stream.VideoQuality.MaxHeight == height)
            .Where(stream => mobileMerge is null ? IsSupported(stream.Container) : stream.Container == Container.Mp4)
            .OrderBy(stream => options is null && stream.VideoQuality.MaxHeight > 1080)
            .ThenByDescending(stream => options is not null || stream.VideoQuality.MaxHeight <= 1080
                ? stream.VideoQuality.MaxHeight : -stream.VideoQuality.MaxHeight)
            .ThenByDescending(stream => stream.Bitrate.BitsPerSecond)
            .FirstOrDefault();

        var videoTitle = await GetOptionalTitleAsync(id, discovery.Token).ConfigureAwait(false);
        var title = string.Join("_", videoTitle.Split(Path.GetInvalidFileNameChars()));
        title = string.Concat(title.EnumerateRunes().Take(100).Select(rune => rune.ToString())).Trim().TrimEnd('.');
        var basename = $"{(title.Length == 0 ? "YouTube" : title)} [{id}]";

        string staging = Path.Combine(destination, ".mediadesk-partial", id.ToString());
        Directory.CreateDirectory(staging);
        using var session = new FileStream(Path.Combine(staging, "download.lock"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None);
        if (options?.Format == DownloadFormat.M4a)
        {
            var audio = MobileAudioTracks(manifest).MaxBy(stream => stream.Bitrate.BitsPerSecond)
                ?? throw new NotSupportedException("No M4A audio stream is available for this video.");
            string part = PartialPath(staging, "music", audio);
            await DownloadStreamAsync(audio, part, progress, transfer, 0, audio.Size.Bytes, token, preferSerial: options is not null).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string output = AvailableOutput(destination, basename, "m4a");
            File.Move(part, output);
            progress.Report(100);
            return output;
        }

        var audioTracks = manifest.GetAudioOnlyStreams()
            .Where(stream => mobileMerge is null ? IsSupported(stream.Container) : stream.Container == Container.Mp4)
            .Where(stream => mobileMerge is null || stream.AudioCodec.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase))
            .GroupBy(stream => stream.Container)
            .ToDictionary(group => group.Key, group => group.MaxBy(stream => stream.Bitrate.BitsPerSecond)!);
        var videoTrack = !allowExternalMerge && mobileMerge is null ? null : manifest.GetVideoOnlyStreams()
            .Where(stream => options?.Format != DownloadFormat.Mp4 || stream.Container == Container.Mp4)
            .Where(stream => options?.MaxHeight is not { } height || stream.VideoQuality.MaxHeight == height)
            .Where(stream => audioTracks.ContainsKey(stream.Container) &&
                (mobileMerge is null || stream.VideoCodec.StartsWith("avc1", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(stream => options is null && stream.VideoQuality.MaxHeight > 1080)
            .ThenByDescending(stream => options is not null || stream.VideoQuality.MaxHeight <= 1080
                ? stream.VideoQuality.MaxHeight : -stream.VideoQuality.MaxHeight)
            .ThenByDescending(stream => stream.Bitrate.BitsPerSecond)
            .FirstOrDefault();
        if (muxed is not null && (options is null || videoTrack is null || muxed.VideoQuality.MaxHeight >= videoTrack.VideoQuality.MaxHeight))
        {
            string output = options is null ? Path.Combine(destination, $"{basename}.{muxed.Container.Name}")
                : AvailableOutput(destination, $"{basename} - {muxed.VideoQuality.MaxHeight}p", muxed.Container.Name);
            if (File.Exists(output))
                throw new IOException("An output file with this name already exists.");
            string part = PartialPath(staging, "combined", muxed);
            await DownloadStreamAsync(muxed, part, progress, transfer, 0, muxed.Size.Bytes, token, preferSerial: options is not null)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(part, output);
            return output;
        }

        if (!allowExternalMerge && mobileMerge is null && options is null)
            throw new NotSupportedException("This video requires combining separate audio and video tracks, which is not yet available on mobile.");

        if (videoTrack is null)
            throw new NotSupportedException(options?.MaxHeight is { } requested
                ? $"{requested}p MP4 is unavailable for this link. Choose Best available quality or another resolution."
                : "YouTube did not return compatible video and audio streams.");

        var audioTrack = audioTracks[videoTrack.Container];
        string merged = options is null ? Path.Combine(destination, $"{basename}.{videoTrack.Container.Name}")
            : AvailableOutput(destination, $"{basename} - {videoTrack.VideoQuality.MaxHeight}p", videoTrack.Container.Name);
        if (File.Exists(merged))
            throw new IOException("An output file with this name already exists.");

        var picture = PartialPath(staging, "video", videoTrack);
        var sound = PartialPath(staging, "audio", audioTrack);
        long total = videoTrack.Size.Bytes + audioTrack.Size.Bytes;
        await DownloadStreamAsync(videoTrack, picture, progress, transfer, 0, total, token, preferSerial: options is not null).ConfigureAwait(false);
        await DownloadStreamAsync(audioTrack, sound, progress, transfer, videoTrack.Size.Bytes, total, token, preferSerial: options is not null).ConfigureAwait(false);
        transfer?.Report(new DownloadTransfer(total, total, true, IsMerging: true));
        try
        {
            if (mobileMerge is not null)
                await MediaService.WriteOutputAsync(merged, target => mobileMerge(picture, sound, target, token), token)
                    .ConfigureAwait(false);
            else
                await media.MergeAsync(ffmpeg, picture, sound, merged, token).ConfigureAwait(false);
        }
        catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3)
        {
            throw new InvalidOperationException("Set the FFmpeg path in MediaDesk to combine the downloaded audio and video.", error);
        }

        File.Delete(picture);
        File.Delete(sound);
        progress.Report(100);
        return merged;
    }

    private static string AvailableOutput(string folder, string name, string extension)
    {
        string path = Path.Combine(folder, $"{name}.{extension}");
        for (int copy = 2; File.Exists(path); copy++)
            path = Path.Combine(folder, $"{name} ({copy}).{extension}");
        return path;
    }

    private static async Task<string> GetOptionalTitleAsync(VideoId id, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try { return (await Youtube.Videos.GetAsync(id, timeout.Token).ConfigureAwait(false)).Title; }
        catch (Exception error) when (error is HttpRequestException or YoutubeExplodeException or OperationCanceledException)
        {
            return "";
        }
    }

    private static string PartialPath(string staging, string track, IStreamInfo stream)
    {
        var query = new Uri(stream.Url).Query.TrimStart('?').Split('&');
        string identity = string.Join("&", query.Where(value => value.StartsWith("itag=", StringComparison.Ordinal) ||
            value.StartsWith("lmt=", StringComparison.Ordinal)));
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..12];
        return Path.Combine(staging, $"{track}-{stream.Size.Bytes}-{stream.Bitrate.BitsPerSecond}-{key}.{stream.Container.Name}");
    }

    private static bool IsSupported(Container container) => container == Container.Mp4 || container == Container.WebM;

    private static async Task DownloadStreamAsync(IStreamInfo stream, string path, IProgress<double> progress,
        IProgress<DownloadTransfer>? transfer, long baseBytes, long total, CancellationToken token, bool preferSerial)
    {
        long size = stream.Size.Bytes;
        bool canResume = true;
        var report = new StreamProgress(value =>
        {
            long bytes = baseBytes + (long)Math.Round(Math.Clamp(value, 0, 1) * size);
            transfer?.Report(new DownloadTransfer(bytes, total, canResume));
            progress.Report(Math.Min(99, 100d * bytes / total));
        });

        if (File.Exists(path) && !File.Exists(path + ".ranges") && new FileInfo(path).Length == size)
        {
            report.Report(1);
            return;
        }

        bool useParallel = !preferSerial || File.Exists(path + ".ranges");
        if (useParallel && await ParallelStreamDownload.TryDownloadAsync(stream.Url, size, path, report, token).ConfigureAwait(false))
        {
            if (new FileInfo(path).Length != size)
                throw new EndOfStreamException("The YouTube stream ended before all bytes arrived.");
            return;
        }

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await CopyStreamAsync().ConfigureAwait(false);
                break;
            }
            catch (Exception error) when (attempt == 0 && !token.IsCancellationRequested &&
                error is HttpRequestException or EndOfStreamException or OperationCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
            }
        }

        async Task CopyStreamAsync()
        {
            await using var source = await Youtube.Videos.Streams.GetAsync(stream, token).ConfigureAwait(false);
            await using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous);
            canResume = source.CanSeek;
            long offset = canResume && file.Length < size ? file.Length : 0;
            file.SetLength(offset);
            if (offset > 0)
                source.Seek(offset, SeekOrigin.Begin);
            file.Position = offset;
            report.Report((double)offset / size);

            var buffer = new byte[128 * 1024];
            int count;
            using var inactivity = CancellationTokenSource.CreateLinkedTokenSource(token);
            while (true)
            {
                inactivity.CancelAfter(TimeSpan.FromSeconds(30));
                count = await source.ReadAsync(buffer, inactivity.Token).ConfigureAwait(false);
                if (count == 0) break;
                await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                report.Report((double)file.Position / size);
            }
            if (file.Position != size)
                throw new EndOfStreamException("The YouTube stream ended before all bytes arrived.");
        }
    }

    private sealed class StreamProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}



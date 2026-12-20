using System.Net;
using System.Net.Http.Headers;
using System.Diagnostics;
using System.Net.Http;

namespace MediaDesk.Core;

public sealed class MediaService
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<string> DownloadAsync(Uri link, string destination, IProgress<double> progress, CancellationToken token, IProgress<DownloadTransfer>? transfer = null, bool useServerFileName = false)
    {
        if (link.Scheme is not ("http" or "https"))
            throw new ArgumentException("HTTP or HTTPS required.", nameof(link));

        destination = Path.GetFullPath(destination);
        if (File.Exists(destination))
            throw new IOException("An output file with this name already exists.");

        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(link.AbsoluteUri)))[..16];
        string part = destination + "." + key + ".mediadesk-part";
        string info = part + ".etag";
        using var session = new FileStream(part + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        long offset = 0;
        RangeConditionHeaderValue? validator = null;
        if (File.Exists(part) && File.Exists(info) &&
            RangeConditionHeaderValue.TryParse(File.ReadAllText(info), out validator) && validator.EntityTag?.IsWeak != true)
            offset = new FileInfo(part).Length;

        using var response = await OpenMediaAsync(link, token, offset, validator).ConfigureAwait(false);
        var headers = response.Content.Headers;
        if (useServerFileName)
        {
            string? name = headers.ContentDisposition?.FileNameStar ?? headers.ContentDisposition?.FileName;
            if (string.IsNullOrWhiteSpace(name) && Path.GetExtension(destination) is "" or ".html" or ".htm")
                name = Uri.UnescapeDataString(response.RequestMessage?.RequestUri?.Segments.LastOrDefault() ?? "");
            var extension = headers.ContentType?.MediaType switch
            {
                "video/mp4" => ".mp4",
                "video/webm" => ".webm",
                "video/quicktime" => ".mov",
                "audio/mpeg" or "audio/mp3" => ".mp3",
                "audio/mp4" or "audio/x-m4a" => ".m4a",
                "audio/aac" => ".aac",
                "audio/ogg" or "application/ogg" => ".ogg",
                "audio/wav" or "audio/x-wav" => ".wav",
                "audio/flac" => ".flac",
                _ => null
            };
            if (extension is not null && (string.IsNullOrWhiteSpace(name) || !string.Equals(Path.GetExtension(name.Trim('"')), extension, StringComparison.OrdinalIgnoreCase)))
                name = (Path.GetFileNameWithoutExtension(name ?? Path.GetFileName(destination)) is { Length: > 0 } stem ? stem : "media") + extension;
            if (!string.IsNullOrWhiteSpace(name))
            {
                name = string.Join("_", name.Trim('"').Split(Path.GetInvalidFileNameChars()
                    .Concat(['/', '\\', ':']).Distinct().ToArray())).Trim().TrimEnd('.');
                if (name.Length > 0 && name.Length <= 200)
                    destination = Path.Combine(Path.GetDirectoryName(destination)!, name);
            }
            var original = destination;
            for (int copy = 2; File.Exists(destination); copy++)
                destination = Path.Combine(Path.GetDirectoryName(original)!,
                    $"{Path.GetFileNameWithoutExtension(original)} ({copy}){Path.GetExtension(original)}");
        }

        var tag = response.Headers.ETag;
        RangeConditionHeaderValue? currentValidator = tag is { IsWeak: false }
            ? new RangeConditionHeaderValue(tag)
            : headers.LastModified is { } modified ? new RangeConditionHeaderValue(modified) : null;
        bool partial = response.StatusCode == HttpStatusCode.PartialContent;
        if (partial && (offset == 0 || !Equals(validator, currentValidator) || headers.ContentRange is not
            { Unit: "bytes", From: { } start, To: { } end, Length: { } length } || start != offset || end != length - 1))
            throw new InvalidDataException("The server did not return the expected remaining bytes.");

        if (!partial)
            offset = 0;
        long? total = partial ? headers.ContentRange!.Length : headers.ContentLength;
        bool canResume = currentValidator is not null && !response.Headers.AcceptRanges.Contains("none");
        File.Delete(info);
        await using (var output = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None,
            128 * 1024, FileOptions.Asynchronous))
        {
            output.SetLength(offset);
            output.Position = offset;
            if (canResume)
                File.WriteAllText(info, currentValidator!.ToString());

            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[128 * 1024];
            void Report()
            {
                transfer?.Report(new DownloadTransfer(output.Position, total, canResume));
                progress.Report(total > 0 ? Math.Min(99, 100d * output.Position / total.Value) : double.NaN);
            }

            Report();
            int read;
            while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                Report();
            }

            if (total.HasValue && output.Position != total.Value)
                throw new EndOfStreamException("The response ended before all bytes arrived.");
        }

        token.ThrowIfCancellationRequested();
        File.Move(part, destination);
        File.Delete(info);
        progress.Report(100);
        return destination;
    }

    private static async Task<HttpResponseMessage> OpenMediaAsync(Uri link, CancellationToken token, long offset, RangeConditionHeaderValue? validator)
    {
        var platform = PlatformVideoDownloader.GetPlatform(link);
        Uri? alternate = platform switch
        {
            "Instagram" => InstagramEmbed(link),
            "Facebook" => FacebookEmbed(link),
            _ => null
        };
        try
        {
            return await OpenMediaPageAsync(TelegramPublicEmbed(link) ?? link, token, offset, validator,
                instagramShare: platform == "Instagram").ConfigureAwait(false);
        }
        catch (Exception error) when (error is MediaPageNotSupportedException || error is HttpRequestException
            { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.NotFound })
        {
            if (platform == "Instagram" && error is MediaPageNotSupportedException { Page: { } finalPage })
                alternate = InstagramEmbed(finalPage) ?? alternate;
            if (platform == "Facebook" && error is MediaPageNotSupportedException { Page: { } resolvedPage })
                alternate = FacebookEmbed(resolvedPage) ?? alternate;
            if (alternate is null) throw;
            try
            {
                return await OpenMediaPageAsync(alternate, token, offset, validator).ConfigureAwait(false);
            }
            catch (Exception alternateError) when (platform == "Instagram" &&
                (alternateError is MediaPageNotSupportedException || alternateError is HttpRequestException
                    { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.NotFound }))
            {
                var canonical = (error as MediaPageNotSupportedException)?.Page ?? link;
                var genericEmbed = InstagramEmbed(canonical, genericPost: true);
                if (genericEmbed is null || genericEmbed == alternate) throw;
                return await OpenMediaPageAsync(genericEmbed, token, offset, validator).ConfigureAwait(false);
            }
        }
    }

    private static Uri? FacebookEmbed(Uri page)
    {
        if (PlatformVideoDownloader.GetPlatform(page) != "Facebook" ||
            page.AbsolutePath.StartsWith("/plugins/", StringComparison.OrdinalIgnoreCase) ||
            page.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase))
            return null;
        return new Uri($"https://www.facebook.com/plugins/video.php?href={Uri.EscapeDataString(page.AbsoluteUri)}");
    }

    private static Uri? InstagramEmbed(Uri page, bool genericPost = false)
    {
        if (PlatformVideoDownloader.GetPlatform(page) != "Instagram") return null;
        if (page.AbsolutePath.Trim('/').Split('/') is not [var kind, var post] || kind is not ("p" or "reel" or "reels" or "tv") ||
            post.Length == 0 || !post.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-'))
            return null;
        return new Uri($"https://www.instagram.com/{(genericPost ? "p" : kind == "reels" ? "reel" : kind)}/{post}/embed/");
    }

    private static async Task<HttpResponseMessage> OpenMediaPageAsync(Uri link, CancellationToken token, long offset,
        RangeConditionHeaderValue? validator, bool instagramShare = false)
    {
        async Task<HttpResponseMessage> SendAsync(Uri target, Uri? requestReferer = null, bool useRange = true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, target);
            request.Headers.Referrer = requestReferer;
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            if (useRange && offset > 0 && validator is not null)
            {
                request.Headers.Range = new RangeHeaderValue(offset, null);
                request.Headers.IfRange = validator;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            return await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }

        var response = await SendAsync(link).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && offset > 0)
        {
            response.Dispose();
            offset = 0;
            response = await SendAsync(link).ConfigureAwait(false);
        }

        try
        {
            response.EnsureSuccessStatusCode();
            if (!IsHtml(response))
                return response;

            var page = response.RequestMessage?.RequestUri ?? link;
            await using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var reader = new StreamReader(body);
            var buffer = new char[(instagramShare || PlatformVideoDownloader.GetPlatform(link) == "Instagram" ? 6 : 2) * 1024 * 1024];
            using var pageTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            pageTimeout.CancelAfter(TimeSpan.FromSeconds(25));
            int length = await reader.ReadBlockAsync(buffer.AsMemory(), pageTimeout.Token).ConfigureAwait(false);
            string html = new(buffer, 0, length);
            var mediaReferer = page.Scheme == "https" ? new Uri(page.GetLeftPart(UriPartial.Authority)) : null;
            foreach (var target in HtmlVideoSource.FindCandidates(page, html).Distinct().Take(8))
            {
                HttpResponseMessage media;
                try
                {
                    media = await SendAsync(target, mediaReferer).ConfigureAwait(false);
                    if (offset > 0 && media.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        media.Dispose();
                        media = await SendAsync(target, mediaReferer, useRange: false).ConfigureAwait(false);
                    }
                }
                catch (HttpRequestException) { continue; }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { continue; }
                var type = media.Content.Headers.ContentType?.MediaType;
                if (media.IsSuccessStatusCode && !IsHtml(media) &&
                    (type is null or "application/octet-stream" || type.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
                        type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)))
                {
                    response.Dispose();
                    return media;
                }
                media.Dispose();
            }
            throw new MediaPageNotSupportedException(instagramShare
                ? HtmlVideoSource.InstagramCanonicalPost(page, html) ?? page : page);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static Uri? TelegramPublicEmbed(Uri link)
    {
        if (link.IdnHost is not ("t.me" or "telegram.me")) return null;
        var parts = link.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 3 && parts[0] == "s") parts = parts[1..];
        if (parts.Length != 2 || parts[0] == "c" || parts[0].StartsWith('+') ||
            !long.TryParse(parts[1], out _)) return null;
        return new Uri($"https://t.me/{parts[0]}/{parts[1]}?embed=1&mode=tme");
    }

    private static bool IsHtml(HttpResponseMessage response) =>
        response.Content.Headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml";

    public Task ConvertAsync(string executable, string source, string destination, CancellationToken token)
    {
        string[] codec = Path.GetExtension(destination).ToLowerInvariant() switch
        {
            ".mp3" => ["-vn", "-c:a", "libmp3lame"],
            ".wav" => ["-vn", "-c:a", "pcm_s16le"],
            ".webm" => ["-c:v", "libvpx-vp9", "-c:a", "libopus"],
            ".mp4" => ["-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac"],
            _ => throw new ArgumentException("Unsupported output format.", nameof(destination))
        };

        return RunFfmpegAsync(executable, destination, new[] { "-i", source }.Concat(codec), token);
    }

    internal Task MergeAsync(string executable, string video, string audio, string destination, CancellationToken token) =>
        RunFfmpegAsync(executable, destination,
            ["-i", video, "-i", audio, "-map", "0:v:0", "-map", "1:a:0", "-c", "copy"], token);

    private static Task RunFfmpegAsync(string executable, string destination,
        IEnumerable<string> arguments, CancellationToken token)
    {
        return WriteOutputAsync(destination, async temporary =>
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };

            foreach (var argument in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-n" }
                .Concat(arguments).Append(temporary))
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg could not start.");
            var errors = process.StandardError.ReadToEndAsync();
            await ProcessLifetime.WaitAsync(process, token).ConfigureAwait(false);

            var details = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(details.Trim());
        }, token);
    }

    internal static async Task WriteOutputAsync(string destination, Func<string, Task> write, CancellationToken token)
    {
        var path = Path.GetFullPath(destination);
        if (File.Exists(path))
            throw new IOException("An output file with this name already exists.");

        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}{Path.GetExtension(path)}");
        try
        {
            token.ThrowIfCancellationRequested();
            await write(temporary).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}





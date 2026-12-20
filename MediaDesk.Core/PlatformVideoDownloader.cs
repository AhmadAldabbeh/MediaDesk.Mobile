using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace MediaDesk.Core;

public sealed class PlatformVideoDownloader
{
    public static string? GetPlatform(Uri link)
    {
        string host = link.IdnHost;
        bool On(string domain) => host == domain || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
        if (On("facebook.com") || On("fb.watch") || On("fb.com")) return "Facebook";
        if (On("instagram.com")) return "Instagram";
        if (On("tiktok.com")) return "TikTok";
        if (On("x.com") || On("twitter.com")) return "X";
        if (On("vimeo.com")) return "Vimeo";
        if (On("dailymotion.com") || On("dai.ly")) return "Dailymotion";
        if (On("twitch.tv")) return "Twitch";
        if (On("reddit.com") || On("redd.it")) return "Reddit";
        return null;
    }

    public async Task<string> DownloadAsync(Uri link, string destination, string executable, string ffmpeg,
        IProgress<double> progress, IProgress<DownloadTransfer>? transfer, CancellationToken token, string? node = null, MediaDownloadOptions? options = null)
    {
        if (link.Scheme is not ("http" or "https"))
            throw new ArgumentException("An HTTP or HTTPS URL is required.", nameof(link));

        token.ThrowIfCancellationRequested();
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(options is null ? link.AbsoluteUri : $"{link.AbsoluteUri}|{options.Format}|{options.MaxHeight}")))[..24];
        var stagingPath = Path.Combine(destination, ".mediadesk-partial", "platform-" + key);
        bool useTemporaryStaging = Path.GetFullPath(stagingPath).Length > 180;
        if (useTemporaryStaging)
        {
            string targetKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(Path.GetFullPath(destination))))[..12];
            stagingPath = Path.Combine(Path.GetTempPath(), "MediaDesk", targetKey, key);
        }
        var staging = Directory.CreateDirectory(stagingPath);
        using var session = new FileStream(Path.Combine(staging.FullName, "download.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = staging.FullName,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        string[] arguments =
        [
            "--ignore-config", "--no-update", "--no-playlist", "--playlist-items", "1",
            "--no-simulate", "--no-overwrites", "--continue", "--windows-filenames",
            "--newline", "--progress", "--progress-delta", "0.35", "--encoding", "utf-8",
            "--progress-template", "download:MEDIADESK_PROGRESS %(progress.downloaded_bytes)s %(progress.total_bytes)s %(progress.total_bytes_estimate)s",
            "--print", "after_move:MEDIADESK_FILE %(filepath)j", "--print", "after_move:MEDIADESK_TITLE %(title)j",
            "-o", "%(extractor_key).15B-%(id).32B.%(ext)s"
        ];
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        AddFormatArguments(start.ArgumentList, options);
        if (Path.IsPathFullyQualified(ffmpeg))
        {
            start.ArgumentList.Add("--ffmpeg-location");
            start.ArgumentList.Add(ffmpeg);
        }
        if (!string.IsNullOrEmpty(node))
        {
            start.ArgumentList.Add("--js-runtimes");
            start.ArgumentList.Add(node == "node" ? "node" : $"node:{node}");
        }
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(link.AbsoluteUri);

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("The platform downloader could not start.");
        }
        catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3)
        {
            throw new InvalidOperationException("The bundled platform downloader (yt-dlp) is missing.", error);
        }

        using (process)
        {
            var output = ReadLinesAsync(process.StandardOutput, progress, transfer);
            var errors = ReadLinesAsync(process.StandardError, progress, transfer);
            await ProcessLifetime.WaitAsync(process, token).ConfigureAwait(false);
            var stdout = await output.ConfigureAwait(false);
            var stderr = await errors.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string? filename = stdout.File ?? stderr.File;
            if (process.ExitCode != 0 || filename is null)
                throw new InvalidOperationException(stderr.Error ?? "The platform did not return a downloadable video.");

            string path = Path.GetFullPath(filename, staging.FullName);
            if (!string.Equals(Path.GetDirectoryName(path), staging.FullName, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(path) || new FileInfo(path).Length == 0)
                throw new InvalidDataException("The platform downloader produced no valid media file.");

            string title = stdout.Title ?? stderr.Title ?? "";
            title = string.Join("_", title.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
            title = string.Concat(title.EnumerateRunes().Take(80).Select(rune => rune.ToString())).TrimEnd('.', ' ');
            string outputName = title.Length == 0 ? Path.GetFileName(path)
                : $"{title} [{Path.GetFileNameWithoutExtension(path)}]{Path.GetExtension(path)}";
            if (options?.MaxHeight is { } height)
                outputName = $"{Path.GetFileNameWithoutExtension(outputName)} [{height}p-max]{Path.GetExtension(outputName)}";
            var result = Path.Combine(destination, outputName);
            if (useTemporaryStaging)
            {
                await MediaService.WriteOutputAsync(result, async pending =>
                {
                    await using var source = File.OpenRead(path);
                    await using var target = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    await source.CopyToAsync(target, token).ConfigureAwait(false);
                }, token).ConfigureAwait(false);
                File.Delete(path);
            }
            else
                File.Move(path, result);
            progress.Report(100);
            return result;
        }
    }

    private static void AddFormatArguments(IList<string> arguments, MediaDownloadOptions? options)
    {
        if (options is null || options.Format == DownloadFormat.Original)
        {
            arguments.Add("-f");
            arguments.Add("bv*[height<=1080]+ba/b[height<=1080]/b");
            return;
        }

        string extension = options.Format.ToString().ToLowerInvariant();
        if (options.Format is DownloadFormat.Mp3 or DownloadFormat.M4a or DownloadFormat.Wav)
        {
            arguments.Add("-f");
            arguments.Add("bestaudio/best");
            arguments.Add("--extract-audio");
            arguments.Add("--audio-format");
            arguments.Add(extension);
            return;
        }

        string limit = options.MaxHeight is { } height ? $"[height<={height}]" : "";
        arguments.Add("-f");
        arguments.Add($"bv*{limit}+ba/b{limit}");
        arguments.Add("--recode-video");
        arguments.Add(extension);
    }

    private static async Task<(string? File, string? Title, string? Error)> ReadLinesAsync(StreamReader reader,
        IProgress<double> progress, IProgress<DownloadTransfer>? transfer)
    {
        const string prefix = "MEDIADESK_FILE ";
        const string titlePrefix = "MEDIADESK_TITLE ";
        string? filename = null;
        string? title = null;
        string? error = null;
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                try { filename = JsonSerializer.Deserialize<string>(line[prefix.Length..]); }
                catch (JsonException) { }
            }
            else if (line.StartsWith(titlePrefix, StringComparison.Ordinal))
            {
                try { title = JsonSerializer.Deserialize<string>(line[titlePrefix.Length..]); }
                catch (JsonException) { }
            }
            else if (line.StartsWith("MEDIADESK_PROGRESS ", StringComparison.Ordinal))
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length != 4 || !long.TryParse(fields[1], out long bytes))
                    continue;
                long? total = long.TryParse(fields[2], out long size) || long.TryParse(fields[3], out size) ? size : null;
                transfer?.Report(new DownloadTransfer(bytes, total, true));
                progress.Report(total > 0 ? Math.Min(99, 100d * bytes / total.Value) : double.NaN);
            }
            else if (line.StartsWith("ERROR:", StringComparison.Ordinal))
                error = line;
        }
        return (filename, title, error);
    }
}

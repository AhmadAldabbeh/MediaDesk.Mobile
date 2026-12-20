using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace MediaDesk.Core;

internal static class ParallelStreamDownload
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private const int ChunkSize = 4 * 1024 * 1024;
    private const int Workers = 6;

    internal static async Task<bool> TryDownloadAsync(string url, long length, string path,
        IProgress<double> progress, CancellationToken token, HttpClient? client = null)
    {
        string checkpoint = path + ".ranges";
        if (length < 2L * ChunkSize || (File.Exists(path) && !File.Exists(checkpoint) && new FileInfo(path).Length != 0))
            return false;

        int chunkCount = checked((int)((length - 1) / ChunkSize + 1));
        byte[] completed = File.Exists(path) && File.Exists(checkpoint)
            ? File.ReadAllBytes(checkpoint) : new byte[chunkCount];
        if (completed.Length != chunkCount)
            completed = new byte[chunkCount];
        long ChunkLength(int index) => Math.Min(ChunkSize, length - (long)index * ChunkSize);

        try
        {
            using (var probe = await GetRangeAsync(client ?? Http, url, 0, 0, token).ConfigureAwait(false))
            {
                if (!IsExpectedRange(probe, 0, 0, length))
                {
                    KeepContiguousPrefix(path, checkpoint, completed, ChunkLength);
                    return false;
                }
            }

            using var file = File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, FileOptions.Asynchronous);
            if (!File.Exists(checkpoint) || new FileInfo(checkpoint).Length != chunkCount)
                File.WriteAllBytes(checkpoint, completed);
            long downloaded = Enumerable.Range(0, chunkCount).Where(index => completed[index] == 1).Sum(ChunkLength);
            progress.Report((double)downloaded / length);
            int nextChunk = -1;
            using var transfer = CancellationTokenSource.CreateLinkedTokenSource(token);
            var gate = new object();

            async Task CopyRangesAsync()
            {
                try
                {
                    var buffer = new byte[128 * 1024];
                    while (true)
                    {
                        int index = Interlocked.Increment(ref nextChunk);
                        if (index >= chunkCount)
                            return;
                        if (completed[index] == 1)
                            continue;
                        long start = (long)index * ChunkSize;
                        long end = start + ChunkLength(index) - 1;
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(transfer.Token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(25));
                        var rangeToken = timeout.Token;
                        using var response = await GetRangeAsync(client ?? Http, url, start, end, rangeToken).ConfigureAwait(false);
                        if (!IsExpectedRange(response, start, end, length))
                            throw new InvalidDataException("The server returned a different byte range.");

                        await using var input = await response.Content.ReadAsStreamAsync(rangeToken).ConfigureAwait(false);
                        long offset = start;
                        while (offset <= end)
                        {
                            int count = await input.ReadAsync(
                                buffer.AsMemory(0, (int)Math.Min(buffer.Length, end - offset + 1)), rangeToken).ConfigureAwait(false);
                            if (count == 0)
                                throw new EndOfStreamException("The stream range ended early.");
                            await RandomAccess.WriteAsync(file, buffer.AsMemory(0, count), offset, rangeToken).ConfigureAwait(false);
                            offset += count;
                        }

                        lock (gate)
                        {
                            RandomAccess.FlushToDisk(file);
                            completed[index] = 1;
                            File.WriteAllBytes(checkpoint + ".tmp", completed);
                            File.Move(checkpoint + ".tmp", checkpoint, overwrite: true);
                            downloaded += end - start + 1;
                            progress.Report((double)downloaded / length);
                        }
                    }
                }
                catch
                {
                    transfer.Cancel();
                    throw;
                }
            }

            await Task.WhenAll(Enumerable.Range(0, Workers).Select(_ => CopyRangesAsync())).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Delete(checkpoint);
            return true;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception error) when (
            error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            // The serial downloader can handle hosts that reject or throttle range requests.
            KeepContiguousPrefix(path, checkpoint, completed, ChunkLength);
            progress.Report(0);
            return false;
        }
    }

    private static void KeepContiguousPrefix(string path, string checkpoint, byte[] completed, Func<int, long> chunkLength)
    {
        if (File.Exists(path))
        {
            long length = 0;
            for (int index = 0; index < completed.Length && completed[index] == 1; index++)
                length += chunkLength(index);
            using var file = File.OpenWrite(path);
            file.SetLength(length);
        }
        File.Delete(checkpoint);
        File.Delete(checkpoint + ".tmp");
    }

    private static async Task<HttpResponseMessage> GetRangeAsync(HttpClient client, string url, long start, long end, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(start, end);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
    }

    private static bool IsExpectedRange(HttpResponseMessage response, long start, long end, long length) =>
        response.StatusCode == HttpStatusCode.PartialContent &&
        response.Content.Headers.ContentRange is { Unit: "bytes" } range &&
        range.From == start && range.To == end && range.Length == length;
}

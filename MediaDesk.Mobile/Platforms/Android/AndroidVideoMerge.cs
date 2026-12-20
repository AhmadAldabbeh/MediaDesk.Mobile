using Android.Media;
using Java.Nio;

namespace MediaDesk.Mobile;

internal static class AndroidVideoMerge
{
    public static Task MergeAsync(string videoPath, string audioPath, string outputPath, CancellationToken token) =>
        Task.Run(() =>
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(28))
                throw new NotSupportedException("Combining YouTube audio and video requires Android 9 or later.");

            using var video = new MediaExtractor();
            using var audio = new MediaExtractor();
            video.SetDataSource(videoPath);
            audio.SetDataSource(audioPath);
            using var muxer = new MediaMuxer(outputPath, MuxerOutputType.Mpeg4);
            var (videoTrack, videoFormat) = Select(video, "video/");
            var (audioTrack, audioFormat) = Select(audio, "audio/");
            using (videoFormat)
            using (audioFormat)
            {
                if (videoFormat.ContainsKey("rotation-degrees"))
                    muxer.SetOrientationHint(videoFormat.GetInteger("rotation-degrees"));
                int picture = muxer.AddTrack(videoFormat);
                int sound = muxer.AddTrack(audioFormat);
                muxer.Start();
                Copy(video, videoTrack, muxer, picture, token);
                Copy(audio, audioTrack, muxer, sound, token);
                muxer.Stop();
            }
        }, token);

    private static (int Track, MediaFormat Format) Select(MediaExtractor extractor, string prefix)
    {
        for (int track = 0; track < extractor.TrackCount; track++)
        {
            var format = extractor.GetTrackFormat(track);
            if (format.GetString(MediaFormat.KeyMime)?.StartsWith(prefix, StringComparison.Ordinal) == true)
                return (track, format);
            format.Dispose();
        }
        throw new InvalidDataException($"Missing {prefix.TrimEnd('/')} track.");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android28.0")]
    private static void Copy(MediaExtractor input, int sourceTrack, MediaMuxer output, int targetTrack, CancellationToken token)
    {
        input.SelectTrack(sourceTrack);
        using var sample = new MediaCodec.BufferInfo();
        ByteBuffer? buffer = null;
        int samples = 0;
        try
        {
            while (input.SampleSize is > 0 and <= int.MaxValue)
            {
                token.ThrowIfCancellationRequested();
                int size = (int)input.SampleSize;
                if (buffer is null || buffer.Capacity() < size)
                {
                    buffer?.Dispose();
                    buffer = ByteBuffer.AllocateDirect(Math.Max(128 * 1024, size));
                }
                buffer.Clear();
                int read = input.ReadSampleData(buffer, 0);
                if (read != size)
                    throw new InvalidDataException("A video or audio sample could not be read.");
                sample.Set(0, read, input.SampleTime, (MediaCodecBufferFlags)((int)input.SampleFlags & 1));
                output.WriteSampleData(targetTrack, buffer, sample);
                samples++;
                if (!input.Advance()) break;
            }
        }
        finally { buffer?.Dispose(); }
        if (samples == 0)
            throw new InvalidDataException("A track contained no media samples.");
    }
}

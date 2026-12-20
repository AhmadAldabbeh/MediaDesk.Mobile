using AVFoundation;
using CoreMedia;
using Foundation;

namespace MediaDesk.Mobile;

internal static class IosVideoMerge
{
    internal static async Task MergeAsync(string videoPath, string audioPath, string outputPath, CancellationToken token)
    {
        using var videoUrl = NSUrl.FromFilename(videoPath);
        using var audioUrl = NSUrl.FromFilename(audioPath);
        using var video = new AVUrlAsset(videoUrl);
        using var audio = new AVUrlAsset(audioUrl);
        using var combined = AVMutableComposition.Create();
        await AddTrackAsync(combined, video, AVMediaTypes.Video, token);
        await AddTrackAsync(combined, audio, AVMediaTypes.Audio, token);
        using var outputUrl = NSUrl.FromFilename(outputPath);
        using var export = new AVAssetExportSession(combined, AVAssetExportSessionPreset.Passthrough.GetConstant()!)
            ?? throw new IOException("Cannot combine the selected video and audio tracks.");
        export.OutputUrl = outputUrl;
        export.OutputFileType = AVFileTypes.Mpeg4.GetConstant();
        using var registration = token.Register(export.CancelExport);
        token.ThrowIfCancellationRequested();
        await export.ExportTaskAsync();
        token.ThrowIfCancellationRequested();
        if (export.Status != AVAssetExportSessionStatus.Completed)
            throw new IOException(export.Error?.LocalizedDescription ?? "The MP4 export failed.");
    }

    private static async Task AddTrackAsync(AVMutableComposition combined, AVAsset asset, AVMediaTypes type, CancellationToken token)
    {
        var tracks = await asset.LoadTracksWithMediaTypeAsync(type);
        token.ThrowIfCancellationRequested();
        using var source = tracks.FirstOrDefault() ?? throw new IOException($"The source has no {type} track.");
        using var target = combined.AddMutableTrack(type.GetConstant()!, 0)
            ?? throw new IOException($"Cannot add a {type} track.");
        if (!target.InsertTimeRange(source.TimeRange, source, CMTime.Zero, out var error))
            throw new IOException(error?.LocalizedDescription ?? $"Cannot combine the {type} track.");
        if (type == AVMediaTypes.Video)
            target.PreferredTransform = source.PreferredTransform;
    }
}


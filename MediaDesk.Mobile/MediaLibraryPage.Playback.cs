using System.Diagnostics;
using CommunityToolkit.Maui.Core;

namespace MediaDesk.Mobile;

internal sealed partial class MediaLibraryPage
{
    // Some videos report a zero duration or position through MediaElement even though they play normally.
    // These helpers fall back to the file metadata (duration) and to a running clock (position).
    private TimeSpan _fallbackDuration;
    private readonly Stopwatch _estimatedClock = new();
    private TimeSpan _estimatedBase;
    private long _zeroPositionSince;
    private bool _estimatingPosition;

    private void BeginPlaybackClock(string path, bool uri)
    {
        _fallbackDuration = TimeSpan.Zero;
        _estimatedClock.Reset();
        _estimatedBase = TimeSpan.Zero;
        _zeroPositionSince = 0;
        _estimatingPosition = false;
#if ANDROID
        _ = ReadFallbackDurationAsync(path, uri);
#endif
    }

    private TimeSpan DisplayDuration() => _player.Duration > TimeSpan.Zero ? _player.Duration : _fallbackDuration;

    private TimeSpan DisplayPosition()
    {
        var reported = _player.Position;
        bool playing = _player.CurrentState == MediaElementState.Playing;
        if (reported > TimeSpan.Zero)
        {
            _estimatingPosition = false;
            _estimatedClock.Reset();
            _zeroPositionSince = 0;
            return reported;
        }

        if (!_estimatingPosition)
        {
            if (!playing)
            {
                _zeroPositionSince = 0;
                return reported;
            }

            long now = Environment.TickCount64;
            if (_zeroPositionSince == 0) _zeroPositionSince = now;
            if (now - _zeroPositionSince < 2000) return reported;
            _estimatingPosition = true;
            _estimatedBase = TimeSpan.Zero;
            _estimatedClock.Restart();
        }

        if (playing) _estimatedClock.Start();
        else _estimatedClock.Stop();

        var estimate = _estimatedBase +
            TimeSpan.FromTicks((long)(_estimatedClock.Elapsed.Ticks * Math.Clamp(_player.Speed, .25, 4)));
        var duration = DisplayDuration();
        return duration > TimeSpan.Zero && estimate > duration ? duration : estimate;
    }

    private async Task SeekToPositionAsync(TimeSpan target)
    {
        await _player.SeekTo(target, CancellationToken.None);
        if (_estimatingPosition)
        {
            _estimatedBase = target;
            _estimatedClock.Restart();
            if (_player.CurrentState != MediaElementState.Playing) _estimatedClock.Stop();
        }
    }

#if ANDROID
    private async Task ReadFallbackDurationAsync(string path, bool uri)
    {
        try
        {
            long milliseconds = await Task.Run(() =>
            {
                using var media = new global::Android.Media.MediaMetadataRetriever();
                if (uri)
                    media.SetDataSource(global::Android.App.Application.Context, global::Android.Net.Uri.Parse(path));
                else
                    media.SetDataSource(path);
                return long.TryParse(media.ExtractMetadata(global::Android.Media.MetadataKey.Duration), out long value) ? value : 0L;
            });
            if (milliseconds > 0 && _playing == path)
                _fallbackDuration = TimeSpan.FromMilliseconds(milliseconds);
        }
        catch (Exception error) { Debug.WriteLine(error); }
    }
#endif

    // Videos opened from the gallery or another app arrive as content:// links whose last segment is a number,
    // so the real file name has to be read from the content provider.
    private static string? ReadExternalMediaName(string path)
    {
#if ANDROID
        try
        {
            var uri = global::Android.Net.Uri.Parse(path);
            if (uri is null) return null;
            if (string.Equals(uri.Scheme, "content", StringComparison.OrdinalIgnoreCase) &&
                global::Android.App.Application.Context.ContentResolver is { } resolver)
            {
                using var cursor = resolver.Query(uri, [global::Android.Provider.OpenableColumns.DisplayName], null, null, null);
                if (cursor is not null && cursor.MoveToFirst())
                {
                    int column = cursor.GetColumnIndex(global::Android.Provider.OpenableColumns.DisplayName);
                    if (column >= 0 && cursor.GetString(column) is { Length: > 0 } name)
                        return name;
                }
            }

            if (uri.LastPathSegment is { Length: > 0 } segment && !segment.All(char.IsDigit))
                return Path.GetFileName(segment);
        }
        catch (Exception error) { Debug.WriteLine(error); }
#endif
        return null;
    }
}

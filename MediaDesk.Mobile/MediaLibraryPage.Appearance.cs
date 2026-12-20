using System.Security.Cryptography;
using System.Text;

namespace MediaDesk.Mobile;

internal sealed partial class MediaLibraryPage
{
    private bool? _appliedDark;
    private bool _continueInBackground = Preferences.Get("ContinuePlaybackInBackground", false);

    private bool KeepPlayingInBackground => _continueInBackground && _playing is not null &&
        _player.CurrentState is CommunityToolkit.Maui.Core.MediaElementState.Playing or
            CommunityToolkit.Maui.Core.MediaElementState.Buffering;

    private void RenderBackgroundPlaybackSetting()
    {
        var label = new Label
        {
            Text = L("متابعة التشغيل بالخلفية", "Continue playback in background", "Wiedergabe im Hintergrund fortsetzen"),
            TextColor = Foreground,
            VerticalOptions = LayoutOptions.Center
        };
        var toggle = new Switch { IsToggled = _continueInBackground, OnColor = Blue };
        SemanticProperties.SetDescription(toggle, label.Text);
        toggle.Toggled += (_, e) =>
        {
            _continueInBackground = e.Value;
            Preferences.Set("ContinuePlaybackInBackground", e.Value);
#if IOS
            ConfigureIosPictureInPicture();
#endif
        };
        _settings.Children.Add(new HorizontalStackLayout { Spacing = 10, Children = { label, toggle } });
    }

    private bool _dark = Preferences.Get("DarkAppearance", false);
    private Color Foreground => _dark ? Color.FromArgb("#E5ECF7") : Ink;
    private Color Surface => _dark ? Color.FromArgb("#192637") : Colors.White;
    private Color ControlSurface => Color.FromArgb(_dark ? "#253A56" : "#E2EEFE");
    private readonly SemaphoreSlim _thumbnailSlots = new(2);
    private string? _seenInCurrentPlayback;

    private static string TabIcon(Section tab) => tab switch
    {
        Section.Videos => "▶",
        Section.Music => "♫",
        Section.Downloads => "↓",
        Section.Favorites => "★",
        _ => "⚙"
    };

    private void ApplyPalette()
    {
        BackgroundColor = _dark ? Color.FromArgb("#101923") : Paper;
        _navigation.BackgroundColor = Surface;
        _query.TextColor = Foreground;
        _link.TextColor = Foreground;
        _status.TextColor = Foreground;
        if (_appliedDark != _dark)
        {
            _appliedDark = _dark;
            _listing.ItemTemplate = new DataTemplate(CreateRow);
        }
    }

    private void RenderAppearanceSetting()
    {
        var toggle = new Switch { IsToggled = _dark, OnColor = Blue };
        var label = new Label { Text = L("الوضع الداكن", "Dark mode", "Dunkler Modus"),
            TextColor = Foreground, VerticalOptions = LayoutOptions.Center };
        toggle.Toggled += (_, e) =>
        {
            _dark = e.Value;
            Preferences.Set("DarkAppearance", _dark);
            if (Application.Current is { } app)
                app.UserAppTheme = _dark ? AppTheme.Dark : AppTheme.Light;
            Render();
        };
        _settings.Children.Add(new HorizontalStackLayout { Spacing = 10, Children = { label, toggle } });
    }

    private static string SeenKey(string path) => "Seen:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));

    private void MarkSeen(string path)
    {
        if (_seenInCurrentPlayback == path) return;
        Preferences.Set(SeenKey(path), true);
        _seenInCurrentPlayback = path;
    }

    private async Task<ImageSource?> ReadThumbnailAsync(string path, bool uri)
    {
        await _thumbnailSlots.WaitAsync();
        try
        {
            var bytes = await Task.Run(() =>
            {
                string cache = Path.Combine(FileSystem.CacheDirectory, SeenKey(path)[5..] + ".jpg");
                if (File.Exists(cache) && File.GetLastWriteTimeUtc(cache) > DateTime.UtcNow.AddDays(-7))
                    return File.ReadAllBytes(cache);
                byte[]? result = null;
#if ANDROID
                using var media = new global::Android.Media.MediaMetadataRetriever();
                if (uri)
                    media.SetDataSource(global::Android.App.Application.Context, global::Android.Net.Uri.Parse(path));
                else
                    media.SetDataSource(path);
                using var frame = OperatingSystem.IsAndroidVersionAtLeast(27)
                    ? media.GetScaledFrameAtTime(0, global::Android.Media.Option.ClosestSync, 192, 108)
                    : media.GetFrameAtTime(0, global::Android.Media.Option.ClosestSync);
                if (frame is not null)
                {
                    using var image = new MemoryStream();
                    if (frame.Compress(global::Android.Graphics.Bitmap.CompressFormat.Jpeg!, 75, image))
                        result = image.ToArray();
                }
#elif IOS
                using var address = uri ? new Foundation.NSUrl(path) : Foundation.NSUrl.FromFilename(path);
                using var asset = new AVFoundation.AVUrlAsset(address);
                using var generator = new AVFoundation.AVAssetImageGenerator(asset) { AppliesPreferredTrackTransform = true,
                    MaximumSize = new CoreGraphics.CGSize(192, 108) };
                using var frame = generator.CopyCGImageAtTime(CoreMedia.CMTime.Zero, out _, out _);
                if (frame is not null)
                {
                    using var image = UIKit.UIImage.FromImage(frame);
                    using var data = image.AsJPEG(.75f);
                    result = data?.ToArray();
                }
#endif
                if (result is not null) File.WriteAllBytes(cache, result);
                return result;
            });
            return bytes is null ? null : ImageSource.FromStream(() => new MemoryStream(bytes, writable: false));
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
            return null;
        }
        finally { _thumbnailSlots.Release(); }
    }
}






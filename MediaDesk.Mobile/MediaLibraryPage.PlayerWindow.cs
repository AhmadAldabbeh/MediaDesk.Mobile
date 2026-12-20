namespace MediaDesk.Mobile;

internal sealed partial class MediaLibraryPage
{
    private bool _enteringFloatingVideo;
    private double? _originalBrightness;
    private SafeAreaEdges _originalSafeArea;
#if ANDROID
    private global::Android.Content.PM.ScreenOrientation? _originalOrientation;
    private global::Android.Views.LayoutInDisplayCutoutMode? _originalCutoutMode;
    private (int Ratio, bool Enabled)? _autoFloatingVideo;
#endif

    private bool IsFloatingVideo
    {
        get
        {
#if ANDROID
            return _enteringFloatingVideo || Platform.CurrentActivity?.IsInPictureInPictureMode == true;
#else
            return false;
#endif
        }
    }

    private void FloatVideo()
    {
        if (!_miniPlayer) SetPlayerSize(true);
    }

    private void UpdateSystemFloatingVideo()
    {
#if ANDROID
        if (!OperatingSystem.IsAndroidVersionAtLeast(31) || Platform.CurrentActivity is not MainActivity activity ||
            activity.PackageManager?.HasSystemFeature("android.software.picture_in_picture") != true) return;
        bool enable = _playing is not null && CanFloatPlayingVideo;
        int ratio = enable ? FloatingVideoRatio() : 1000;
        if (_autoFloatingVideo == (ratio, enable)) return;
        using var builder = new global::Android.App.PictureInPictureParams.Builder();
        builder.SetAutoEnterEnabled(enable);
        if (enable) builder.SetAspectRatio(new global::Android.Util.Rational(ratio, 1000));
        using var parameters = builder.Build();
        if (parameters is null) return;
        try
        {
            activity.SetPictureInPictureParams(parameters);
            _autoFloatingVideo = (ratio, enable);
        }
        catch (Java.Lang.IllegalStateException error) { System.Diagnostics.Debug.WriteLine(error); }
        catch (Java.Lang.SecurityException error) { System.Diagnostics.Debug.WriteLine(error); }
#endif
    }

    private int FloatingVideoRatio() =>
        (int)Math.Round(Math.Clamp((double)_player.MediaWidth / _player.MediaHeight, .43, 2.32) * 1000);

    private void OnLeavingForHome()
    {
        if (_playerPanel is null) return;
        if (CanFloatPlayingVideo)
        {
#if ANDROID
            if (OperatingSystem.IsAndroidVersionAtLeast(31) && _autoFloatingVideo?.Enabled == true) return;
#endif
            EnterSystemFloatingVideo();
        }
        else if (!KeepPlayingInBackground)
            StopPlayback();
    }

    private bool EnterSystemFloatingVideo()
    {
#if ANDROID
        if (Platform.CurrentActivity is MainActivity activity && _player.MediaWidth > 0 && _player.MediaHeight > 0 &&
            activity.PackageManager?.HasSystemFeature("android.software.picture_in_picture") == true)
        {
            if (IsFloatingVideo) return true;
            bool wasMinimized = _miniPlayer;
            _enteringFloatingVideo = true;
            SetPlayerSize(false);
            SetFloatingControls(true);
            try
            {

                var parameters = new global::Android.App.PictureInPictureParams.Builder()
                    .SetAspectRatio(new global::Android.Util.Rational(FloatingVideoRatio(), 1000))!
                    .Build();
                if (parameters is not null && activity.EnterPictureInPictureMode(parameters)) return true;
            }
            catch (Java.Lang.IllegalStateException error) { System.Diagnostics.Debug.WriteLine(error); }
            catch (Java.Lang.SecurityException error) { System.Diagnostics.Debug.WriteLine(error); }
            _enteringFloatingVideo = false;
            SetFloatingControls(false);
            SetPlayerSize(wasMinimized);
        }
#endif
        ShowStatus(L("النافذة العائمة خارج التطبيق غير متاحة لهذا الملف أو الجهاز.",
            "Floating outside the app is unavailable for this file or device.",
            "Das schwebende Fenster ist für diese Datei oder dieses Gerät nicht verfügbar."));
        return false;
    }

    private void SetFloatingControls(bool floating)
    {
        if (_playerPanel is null) return;
        foreach (var child in _playerPanel.Children.OfType<VisualElement>().Where(child => child != _player))
            child.IsVisible = !floating && child is not Label;
        _refreshPlayerControls?.Invoke();
        _player.Aspect = floating || _miniPlayer || !_fillVideo ? Aspect.AspectFit : Aspect.AspectFill;
    }

    private void OnFloatingVideoChanged(bool floating)
    {
        _enteringFloatingVideo = false;
        if (_playerPanel is null) return;
        if (floating)
        {
            SavePlaybackPosition();
            if (_miniPlayer) SetPlayerSize(false);
        }
        SetFloatingControls(floating);
    }

    private void RotatePlayer()
    {
        _showPlayerControls = false;
        _refreshPlayerControls?.Invoke();
#if ANDROID
        if (Platform.CurrentActivity is not MainActivity activity) return;
        _originalOrientation ??= activity.RequestedOrientation;
        activity.RequestedOrientation = Width > Height
            ? global::Android.Content.PM.ScreenOrientation.Portrait
            : global::Android.Content.PM.ScreenOrientation.SensorLandscape;
#elif IOS
        var scene = UIKit.UIApplication.SharedApplication.ConnectedScenes
            .OfType<UIKit.UIWindowScene>().FirstOrDefault(s => s.ActivationState == UIKit.UISceneActivationState.ForegroundActive);
        if (scene is not null && OperatingSystem.IsIOSVersionAtLeast(16))
            scene.RequestGeometryUpdate(new UIKit.UIWindowSceneGeometryPreferencesIOS(Width > Height
                ? UIKit.UIInterfaceOrientationMask.Portrait : UIKit.UIInterfaceOrientationMask.Landscape), null);
#endif
    }

    private void SetImmersive(bool fullscreen)
    {
#if ANDROID
        var window = Platform.CurrentActivity?.Window;
        if (window is null) return;
        if (OperatingSystem.IsAndroidVersionAtLeast(28) && window.Attributes is { } attributes)
        {
            if (fullscreen)
            {
                _originalCutoutMode ??= attributes.LayoutInDisplayCutoutMode;
                attributes.LayoutInDisplayCutoutMode = OperatingSystem.IsAndroidVersionAtLeast(30)
                    ? global::Android.Views.LayoutInDisplayCutoutMode.Always
                    : global::Android.Views.LayoutInDisplayCutoutMode.ShortEdges;
            }
            else if (_originalCutoutMode is { } mode)
            {
                attributes.LayoutInDisplayCutoutMode = mode;
                _originalCutoutMode = null;
            }
            window.Attributes = attributes;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            if (window.InsetsController is not { } controller) return;
            int bars = global::Android.Views.WindowInsets.Type.SystemBars();
            if (fullscreen)
            {
                controller.SystemBarsBehavior = 2;
                controller.Hide(bars);
            }
            else controller.Show(bars);
            return;
        }
#pragma warning disable CS0618
        if (window.DecorView is { } decor)
            decor.SystemUiFlags = fullscreen
                ? global::Android.Views.SystemUiFlags.Fullscreen | global::Android.Views.SystemUiFlags.HideNavigation |
                    global::Android.Views.SystemUiFlags.ImmersiveSticky
                : 0;
#pragma warning restore CS0618
#endif
    }

    private double ReadBrightness()
    {
#if ANDROID
        var window = Platform.CurrentActivity?.Window;
        if (window?.Attributes is not { } attributes) return .5;
        _originalBrightness ??= attributes.ScreenBrightness;
        if (attributes.ScreenBrightness >= 0) return attributes.ScreenBrightness;
        var resolver = Platform.CurrentActivity?.ContentResolver;
        return resolver is null ? .5 : global::Android.Provider.Settings.System.GetInt(resolver, "screen_brightness", 128) / 255d;
#elif IOS
        double current = (double)UIKit.UIScreen.MainScreen.Brightness;
        _originalBrightness ??= current;
        return current;
#else
        return .5;
#endif
    }

    private static void WriteBrightness(double brightness)
    {
#if ANDROID
        var window = Platform.CurrentActivity?.Window;
        if (window?.Attributes is not { } attributes) return;
        attributes.ScreenBrightness = (float)brightness;
        window.Attributes = attributes;
#elif IOS
        UIKit.UIScreen.MainScreen.Brightness = (System.Runtime.InteropServices.NFloat)brightness;
#endif
    }

    private void RestorePlayerWindow()
    {
        SetImmersive(false);
        SafeAreaEdges = _originalSafeArea;
        if (_originalBrightness is double brightness)
            WriteBrightness(brightness);
        _originalBrightness = null;
#if ANDROID
        if (_originalOrientation is { } orientation && Platform.CurrentActivity is MainActivity activity)
            activity.RequestedOrientation = orientation;
        _originalOrientation = null;
#endif
    }
}









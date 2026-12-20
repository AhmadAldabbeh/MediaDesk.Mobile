using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Views;

namespace MediaDesk.Mobile;

internal sealed partial class MediaLibraryPage
{
    private readonly Grid _root;
    private Grid? _playerPanel;
    private bool _miniPlayer;
#if ANDROID
    private Action<global::Android.Views.MotionEvent>? _androidMiniTouch;
#endif
    private bool _showPlayerControls;
    private Action? _refreshPlayerControls;
    private bool _fillVideo;
    private bool _restoringPosition;
    private CancellationTokenSource? _playbackLifetime;
    private EventHandler? _mediaOpened;
    private EventHandler? _mediaEnded;
    private double _savedPosition;
    private double _pendingResume;
    private bool _reachedEnd;
    private string? _lastExternalMedia;
    private IDispatcherTimer? _playerTimer;
    private long _lastBack;

    private void OpenPlayer(string path, string title, bool uri)
    {
        StopPlayback();
        SetDrawerVisible(false);
        _playing = path;
        _player.MetadataTitle = title;
        _player.MetadataArtist = "MediaDesk";
#if IOS
        AVFoundation.AVAudioSession.SharedInstance().SetCategory(AVFoundation.AVAudioSessionCategory.Playback, 0, out _);
#endif
        _originalSafeArea = SafeAreaEdges;
        SafeAreaEdges = SafeAreaEdges.None;
        _fillVideo = false;
        _player.Scale = 1;
        _player.Aspect = Aspect.AspectFit;
        SetImmersive(true);
        _miniPlayer = false;
        _showPlayerControls = true;

        var panel = new Grid { BackgroundColor = Colors.Black, FlowDirection = FlowDirection.LeftToRight,
            IsClippedToBounds = true, SafeAreaEdges = SafeAreaEdges.None };
        _playerPanel = panel;
        panel.Add(_player);

        var header = new Grid
        {
            Padding = new Thickness(10, 4), BackgroundColor = Color.FromArgb("#B0142235"),
            VerticalOptions = LayoutOptions.Start, ColumnSpacing = 6,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) }
        };
        var exit = PlayerButton("×", PlayerExitDescription(), ExitPlayer);
        header.Add(exit);
        var playerTitle = new Label { Text = title, TextColor = Colors.White, LineBreakMode = LineBreakMode.TailTruncation,
            VerticalOptions = LayoutOptions.Fill, VerticalTextAlignment = TextAlignment.Center };
        header.Add(playerTitle, 1);

        header.Add(PlayerButton("⛶", L("ملء الشاشة أو عرض كامل الصورة", "Fill screen or fit video", "Bild füllen oder einpassen"), () =>
        {
            if (_miniPlayer) { SetPlayerSize(false); return; }
            _player.Scale = 1;
            _fillVideo = !_fillVideo;
            _player.Aspect = _fillVideo ? Aspect.AspectFill : Aspect.AspectFit;
        }), 2);
        header.Add(PlayerButton("⤾", L("تدوير الشاشة", "Rotate screen", "Bildschirm drehen"), RotatePlayer), 3);
        header.Add(PlayerButton("▣", L("نافذة عائمة", "Floating window", "Schwebendes Fenster"), FloatVideo), 4);
        var playback = PlayerButton("Ⅱ", L("تشغيل أو إيقاف مؤقت", "Play or pause", "Abspielen oder pausieren"), () =>
        {
            if (_player.CurrentState == MediaElementState.Playing) { SavePlaybackPosition(); _player.Pause(); UpdateSystemFloatingVideo(); }
            else _player.Play();
        });
        var time = new Label { TextColor = Colors.White, FontSize = 12, VerticalOptions = LayoutOptions.Center };
        var seek = new Slider { Maximum = 1, MinimumTrackColor = Colors.CornflowerBlue, ThumbColor = Colors.White };
        bool dragging = false;
        seek.DragStarted += (_, _) => dragging = true;
        seek.DragCompleted += async (_, _) =>
        {
            try { await GuardAsync(() => SeekToPositionAsync(TimeSpan.FromSeconds(seek.Value))); }
            finally { dragging = false; }
        };
        var limit = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }
        };
        limit.Add(seek);
        limit.Add(time, 1);
        int speed = 0;
        double[] speeds = [1, 1.25, 1.5, 2, .75];
        Button? rate = null;
        rate = PlayerButton("1×", L("سرعة التشغيل", "Playback speed", "Wiedergabegeschwindigkeit"), () =>
        {
            speed = (speed + 1) % speeds.Length;
            _player.Speed = speeds[speed];
            rate!.Text = $"{speeds[speed]:0.##}×";
        });
        var rewind = PlayerButton("↶", L("رجوع ١٠ ثوانٍ", "Back ten seconds", "Zehn Sekunden zurück"),
            () => _ = SeekRelativeAsync(-10));
        var forward = PlayerButton("↷", L("تقديم ١٠ ثوانٍ", "Forward ten seconds", "Zehn Sekunden vor"),
            () => _ = SeekRelativeAsync(10));
        var controls = new HorizontalStackLayout { HorizontalOptions = LayoutOptions.Center, Spacing = 14,
            Children = { rewind, playback, forward, rate } };
        var footer = new VerticalStackLayout { BackgroundColor = Color.FromArgb("#C0142235"),
            Padding = new Thickness(12, 4), VerticalOptions = LayoutOptions.End, Children = { limit, controls } };

        var volumeLabel = new Label { IsVisible = false, TextColor = Colors.White, BackgroundColor = Color.FromArgb("#D0142235"),
            Padding = new Thickness(10), VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.End,
            Margin = new Thickness(0, 0, 12, 0), InputTransparent = true };
        var swipeArea = new Grid { WidthRequest = 76, HorizontalOptions = LayoutOptions.End, BackgroundColor = Colors.Transparent };
        double startVolume = 0;
        var swipe = new PanGestureRecognizer();
        swipe.PanUpdated += (_, e) =>
        {
            if (e.StatusType == GestureStatus.Started) startVolume = _player.Volume;
            if (e.StatusType == GestureStatus.Running)
            {
                _player.Volume = Math.Clamp(startVolume - e.TotalY / Math.Max(100, panel.Height * .65), 0, 1);
                volumeLabel.Text = $"♫  {_player.Volume:P0}";
                volumeLabel.IsVisible = true;
            }
            if (e.StatusType is GestureStatus.Completed or GestureStatus.Canceled) volumeLabel.IsVisible = false;
        };
        swipeArea.GestureRecognizers.Add(swipe);
        var tapArea = new Grid { BackgroundColor = Colors.Transparent };
        AttachControlsTap(tapArea);
        AttachMiniPlayerGestures(tapArea, panel);
        AttachControlsTap(swipeArea);
        panel.Add(tapArea);
        panel.Add(swipeArea);
        panel.Add(volumeLabel);
        var brightnessArea = AddBrightnessGesture(panel);
        panel.Add(header);
        panel.Add(footer);
        var miniPlay = PlayerButton("Ⅱ", L("تشغيل أو إيقاف مؤقت", "Play or pause", "Wiedergabe oder Pause"),
            () =>
            {
                if (_player.CurrentState == MediaElementState.Playing)
                {
                    SavePlaybackPosition();
                    _player.Pause();
                    UpdateSystemFloatingVideo();
                }
                else _player.Play();
            });
        var miniControls = new HorizontalStackLayout
        {
            IsVisible = false, Spacing = 6, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
            Children =
            {
                PlayerButton("×", L("إغلاق", "Close", "Schließen"), StopPlayback),
                miniPlay,
                PlayerButton("⛶", L("تكبير", "Expand", "Vergrößern"), () => SetPlayerSize(false))
            }
        };
        panel.Add(miniControls);

        _refreshPlayerControls = () =>
        {
            bool visible = !IsFloatingVideo && _showPlayerControls;
            brightnessArea.IsVisible = !IsFloatingVideo && !_miniPlayer;
            if (header.Children[3] is View rotate) rotate.IsVisible = !_miniPlayer;
            if (header.Children[4] is View floating) floating.IsVisible = !_miniPlayer;
            header.IsVisible = visible && !_miniPlayer;
            miniControls.IsVisible = visible && _miniPlayer;
            footer.IsVisible = visible && !_miniPlayer;
            foreach (var control in new[] { rewind, forward, rate }) control.IsVisible = !_miniPlayer;
            swipeArea.IsVisible = !IsFloatingVideo && !_miniPlayer;
            tapArea.IsVisible = !IsFloatingVideo;
            string description = PlayerExitDescription();
            ToolTipProperties.SetText(exit, description);
            SemanticProperties.SetDescription(exit, description);
#if ANDROID
            if (exit.Handler?.PlatformView is global::Android.Views.View view)
                view.TooltipText = description;
#endif
        };
        _root.Add(panel);
        Grid.SetRowSpan(panel, 4);
        panel.ZIndex = 5;
        _player.HeightRequest = -1;
        _player.Speed = 1;
        _player.IsVisible = true;
        StartPlaybackFromSavedPosition(path, uri);

        var timer = Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(350);
        timer.Tick += (_, _) =>
        {
            UpdateSystemFloatingVideo();
            _ = RestoreSavedPlaybackAsync();
            playback.Text = _player.CurrentState == MediaElementState.Playing ? "Ⅱ" : "▶";
            miniPlay.Text = playback.Text;
            time.Text = $"{PlayerTime(DisplayPosition())} / {PlayerTime(DisplayDuration())}";
            if (_player.CurrentState == MediaElementState.Playing)
            {
                MarkSeen(path);
                if (Math.Abs(DisplayPosition().TotalSeconds - _savedPosition) >= 4) SavePlaybackPosition();
            }
            if (!dragging)
            {
                seek.Maximum = Math.Max(1, DisplayDuration().TotalSeconds);
                seek.Value = DisplayPosition().TotalSeconds;
            }

        };
        _playerTimer = timer;
        timer.Start();
    }

    private static string PositionKey(string path) => "PlaybackPosition:" + SeenKey(path)[5..];

    private void StartPlaybackFromSavedPosition(string path, bool uri)
    {
        _savedPosition = Preferences.Get(PositionKey(path), 0d);
        _reachedEnd = false;
        _pendingResume = _savedPosition;
        _restoringPosition = false;
        _playbackLifetime = new CancellationTokenSource();
        _mediaOpened = (_, _) =>
        {
            _player.MediaOpened -= _mediaOpened;
#if IOS
            ConfigureIosPictureInPicture();
#endif
            _player.Play();
        };
        _mediaEnded = (_, _) =>
        {
            _reachedEnd = true;
            Preferences.Remove(PositionKey(path));
            _savedPosition = 0;
#if ANDROID
            if (Platform.CurrentActivity is MainActivity activity && activity.IsInPictureInPictureMode)
            {
                StopPlayback();
                activity.Finish();
            }
#endif
        };
        _player.MediaOpened += _mediaOpened;
        _player.MediaEnded += _mediaEnded;
        _player.Source = uri ? MediaSource.FromUri(new Uri(path)) : MediaSource.FromFile(path);
        BeginPlaybackClock(path, uri);
    }

    private async Task RestoreSavedPlaybackAsync()
    {
        if (_pendingResume <= 0 || _player.CurrentState != MediaElementState.Playing ||
            DisplayDuration() <= TimeSpan.Zero || _playbackLifetime is null) return;
        var lifetime = _playbackLifetime;
        double target = _pendingResume;
        _pendingResume = 0;
        if (target >= DisplayDuration().TotalSeconds - 1) return;
        _restoringPosition = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            await _player.SeekTo(TimeSpan.FromSeconds(target), timeout.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
        finally
        {
            if (ReferenceEquals(_playbackLifetime, lifetime)) _restoringPosition = false;
        }
    }

    private void SavePlaybackPosition()
    {
        if (_playing is null || _restoringPosition || _pendingResume > 0 || _reachedEnd) return;
        double position = DisplayPosition().TotalSeconds;
        if (position < .5) return;
        if (DisplayDuration() > TimeSpan.Zero && DisplayDuration().TotalSeconds - position <= 1)
        {
            Preferences.Remove(PositionKey(_playing));
            _savedPosition = 0;
        }
        else
        {
            Preferences.Set(PositionKey(_playing), position);
            _savedPosition = position;
        }
    }

    private View AddBrightnessGesture(Grid panel)
    {
        var indicator = new Label { IsVisible = false, TextColor = Colors.White, BackgroundColor = Color.FromArgb("#D0142235"),
            Padding = new Thickness(10), VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.Start,
            Margin = new Thickness(12, 0, 0, 0), InputTransparent = true };
        var area = new Grid { WidthRequest = 76, HorizontalOptions = LayoutOptions.Start, BackgroundColor = Colors.Transparent };
        double start = 0;
        var swipe = new PanGestureRecognizer();
        swipe.PanUpdated += (_, e) =>
        {
            if (e.StatusType == GestureStatus.Started) start = ReadBrightness();
            if (e.StatusType == GestureStatus.Running)
            {
                double value = Math.Clamp(start - e.TotalY / Math.Max(100, panel.Height * .65), .02, 1);
                WriteBrightness(value);
                indicator.Text = $"☀  {value:P0}";
                indicator.IsVisible = true;
            }
            if (e.StatusType is GestureStatus.Completed or GestureStatus.Canceled) indicator.IsVisible = false;
        };
        area.GestureRecognizers.Add(swipe);
        AttachControlsTap(area);
        panel.Add(area);
        panel.Add(indicator);
        return area;
    }

    private Task SeekRelativeAsync(double seconds) => GuardAsync(() => SeekToPositionAsync(
        TimeSpan.FromSeconds(Math.Clamp(DisplayPosition().TotalSeconds + seconds, 0, Math.Max(0, DisplayDuration().TotalSeconds)))));

    private static string PlayerTime(TimeSpan time) => time.TotalHours >= 1
        ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    private static Button PlayerButton(string glyph, string description, Action action)
    {
        var button = new Button { Text = glyph, TextColor = Colors.White, CornerRadius = 21,
            HeightRequest = 42, MinimumWidthRequest = 44, FontSize = 18, Padding = new Thickness(7, 0),
            BackgroundColor = Color.FromArgb("#CF24374F") };
        IconHelp(button, description);
        button.Clicked += (_, _) => action();
        return button;
    }

    private void AttachControlsTap(View area)
    {
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            _showPlayerControls = !_showPlayerControls;
            _refreshPlayerControls?.Invoke();
        };
        area.GestureRecognizers.Add(tap);
    }

    private string PlayerExitDescription() => _miniPlayer
        ? L("إغلاق المشغّل", "Close player", "Player schließen")
        : L("رجوع إلى المكتبة", "Back to library", "Zurück zur Bibliothek");

    private bool CanFloatPlayingVideo => _player.MediaWidth > 0 && _player.MediaHeight > 0 &&
        _player.CurrentState is MediaElementState.Playing or MediaElementState.Buffering;

    private void ExitPlayer()
    {
        if (!_miniPlayer && CanFloatPlayingVideo) SetPlayerSize(true);
        else StopPlayback();
    }

    private void SetPlayerSize(bool minimized)
    {
        if (_playerPanel is null) return;
        _miniPlayer = minimized;
        _player.Scale = 1;
        _showPlayerControls = !minimized;
        _player.Aspect = minimized || !_fillVideo ? Aspect.AspectFit : Aspect.AspectFill;
        _playerPanel.HorizontalOptions = minimized ? LayoutOptions.Start : LayoutOptions.Fill;
        _playerPanel.VerticalOptions = minimized ? LayoutOptions.Start : LayoutOptions.Fill;
        if (minimized) ResizeMiniPlayer(_playerPanel, Math.Min(260, Width * .60));
        else
        {
            _playerPanel.WidthRequest = -1;
            _playerPanel.HeightRequest = -1;
            _playerPanel.Clip = null;
        }
        _playerPanel.Margin = 0;
        _playerPanel.TranslationX = minimized ? Math.Max(0, _root.Width - _playerPanel.WidthRequest - 10) : 0;
        _playerPanel.TranslationY = minimized ? Math.Max(0, _root.Height - _playerPanel.HeightRequest - 10) : 0;
        SafeAreaEdges = minimized ? _originalSafeArea : SafeAreaEdges.None;
        SetImmersive(!minimized);
        _refreshPlayerControls?.Invoke();
    }

    private void ResizeMiniPlayer(Grid panel, double requestedWidth)
    {
        double ratio = _player.MediaHeight > 0 ? Math.Clamp((double)_player.MediaWidth / _player.MediaHeight, .43, 2.32) : 16d / 9;
        double maxWidth = Math.Max(1, Math.Min(_root.Width - 20, (_root.Height - 20) * ratio));
        double width = Math.Clamp(requestedWidth, Math.Min(150, maxWidth), maxWidth);
        panel.WidthRequest = width;
        panel.HeightRequest = width / ratio;
    }

    private void AttachMiniPlayerGestures(View surface, Grid panel)
    {
        bool pinching = false;
        bool dragging = false;
        double requestedWidth = 0;
        double dragX = 0, dragY = 0;
        (double X, double Y)? resizeAnchor = null;

        void MoveTo(double x, double y)
        {
            panel.TranslationX = Math.Clamp(x, 0, Math.Max(0, _root.Width - panel.Width)) - panel.X;
            panel.TranslationY = Math.Clamp(y, 0, Math.Max(0, _root.Height - panel.Height)) - panel.Y;
        }

        var pinch = new PinchGestureRecognizer();
        pinch.PinchUpdated += (_, e) =>
        {
            if (IsFloatingVideo) return;
            if (!_miniPlayer)
            {
                if (e.Status == GestureStatus.Running && double.IsFinite(e.Scale) && e.Scale > 0)
                    _player.Scale = Math.Clamp(_player.Scale * e.Scale, 1, 4);
                return;
            }
            if (e.Status == GestureStatus.Started)
            {
                pinching = true;
                dragging = false;
                requestedWidth = panel.Width;
                resizeAnchor = (panel.X + panel.TranslationX + panel.Width / 2,
                    panel.Y + panel.TranslationY + panel.Height / 2);
            }
            else if (e.Status == GestureStatus.Running && pinching && double.IsFinite(e.Scale) && e.Scale > 0)
            {
                ResizeMiniPlayer(panel, requestedWidth * e.Scale);
                requestedWidth = panel.WidthRequest;
            }
            else if (e.Status is GestureStatus.Completed or GestureStatus.Canceled)
                pinching = false;
        };

#if ANDROID
        bool trackingTouch = false;
        double downX = 0, downY = 0, density = 1;
        var origin = new int[2];
        _androidMiniTouch = motion =>
        {
            if (!_miniPlayer || IsFloatingVideo)
            {
                trackingTouch = dragging = false;
                return;
            }

            switch (motion.ActionMasked)
            {
                case global::Android.Views.MotionEventActions.Down:
                    trackingTouch = dragging = false;
                    if (surface.Handler?.PlatformView is not global::Android.Views.View native || !native.IsShown) break;
                    native.GetLocationOnScreen(origin);
                    downX = motion.RawX;
                    downY = motion.RawY;
                    trackingTouch = downX >= origin[0] && downX < origin[0] + native.Width &&
                        downY >= origin[1] && downY < origin[1] + native.Height;
                    if (!trackingTouch) break;
                    density = native.Resources?.DisplayMetrics?.Density ?? 1;
                    dragX = panel.X + panel.TranslationX;
                    dragY = panel.Y + panel.TranslationY;
                    resizeAnchor = null;
                    break;

                case global::Android.Views.MotionEventActions.Move when trackingTouch && !pinching && motion.PointerCount == 1:
                    double dx = (motion.RawX - downX) / density;
                    double dy = (motion.RawY - downY) / density;
                    if (!dragging && dx * dx + dy * dy < 36) break;
                    dragging = true;
                    MoveTo(dragX + dx, dragY + dy);
                    break;

                case global::Android.Views.MotionEventActions.PointerDown:
                case global::Android.Views.MotionEventActions.Up:
                case global::Android.Views.MotionEventActions.Cancel:
                    trackingTouch = dragging = false;
                    break;
            }
        };
#else
        var drag = new PanGestureRecognizer { TouchPoints = 1 };
        drag.PanUpdated += (_, e) =>
        {
            if (!_miniPlayer || pinching) return;
            if (e.StatusType == GestureStatus.Started)
            {
                dragging = true;
                resizeAnchor = null;
                dragX = panel.X + panel.TranslationX;
                dragY = panel.Y + panel.TranslationY;
            }
            else if (e.StatusType == GestureStatus.Running && dragging)
                MoveTo(dragX + e.TotalX, dragY + e.TotalY);
            else if (e.StatusType is GestureStatus.Completed or GestureStatus.Canceled)
                dragging = false;
        };
        surface.GestureRecognizers.Add(drag);
#endif
        panel.SizeChanged += (_, _) =>
        {
            if (!_miniPlayer || panel.Width <= 0 || panel.Height <= 0) return;
            panel.Clip = new Microsoft.Maui.Controls.Shapes.RoundRectangleGeometry
            {
                CornerRadius = new CornerRadius(14), Rect = new Rect(0, 0, panel.Width, panel.Height)
            };
            if (resizeAnchor is { } anchor)
            {
                MoveTo(anchor.X - panel.Width / 2, anchor.Y - panel.Height / 2);
                if (!pinching) resizeAnchor = null;
            }
            else MoveTo(panel.X + panel.TranslationX, panel.Y + panel.TranslationY);
        };
        surface.GestureRecognizers.Add(pinch);
    }
    private void StopPlayback()
    {
        if (_playerPanel is null) return;
        SavePlaybackPosition();
        _playbackLifetime?.Cancel();
        _playbackLifetime?.Dispose();
        _playbackLifetime = null;
        _player.MediaOpened -= _mediaOpened;
        _player.MediaEnded -= _mediaEnded;
        _restoringPosition = false;
        RestorePlayerWindow();
        _playerTimer?.Stop();
        _playerTimer = null;
        _player.Stop();
        _player.Source = null;
        _playerPanel.Children.Remove(_player);
        _root.Children.Remove(_playerPanel);
        _playerPanel = null;
#if ANDROID
        _androidMiniTouch = null;
#endif
        _refreshPlayerControls = null;
        _playing = null;
        UpdateSystemFloatingVideo();

        Refresh();
    }

    private void LeaveFolder()
    {
        if (_folder is null) return;
        string? parent = _folder.StartsWith(DeviceFolderPrefix, StringComparison.Ordinal) ? null : Path.GetDirectoryName(_folder);
        string root = _library.Folder(ActiveKind);
        _folder = parent is not null && parent.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? parent : null;
        _lastBack = 0;
        _query.Text = "";
        Render();
    }

    protected override bool OnBackButtonPressed()
    {
        if (_drawer.IsVisible)
        {
            SetDrawerVisible(false);
            return true;
        }
        if (_playerPanel is not null && !_miniPlayer)
        {
            if (KeepPlayingInBackground) SetPlayerSize(true);
            else ExitPlayer();
            return true;
        }
        if (_miniPlayer && _playerPanel is not null)
        {
            if (CanFloatPlayingVideo && EnterSystemFloatingVideo()) return true;
            if (!KeepPlayingInBackground) StopPlayback();
#if ANDROID
            if (Platform.CurrentActivity is MainActivity activity && activity.MoveTaskToBack(true)) return true;
#endif
            return base.OnBackButtonPressed();
        }
        if (_folder is not null)
        {
            LeaveFolder();
            return true;
        }
        if (_section != Section.Videos)
        {
            Navigate(Section.Videos);
            return true;
        }
        long now = Environment.TickCount64;
        if (_lastBack != 0 && now - _lastBack < 2200)
        {
            _lastBack = 0;
            return base.OnBackButtonPressed();
        }
        _lastBack = now;
        ShowStatus(L("اضغط رجوع مرة ثانية للخروج", "Press Back again to exit", "Zum Beenden erneut Zurück drücken"));
        return true;
    }

#if ANDROID
    private void OnAndroidScreenTouch(global::Android.Views.MotionEvent motion) => _androidMiniTouch?.Invoke(motion);
#endif

    private void AttachMediaIntents()
    {
#if ANDROID
        if (Platform.CurrentActivity is not MainActivity activity) return;
        activity.ScreenTouch -= OnAndroidScreenTouch;
        activity.ScreenTouch += OnAndroidScreenTouch;
        activity.LeavingForHome -= OnLeavingForHome;
        activity.LeavingForHome += OnLeavingForHome;
        activity.FloatingVideoChanged -= OnFloatingVideoChanged;
        activity.FloatingVideoChanged += OnFloatingVideoChanged;
        activity.ExternalMediaRequested -= OpenExternalMedia;
        activity.ExternalMediaRequested += OpenExternalMedia;
        if (activity.Intent?.Action == global::Android.Content.Intent.ActionView &&
            activity.Intent.Data?.ToString() is { } path && path != _lastExternalMedia)
            OpenExternalMedia(path);
#endif
    }

    private void OpenExternalMedia(string path)
    {
        _lastExternalMedia = path;
        OpenPlayer(path, ReadExternalMediaName(path) ?? L("ملف وسائط", "Media file", "Mediendatei"), uri: true);
    }
}























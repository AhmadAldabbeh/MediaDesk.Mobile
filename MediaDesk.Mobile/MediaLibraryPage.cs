using CommunityToolkit.Maui.Views;
using MediaDesk.Core;

namespace MediaDesk.Mobile;

internal sealed partial class MediaLibraryPage : ContentPage
{
    private enum Section { Videos, Music, Downloads, Favorites, Settings }

    private static readonly Color Ink = Color.FromArgb("#122B4C");
    private static readonly Color Blue = Color.FromArgb("#135BC8");
    private static readonly Color Paper = Color.FromArgb("#F4F7FC");
    private readonly MobileLibrary _library = new();
    private readonly MediaService _media = new();
    private readonly MediaElement _player = new()
    {
        ShouldShowPlaybackControls = false, ShouldAutoPlay = false, IsVisible = false,
#if ANDROID
        AndroidViewType = CommunityToolkit.Maui.Core.AndroidViewType.TextureView
#endif
    };
    private readonly Entry _query = new() { TextColor = Ink, ClearButtonVisibility = ClearButtonVisibility.WhileEditing };
    private readonly Entry _link = new() { Keyboard = Keyboard.Create(KeyboardFlags.None), FlowDirection = FlowDirection.LeftToRight, TextColor = Ink };
    private readonly Label _heading = new() { FontSize = 25, FontAttributes = FontAttributes.Bold, TextColor = Ink };
    private readonly Label _status = new() { FontSize = 13, TextColor = Ink, IsVisible = false };
    private readonly ActivityIndicator _downloadWaiting = new() { Color = Blue, WidthRequest = 24, HeightRequest = 24, IsVisible = false };
    private readonly ProgressBar _progress = new() { ProgressColor = Blue, IsVisible = false };
    private readonly Grid _body = new() { Padding = new Thickness(16, 8), RowSpacing = 8 };
    private readonly VerticalStackLayout _actions = new() { Spacing = 6 };
    private readonly VerticalStackLayout _navigation = new() { Spacing = 6, Padding = 12 };
    private readonly CollectionView _listing = new() { SelectionMode = SelectionMode.None };
    private readonly VerticalStackLayout _settings = new() { Spacing = 12 };
    private readonly ScrollView _settingsScroll = new() { IsVisible = false };
    private CancellationTokenSource? _activeDownload;
    private Section _section;
    private string? _folder;
    private string? _playing;

    private int _language = Preferences.Get("Language", 0);

    public MediaLibraryPage()
    {
        if (Application.Current is { } app) app.UserAppTheme = _dark ? AppTheme.Dark : AppTheme.Light;
        _query.TextChanged += (_, _) => Refresh();


        var header = new Label
        {
            Text = "MediaDesk", TextColor = Colors.White, FontSize = 22,
            FontAttributes = FontAttributes.Bold, Padding = new Thickness(19, 13), FlowDirection = FlowDirection.LeftToRight
        };
        var body = _body;
        foreach (var size in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Star })
            body.RowDefinitions.Add(new RowDefinition(size));
        
        body.Add(_actions, 0, 1);
        body.Add(_query, 0, 2);
        var progressRow = new Grid { ColumnSpacing = 8, ColumnDefinitions =
        {
            new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)
        }};
        _progress.HeightRequest = 8;
        _progress.VerticalOptions = LayoutOptions.Center;
        progressRow.Add(_progress);
        progressRow.Add(_downloadWaiting, 1);
        body.Add(progressRow, 0, 3);
        body.Add(_status, 0, 4);
        body.Add(new BoxView { HeightRequest = 3, Color = Blue, Opacity = .55 }, 0, 5);
        body.RowDefinitions[5].Height = GridLength.Auto;
        body.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        body.Add(_listing, 0, 6);
        _settingsScroll.Content = _settings;
        body.Add(_settingsScroll, 0, 6);

        _root = new Grid { FlowDirection = FlowDirection.LeftToRight, RowDefinitions =
        {
            new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto),
            new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto)
        }};
        var banner = new Grid { BackgroundColor = Ink, FlowDirection = FlowDirection.LeftToRight,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        banner.Add(header);
        banner.Add(_heading, 1);
        _menuButton = new Button { Text = "☰", FontSize = 24, TextColor = Colors.White,
            BackgroundColor = Colors.Transparent, WidthRequest = 54 };
        IconHelp(_menuButton, L("القائمة", "Menu", "Menü"));
        _menuButton.Clicked += (_, _) => SetDrawerVisible(!_drawer.IsVisible);
        banner.Add(_menuButton, 2);
        _heading.TextColor = Colors.White;
        _heading.FontSize = 15;
        _heading.VerticalOptions = LayoutOptions.Center;
        _root.Add(banner, 0, 0);

        var wallpaper = new Image
        {
            Source = "mediadesk_background.png",
            Aspect = Aspect.AspectFit,
            MaximumWidthRequest = 340,
            MaximumHeightRequest = 340,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Opacity = .15,
            InputTransparent = true
        };
        AutomationProperties.SetIsInAccessibleTree(wallpaper, false);
        _root.Add(wallpaper, 0, 2);
        _root.Add(body, 0, 2);
        AddDrawer();
        _link.Focused += async (_, _) => await GuardAsync(PasteLinkIfEmptyAsync);
#if ANDROID
        _link.HandlerChanged += (_, _) =>
        {
            if (_link.Handler?.PlatformView is global::Android.Views.View view)
                view.ImportantForAutofill = global::Android.Views.ImportantForAutofill.NoExcludeDescendants;
        };
#endif
        _link.Completed += async (_, _) => await GuardAsync(StartDownloadAsync);
        Content = _root;
        Render();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (Window is { } window)
        {
            window.Deactivated -= PauseIfNeeded;
            window.Deactivated += PauseIfNeeded;
            window.Stopped -= PauseDownloadOnBackground;
            window.Stopped += PauseDownloadOnBackground;
        }
        AttachMediaIntents();
        _ = GuardAsync(LoadOnAppearanceAsync);
        Refresh();
    }

    private async Task LoadOnAppearanceAsync()
    {
        await LoadDeviceMediaAsync();
#if ANDROID
        if (Preferences.Get("DownloadFolder", "").Length == 0)
            await AndroidPublicDownloads.EnsureFolderAsync();
#endif
        ReloadExternalDownloads();
        Refresh();
    }

    private void PauseDownloadOnBackground(object? sender, EventArgs e)
    {
        _activeDownload?.Cancel();
        PauseIfNeeded(sender, e);
    }

    private void PauseIfNeeded(object? sender, EventArgs e)
    {
        SavePlaybackPosition();
        if (!IsFloatingVideo && !KeepPlayingInBackground && _playing is not null)
            _player.Pause();
    }

    private string L(string ar, string en, string de) => _language switch { 1 => en, 2 => de, _ => ar };
    private string SectionTitle(Section tab) => tab switch
    {
        Section.Videos => L("الفيديوهات", "Videos", "Videos"),
        Section.Music => L("الموسيقى", "Music", "Musik"),
        Section.Downloads => L("التنزيلات", "Downloads", "Downloads"),
        Section.Favorites => L("المفضلة", "Favorites", "Favoriten"),
        _ => L("الإعدادات", "Settings", "Einstellungen")
    };

    private LibraryKind ActiveKind => _section == Section.Music ? LibraryKind.Music : LibraryKind.Videos;

    private void Navigate(Section tab)
    {
        _lastBack = 0;
        _section = tab;
        if (tab is Section.Downloads or Section.Videos or Section.Music) ReloadExternalDownloads();
        _folder = null;
        _query.Text = "";
        Render();
        _ = GuardAsync(LoadDeviceMediaAsync);
    }

    private void Render()
    {
        _body.FlowDirection = _language == 0 ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        ApplyPalette();
        _heading.Text = SectionTitle(_section);
        _query.Placeholder = L("ابحث باسم الملف", "Search files", "Dateien suchen");
        _link.Placeholder = L("ألصق رابط الفيديو أو الملف", "Paste a video or file URL", "Video- oder Dateilink einfügen");
        _query.IsVisible = _section != Section.Settings;
        _listing.IsVisible = _query.IsVisible;
        _settingsScroll.IsVisible = !_query.IsVisible;
        _navigation.Children.Clear();
        SetDrawerVisible(false);
        ToolTipProperties.SetText(_menuButton, L("القائمة", "Menu", "Menü"));
        foreach (Section tab in Enum.GetValues<Section>())
            AddMenuAction(TabIcon(tab), SectionTitle(tab), () => { Navigate(tab); return Task.CompletedTask; }, tab == _section);
        _actions.Children.Clear();
        _downloadControl = null;
        if (_section is Section.Music or Section.Videos)
        {

            if (_folder is not null)
            {
                _actions.Children.Add(new Label { Text = GetFolderTitle(_folder), TextColor = Foreground,
                    FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.TailTruncation });
                AddMenuAction("↩", L("رجوع", "Back", "Zurück"), () =>
                {
                    LeaveFolder();
                    return Task.CompletedTask;
                });
            }
            AddMenuAction("+", L("مجلد جديد", "New folder", "Neuer Ordner"), CreateFolderAsync);
#if IOS
            AddMenuAction("⇩", L("إضافة من الملفات", "Add from Files", "Aus Dateien hinzufügen"), ImportIosFilesAsync);
            if (_section == Section.Videos)
                AddMenuAction("▣", L("إضافة من الصور", "Add from Photos", "Aus Fotos hinzufügen"), ImportIosVideoAsync);
#endif
        }
        else if (_section == Section.Downloads)
        {
            if (_link.Parent is Border previousBorder)
                previousBorder.Content = null;
            var linkRow = new Grid { ColumnSpacing = 6, ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            }};
            linkRow.Add(new Border
            {
                Stroke = Blue, StrokeThickness = 1, BackgroundColor = Surface,
                Padding = new Thickness(10, 3), Content = _link,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 }
            });
            linkRow.Add(MakeButton(L("لصق", "Paste", "Einfügen"), async () => _link.Text = await Clipboard.GetTextAsync()), 1);
            linkRow.Add(MakeButton(L("تنزيل", "Download", "Laden"), StartDownloadAsync, true), 2);
            _actions.Children.Add(linkRow);
            _downloadControl = MakeButton("", ToggleDownloadAsync);
            _actions.Children.Add(_downloadControl);
            UpdateDownloadButtons();

        }
        else if (_section == Section.Settings)
        {
            _settings.Children.Clear();
            RenderFolderSetting();
            RenderAppearanceSetting();
            RenderBackgroundPlaybackSetting();
        }

        Refresh();
    }

    private Button MakeButton(string title, Func<Task> command, bool primary = false)
    {
        var button = new Button
        {
            Text = title, FontSize = 13, CornerRadius = 11, Padding = new Thickness(9, 7),
            BackgroundColor = primary ? Blue : ControlSurface, TextColor = primary ? Colors.White : Foreground
        };
        button.Clicked += async (_, _) => await GuardAsync(command);
        return button;
    }

    private View CreateRow()
    {
        var name = new Label { TextColor = Foreground, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.TailTruncation };
        name.SetBinding(Label.TextProperty, nameof(LibraryRow.Label));
        var details = new Label { TextColor = Foreground, FontSize = 11, Opacity = .72 };
        details.SetBinding(Label.TextProperty, nameof(LibraryRow.Detail));
        var text = new VerticalStackLayout { Children = { name, details }, VerticalOptions = LayoutOptions.Center };
        var menu = new Button { Text = "⋯", TextColor = Foreground, BackgroundColor = ControlSurface, CornerRadius = 11 };
        IconHelp(menu, L("خيارات الملف", "File options", "Dateioptionen"));
        menu.Clicked += async (_, _) =>
        {
            if (menu.BindingContext is LibraryRow { IsFolder: false } row)
                await GuardAsync(() => ItemMenuAsync(row));
        };

        var card = new Grid
        {
            Padding = new Thickness(12, 8), Margin = new Thickness(0, 3), BackgroundColor = Surface,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }
        };
        var preview = new Image { WidthRequest = 96, HeightRequest = 58, Aspect = Aspect.AspectFill };
        var previewBox = new Grid { BackgroundColor = ControlSurface, WidthRequest = 96, HeightRequest = 58 };
        previewBox.Add(new Label { Text = "▶", TextColor = Foreground, HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center });
        previewBox.Add(preview);
        var badge = new Label { Text = L("جديد", "New", "Neu"), TextColor = Colors.White,
            BackgroundColor = Blue, Padding = new Thickness(6, 2), FontSize = 11, HorizontalOptions = LayoutOptions.Start };
        text.Children.Add(badge);
        var content = new Grid { ColumnSpacing = 10, ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
        content.Add(previewBox);
        content.Add(text, 1);
        card.BindingContextChanged += async (_, _) =>
        {
            preview.Source = null;
            previewBox.IsVisible = card.BindingContext is LibraryRow { IsFolder: false } media &&
                MobileLibrary.KindOf(media.IsDevice ? media.Label : media.Path) == LibraryKind.Videos;
            badge.IsVisible = false;
            if (previewBox.IsVisible && card.BindingContext is LibraryRow video)
            {
                badge.IsVisible = !Preferences.Get(SeenKey(video.Path), false);
                var thumbnail = await ReadThumbnailAsync(video.Path, video.IsDevice);
                if (ReferenceEquals(card.BindingContext, video)) preview.Source = thumbnail;
            }
        };
        card.Add(content, 0, 0);
        card.Add(menu, 1, 0);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (card.BindingContext is LibraryRow row)
                await GuardAsync(() => ActivateAsync(row));
        };
        content.GestureRecognizers.Add(tap);
        return card;
    }

    private Task ActivateAsync(LibraryRow row)
    {
        if (row.IsFolder)
        {
            _folder = row.Path;
            Render();
        }
        else if (row.IsDevice && MobileLibrary.KindOf(row.Label) == LibraryKind.Files)
            return Launcher.OpenAsync(new Uri(row.Path));
        else if (!row.IsDevice && MobileLibrary.KindOf(row.Path) == LibraryKind.Files)
            return Launcher.OpenAsync(new OpenFileRequest(Path.GetFileName(row.Path), new ReadOnlyFile(row.Path)));
        else
            OpenPlayer(row.Path, row.Label, row.IsDevice);
        return Task.CompletedTask;
    }

    private void Refresh()
    {
        if (_section == Section.Settings) return;
        var query = _query.Text?.Trim() ?? "";
        if (_folder?.StartsWith(DeviceFolderPrefix, StringComparison.Ordinal) == true)
        {
            _listing.ItemsSource = DeviceRows(query, _folder[DeviceFolderPrefix.Length..]).ToArray();
            return;
        }
        IEnumerable<string> paths = _section switch
        {
            Section.Favorites => _library.Favorites(),
            Section.Downloads => Enum.GetValues<LibraryKind>().SelectMany(kind => Directory.EnumerateFiles(_library.Downloads(kind), "*", SearchOption.AllDirectories)),
            _ => Directory.EnumerateFileSystemEntries(_folder ?? _library.Folder(ActiveKind), "*",
                query.Length > 0 ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
        };

#if ANDROID
        if (_section == Section.Downloads) paths = paths.Concat(AndroidPublicDownloads.LegacyFiles());
#endif
        var rows = paths.Where(path => !IsTemporary(path) && !IsEmptyStagingFolder(path) && Path.GetFileName(path).Contains(query, StringComparison.CurrentCultureIgnoreCase) &&
                (_section is not (Section.Videos or Section.Music) || Directory.Exists(path) || MobileLibrary.KindOf(path) == ActiveKind))
            .Select(path =>
            {
                bool folder = Directory.Exists(path);
                string name = (folder ? "▸  " : _library.IsFavorite(path) ? "★  " : "") + Path.GetFileName(path);
                string detail = folder ? L("مجلد", "Folder", "Ordner") : $"{new FileInfo(path).Length / 1048576d:N2} MB";
                return new LibraryRow(path, name, detail, folder);
            });
        if (_section is Section.Music or Section.Videos && _folder is null)
            rows = rows.Concat(DeviceHomeRows(query));
        if (_section == Section.Downloads)
            rows = rows.Concat(ExternalDownloads(query));
        _listing.ItemsSource = rows.OrderByDescending(row => row.IsFolder).ThenBy(row => row.Label).ToArray();
        _listing.EmptyView = new Label
        {
            Text = L("لا توجد ملفات هنا", "No files here", "Keine Dateien vorhanden"),
            TextColor = Foreground, Margin = new Thickness(8, 24)
        };
    }

    private bool IsEmptyStagingFolder(string path) => _section is Section.Music or Section.Videos &&
        path == _library.Downloads(ActiveKind) && !Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Any(file => !IsTemporary(file) && MobileLibrary.KindOf(file) == ActiveKind);

    private static bool IsTemporary(string path) => path.Split(Path.DirectorySeparatorChar)
        .Any(part => part.StartsWith('.') || part.Contains(".mediadesk-part", StringComparison.Ordinal));

    private async Task CreateFolderAsync()
    {
        string? text = await DisplayPromptAsync(L("مجلد جديد", "New folder", "Neuer Ordner"), L("اسم المجلد", "Folder name", "Ordnername"));
        if (string.IsNullOrWhiteSpace(text)) return;
        string name = MobileLibrary.SafeName(text);
#if ANDROID
        var parent = await AndroidFolders.PickAsync();
        if (parent is null) return;
        AndroidFolders.CreateFolder(parent, name);
        ShowStatus(L("تم إنشاء المجلد في الموقع المختار.", "Folder created in the selected location.", "Ordner am ausgewählten Ort erstellt."));
#else
        _folder = Directory.CreateDirectory(Path.Combine(_folder is not null && Directory.Exists(_folder) ? _folder : _library.Folder(ActiveKind), name)).FullName;
        _query.Text = "";
        Render();
#endif
    }

    private Task ItemMenuAsync(LibraryRow row)
    {
#if ANDROID
        if (row.IsDevice)
            return DeviceMenuAsync(row);
#endif
        return FileMenuAsync(row.Path);
    }

    private async Task FileMenuAsync(string path)
    {
        string cancel = L("إلغاء", "Cancel", "Abbrechen");
        string favorite = _library.IsFavorite(path)
            ? L("إزالة من المفضلة", "Remove favorite", "Aus Favoriten entfernen") : L("إضافة للمفضلة", "Add favorite", "Zu Favoriten");
        string rename = L("إعادة التسمية", "Rename", "Umbenennen");
        string copy = L("نسخ", "Copy", "Kopieren");
        string move = L("نقل", "Move", "Verschieben");
        string delete = L("حذف الملف", "Delete file", "Datei löschen");
        string share = L("مشاركة", "Share", "Teilen");
        string choice = await DisplayActionSheetAsync(Path.GetFileName(path), cancel, delete, favorite, rename, copy, move, share);
        if (choice == favorite)
            _library.ToggleFavorite(path);
        else if (choice == delete)
        {
            if (!await DisplayAlertAsync(delete, L("سيُحذف هذا الملف من مكتبة MediaDesk على الجهاز.", "This file will be deleted from the MediaDesk library on this device.",
                "Diese Datei wird aus der MediaDesk-Bibliothek auf dem Gerät gelöscht."), delete, cancel)) return;
            if (_playing == path) StopPlayback();
            _library.DeleteFile(path);
        }
        else if (choice == rename)
        {
            string? text = await DisplayPromptAsync(rename, L("الاسم الجديد", "New name", "Neuer Name"), initialValue: Path.GetFileNameWithoutExtension(path));
            if (string.IsNullOrWhiteSpace(text)) return;
            if (_playing == path) StopPlayback();
            string renamed = Path.Combine(Path.GetDirectoryName(path)!, MobileLibrary.SafeName(text) + Path.GetExtension(path));
            if (renamed != path) _library.MoveFile(path, renamed, copy: false);
        }
        else if (choice == copy || choice == move)
        {
#if ANDROID
            string phone = L("مجلد على الهاتف", "Folder on this device", "Ordner auf dem Gerät");
            string library = L("داخل MediaDesk", "Inside MediaDesk", "In MediaDesk");
            string destinationType = await DisplayActionSheetAsync(choice, cancel, null, phone, library);
            if (destinationType == phone)
            {
                if (choice == move && _playing == path) StopPlayback();
                if (await CopyToDeviceFolderAsync(path, Path.GetFileName(path)) && choice == move)
                    _library.DeleteFile(path);
                Refresh();
                return;
            }
            if (destinationType != library) return;
#endif
            string root = _library.Folder(MobileLibrary.KindOf(path));
            var folders = Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Where(folder => !IsTemporary(folder))
                .Prepend(root).ToDictionary(folder => Path.GetRelativePath(root, folder));
            string target = await DisplayActionSheetAsync(choice, cancel, null, folders.Keys.ToArray());
            if (!folders.TryGetValue(target ?? "", out var folder)) return;
            if (choice == move && Path.GetDirectoryName(path) == folder) return;
            if (choice == move && _playing == path) StopPlayback();
            _library.MoveFile(path, UniqueName(folder, Path.GetFileName(path)), choice == copy);
        }
        else if (choice == share)
            await Share.RequestAsync(new ShareFileRequest(Path.GetFileName(path), new ShareFile(path)));
        Refresh();
    }

    private bool _choosingDownloadFormat;

    private async Task PasteLinkIfEmptyAsync()
    {
        if (!string.IsNullOrWhiteSpace(_link.Text) || !Clipboard.HasText) return;
        var clipboard = (await Clipboard.GetTextAsync())?.Trim();
        if (_link.IsFocused && string.IsNullOrWhiteSpace(_link.Text) && ReadDownloadLink(clipboard) is { } url)
            _link.Text = url.AbsoluteUri;
    }

    private static Uri? ReadDownloadLink(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string text = input.Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var direct) &&
            direct.Scheme is "http" or "https" && !text.Any(char.IsWhiteSpace))
            return direct;

        foreach (System.Text.RegularExpressions.Match match in
            System.Text.RegularExpressions.Regex.Matches(text, """https?://[^\s<>"']+""",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            if (Uri.TryCreate(match.Value.TrimEnd('.', ',', '،', ')', ']', '}'), UriKind.Absolute, out var shared))
                return shared;
        return null;
    }

    private Task StartDownloadAsync() => DownloadFromLinkAsync(_link.Text, resume: false);

    private async Task DownloadFromLinkAsync(string? input, bool resume)
    {
        if (_activeDownload is not null || _choosingDownloadFormat) return;
        if (ReadDownloadLink(input) is not { } url)
        {
            ShowStatus(L("أدخل رابطاً صالحاً", "Enter a valid URL", "Gib einen gültigen Link ein"));
            return;
        }
#if IOS
        var iosDownloads = new IosDownloadService(_media);
#else
        Func<string, string, string, CancellationToken, Task>? merge = null;
#if ANDROID
        if (OperatingSystem.IsAndroidVersionAtLeast(28))
            merge = AndroidVideoMerge.MergeAsync;
#endif
#endif
        MediaDownloadOptions? options = null;
        int previousChoice = _pausedUrl == url.AbsoluteUri ? Preferences.Get("PausedDownloadChoice", 0) : 0;
        int choice = resume ? previousChoice : 0;
        _link.Unfocus();
        if (!resume) _link.Text = "";
        if (YouTubeDownloader.Supports(url) && (!resume || choice == 0))
        {
            _choosingDownloadFormat = true;
            try
            {
                choice = await ChooseYouTubeDownloadAsync();
                if (choice == 0) return;
            }
            finally { _choosingDownloadFormat = false; }
        }
        if (choice != 0)
            options = choice < 0 ? new MediaDownloadOptions(DownloadFormat.M4a) : new(DownloadFormat.Mp4, choice == int.MaxValue ? null : choice);

        if (_pausedUrl != url.AbsoluteUri || previousChoice != choice)
        {
            _pausedUrl = url.AbsoluteUri;
            _pendingDownloadFile = null;
            _downloadFolderForRun = Preferences.Get("DownloadFolder", "");
            Preferences.Set("PausedDownloadUrl", _pausedUrl);
            Preferences.Set("PausedDownloadFolder", _downloadFolderForRun);
            Preferences.Remove("PendingDownloadFile");
        }
        if (choice != 0) Preferences.Set("PausedDownloadChoice", choice);
        else Preferences.Remove("PausedDownloadChoice");

        using var run = new CancellationTokenSource();
        _activeDownload = run;
        UpdateDownloadButtons();
        _progress.IsVisible = true;
        _progress.Progress = 0;
        SetWaitingForDownload(true);
        var progress = new Progress<double>(value =>
        {
            if (_activeDownload != run || run.IsCancellationRequested || !double.IsFinite(value)) return;
            _progress.Progress = Math.Max(_progress.Progress, Math.Clamp(value / 100, 0, 1));
            if (value > 0) SetWaitingForDownload(false);
        });
        ShowStatus(L("جارٍ التنزيل…", "Downloading…", "Download läuft…"));
        bool? canResume = null;
        var transfer = new Progress<DownloadTransfer>(value =>
        {
            if (_activeDownload != run || run.IsCancellationRequested)
                return;

            canResume = value.CanResume;
            if (value.Bytes > 0) SetWaitingForDownload(false);
            if (value.TotalBytes is > 0)
                _progress.Progress = Math.Max(_progress.Progress, Math.Clamp((double)value.Bytes / value.TotalBytes.Value, 0, .99));
            if (value.IsMerging)
                ShowStatus(L("جارٍ دمج الصوت والصورة…", "Combining audio and video…", "Audio und Video werden zusammengeführt…"));
            else
            {
                string downloaded = $"{value.Bytes / 1048576d:N1} MB";
                string size = value.TotalBytes is { } total ? $"{downloaded} / {total / 1048576d:N1} MB" : downloaded;
                ShowStatus($"{L("جارٍ التنزيل", "Downloading", "Download läuft")} · {size}");
            }
        });
        try
        {
            if (_pendingDownloadFile is null || !File.Exists(_pendingDownloadFile))
            {
                string output;
                if (YouTubeDownloader.Supports(url))
                {
                    string youtubeFolder = _library.Downloads(options?.Format == DownloadFormat.M4a ? LibraryKind.Music : LibraryKind.Videos);
#if ANDROID
                    try
                    {
                        output = await new YouTubeDownloader(_media).DownloadAsync(url, youtubeFolder,
                            progress, run.Token, transfer: transfer, allowExternalMerge: false, mobileMerge: merge, options: options);
                    }
                    catch (Exception youtubeError) when (!run.IsCancellationRequested && options?.Format != DownloadFormat.M4a &&
                        youtubeError is not ArgumentException && !(options?.MaxHeight is not null && youtubeError is NotSupportedException))
                    {
                        ShowStatus(L("جارٍ تجربة طريقة تنزيل بديلة…", "Trying an alternative download method…", "Alternative Download-Methode wird versucht…"));
                        string? alternativeFile;
                        try
                        {
                            alternativeFile = await AndroidPlatformEngine.TryDownloadAsync(url, youtubeFolder,
                                progress, transfer, run.Token);
                        }
                        catch (Exception engineError) when (!run.IsCancellationRequested)
                        {
                            throw new IOException($"{youtubeError.Message} | {engineError.Message}", engineError);
                        }
                        if (alternativeFile is null) throw;
                        output = alternativeFile;
                    }
#elif IOS
                    output = await iosDownloads.DownloadYouTubeAsync(url, youtubeFolder, options, progress, transfer, run.Token);
#else
                    output = await new YouTubeDownloader(_media).DownloadAsync(url, youtubeFolder,
                        progress, run.Token, transfer: transfer, allowExternalMerge: false, mobileMerge: merge, options: options);
#endif
                }
                else
                {
                    string name = MobileLibrary.SafeName(Uri.UnescapeDataString(url.Segments.LastOrDefault() ?? ""));
                    string file = UniqueName(_library.Downloads(MobileLibrary.KindOf(name)), name);
#if ANDROID
                    string? knownPlatform = PlatformVideoDownloader.GetPlatform(url);
                    string? engineFile = null;
                    Exception? engineFailure = null;
                    if (knownPlatform is not null and not ("Facebook" or "Instagram"))
                    {
                        try
                        {
                            engineFile = await AndroidPlatformEngine.TryDownloadAsync(url, Path.GetDirectoryName(file)!,
                                progress, transfer, run.Token);
                        }
                        catch (Exception firstEngineError) when (!run.IsCancellationRequested)
                        {
                            engineFailure = firstEngineError;
                        }
                    }

                    if (engineFile is not null)
                        output = engineFile;
                    else
                    {
                        try
                        {
                            output = await _media.DownloadAsync(url, file, progress, run.Token, transfer, useServerFileName: true);
                        }
                        catch (Exception pageError) when (!run.IsCancellationRequested && pageError is not ArgumentException)
                        {
                            if (engineFailure is not null)
                                throw new IOException(engineFailure.Message, engineFailure);
                            string? fallbackFile;
                            try
                            {
                                fallbackFile = await AndroidPlatformEngine.TryDownloadAsync(url, Path.GetDirectoryName(file)!,
                                    progress, transfer, run.Token);
                            }
                            catch (Exception secondEngineError) when (!run.IsCancellationRequested)
                            {
                                throw new IOException(secondEngineError.Message, secondEngineError);
                            }
                            if (fallbackFile is null) throw;
                            output = fallbackFile;
                        }
                    }
#elif IOS
                    output = await iosDownloads.DownloadFileAsync(url, file, progress, transfer, run.Token);
#else
                    output = await _media.DownloadAsync(url, file, progress, run.Token, transfer, useServerFileName: true);
#endif
                    string target = _library.Downloads(MobileLibrary.KindOf(output));
                    if (target != Path.GetDirectoryName(output))
                    {
                        string sorted = UniqueName(target, Path.GetFileName(output));
                        File.Move(output, sorted);
                        output = sorted;
                    }
                }
                _pendingDownloadFile = output;
                Preferences.Set("PendingDownloadFile", output);
            }

            ShowStatus(L("عم ينحفظ الملف…", "Saving the file…", "Datei wird gespeichert…"));
            await PublishDownloadAsync(_pendingDownloadFile, _downloadFolderForRun, run.Token);
            _pendingDownloadFile = null;
            _pausedUrl = null;
            Preferences.Remove("PausedDownloadUrl");
            Preferences.Remove("PausedDownloadFolder");
            Preferences.Remove("PausedDownloadChoice");
            Preferences.Remove("PendingDownloadFile");
            ShowStatus(L("اكتمل التنزيل", "Download complete", "Download abgeschlossen"));
            Refresh();
        }
        catch (Exception error) when (_pendingDownloadFile is not null && error is not OperationCanceledException)
        {
            ShowStatus($"{L("اكتمل نقل البيانات وتعذّر حفظ الملف", "Transfer complete, but saving failed",
                "Übertragung abgeschlossen, Speichern fehlgeschlagen")}. {error.Message}");
        }
        catch (MediaPageNotSupportedException)
        {
            ShowStatus(L("الصفحة ما أظهرت ملف فيديو أو صوت للتنزيل. جرّب الرابط العام للمنشور أو رابط الملف المباشر.",
                "The page did not expose a downloadable video or audio file. Try the public post URL or a direct file link.",
                "Die Seite stellt keine herunterladbare Video- oder Audiodatei bereit. Versuche den öffentlichen Beitragslink oder einen direkten Dateilink."));
        }
        catch (NotSupportedException) when (options is not null)
        {
            Preferences.Remove("PausedDownloadChoice");
            throw;
        }
        catch (OperationCanceledException) when (!run.IsCancellationRequested)
        {
            ShowStatus(L("مصدر الفيديو ما ردّ بوقت التنزيل. جرّب الاستئناف.", "The video source timed out. Try resuming.",
                "Die Videoquelle antwortet nicht. Versuche, den Download fortzusetzen."));
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            ShowStatus(canResume == false
                ? L("التنزيل متوقف. هاد الخادم ما بيدعم المتابعة من مكان التوقف.", "Download paused. This server does not support continuing from the saved position.",
                    "Download pausiert. Dieser Server unterstützt das Fortsetzen ab der gespeicherten Position nicht.")
                : L("التنزيل متوقف. اضغط استئناف للمتابعة.", "Download paused. Tap Resume to continue.", "Download pausiert. Tippe auf Fortsetzen."));
        }
        finally
        {
            _activeDownload = null;
            UpdateDownloadButtons();
            _progress.IsVisible = false;
            SetWaitingForDownload(false);
        }
    }

    private void SetWaitingForDownload(bool waiting)
    {
        _downloadWaiting.IsVisible = waiting;
        _downloadWaiting.IsRunning = waiting;
    }

    private async Task<int> ChooseYouTubeDownloadAsync()
    {
        var choices = new Dictionary<string, int>
        {
            [L("أعلى جودة متاحة · MP4", "Best available quality · MP4", "Beste verfügbare Qualität · MP4")] = int.MaxValue,
            [L("موسيقى فقط · M4A", "Audio only · M4A", "Nur Audio · M4A")] = -1
        };
        foreach (int height in new[] { 2160, 1440, 1080, 720, 480, 360, 240, 144 })
            choices.Add($"MP4 · {height}p", height);
        string? selected = await DisplayActionSheetAsync(
            L("اختار الدقة المطلوبة إذا كانت متاحة", "Choose a resolution if available", "Auflösung wählen, sofern verfügbar"),
            L("إلغاء", "Cancel", "Abbrechen"), null, choices.Keys.ToArray());
        return choices.GetValueOrDefault(selected ?? "");
    }
    private static string UniqueName(string directory, string name)
    {
        string path = Path.Combine(directory, name);
        for (int i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        return path;
    }

    private async Task GuardAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) { ShowStatus(error.Message); }
    }

    private void ShowStatus(string message)
    {
        _status.IsVisible = true;
        _status.Text = message;
    }

    private sealed record LibraryRow(string Path, string Label, string Detail, bool IsFolder, bool IsDevice = false);
}






















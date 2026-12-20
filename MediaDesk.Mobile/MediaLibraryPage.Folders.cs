namespace MediaDesk.Mobile;

internal sealed partial class MediaLibraryPage
{
    private const string DeviceFolderPrefix = "device-folder:";
    private Button? _downloadControl;
    private string? _pausedUrl = Preferences.Get("PausedDownloadUrl", null);
    private string? _pendingDownloadFile = Preferences.Get("PendingDownloadFile", null);
    private string _downloadFolderForRun = Preferences.Get("PausedDownloadFolder", "");
#if ANDROID
    private readonly Dictionary<LibraryKind, AndroidMediaCatalog.Entry[]> _device = [];
    private bool _readingDevice;
    private AndroidMediaCatalog.Entry[] _externalDownloads = [];
#endif

    private string GetFolderTitle(string path) => path.StartsWith(DeviceFolderPrefix, StringComparison.Ordinal)
        ? path[DeviceFolderPrefix.Length..].TrimEnd('/').Split('/').Last()
        : Path.GetFileName(path);

    private async Task LoadDeviceMediaAsync()
    {
#if ANDROID
        if (_readingDevice || _section is not (Section.Videos or Section.Music)) return;
        var kind = ActiveKind;
        if (_device.ContainsKey(kind)) return;
        _readingDevice = true;
        try { _device[kind] = await AndroidMediaCatalog.ReadAsync(kind); }
        finally { _readingDevice = false; }
        Refresh();
#else
        await Task.CompletedTask;
#endif
    }

    private IEnumerable<LibraryRow> DeviceHomeRows(string query)
    {
#if ANDROID
        foreach (var group in GalleryDeviceMedia().GroupBy(file => DeviceFolderKey(file.Folder)))
        {
            string key = DeviceFolderPrefix + group.Key;
            string name = GetFolderTitle(key);
            if (name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                group.Any(file => file.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
                yield return new LibraryRow(key, "▸  " + name, group.Key, true);
        }
#else
        string chosen = Preferences.Get("DownloadFolder", "");
        if (chosen.Length > 0 && Directory.Exists(chosen) && Directory.EnumerateFiles(chosen)
            .Any(file => MobileLibrary.KindOf(file) == ActiveKind && Path.GetFileName(file).Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            yield return new LibraryRow(chosen, "▸  " + Path.GetFileName(chosen), chosen, true);
#endif
    }

    private IEnumerable<LibraryRow> DeviceRows(string query, string folder)
    {
#if ANDROID
        return GalleryDeviceMedia().Where(file => DeviceFolderKey(file.Folder) == folder)
            .Where(file => file.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .DistinctBy(file => file.Name).Select(ToDeviceRow);
#else
        return [];
#endif
    }

#if ANDROID
    private IEnumerable<AndroidMediaCatalog.Entry> GalleryDeviceMedia() =>
        _externalDownloads.Where(file => MobileLibrary.KindOf(file.Name) == ActiveKind)
            .Concat((_device.GetValueOrDefault(ActiveKind) ?? []).Where(file => MobileLibrary.KindOf(file.Name) == ActiveKind));

    private static string DeviceFolderKey(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "Media";
        return folder.Replace("primary:", "", StringComparison.OrdinalIgnoreCase).TrimEnd('/');
    }
#endif

    private IEnumerable<LibraryRow> ExternalDownloads(string query)
    {
#if ANDROID
        return _externalDownloads.Where(file => file.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).Select(ToDeviceRow);
#else
        return [];
#endif
    }

    private void ReloadExternalDownloads()
    {
#if ANDROID
        string folder = Preferences.Get("DownloadFolder", "");
        _externalDownloads = AndroidPublicDownloads.List();
        if (folder.Length == 0) return;
        try
        {
            _externalDownloads = _externalDownloads.Concat(AndroidFolders.List(folder))
                .DistinctBy(file => (file.Name, DeviceFolderKey(file.Folder))).ToArray();
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
#endif
    }

    private void RenderFolderSetting()
    {
        string selected = Preferences.Get("DownloadFolder", "");
#if ANDROID
        string path = selected.Length == 0 ? AndroidPublicDownloads.PathLabel : AndroidFolders.Name(selected);
#else
        string path = selected.Length == 0 ? _library.Downloads(LibraryKind.Files) : selected;
#endif
        _settings.Children.Add(new Label { Text = L("مجلد التنزيل", "Download folder", "Downloadordner"), TextColor = Foreground });
        _settings.Children.Add(new Label { Text = path, TextColor = Foreground, LineBreakMode = LineBreakMode.WordWrap });
        _settings.Children.Add(MakeButton(L("تغيير المسار", "Change folder", "Ordner ändern"), async () =>
        {
#if ANDROID
            string? folder = await AndroidFolders.PickAsync();
#else
            string? folder = await DisplayPromptAsync(L("مجلد التنزيل", "Download folder", "Downloadordner"),
                L("اسم مجلد داخل MediaDesk", "Folder name inside MediaDesk", "Ordnername in MediaDesk"));
            if (!string.IsNullOrWhiteSpace(folder))
                folder = Path.Combine(_library.Downloads(LibraryKind.Files), MobileLibrary.SafeName(folder));
#endif
            if (string.IsNullOrWhiteSpace(folder)) return;
            Preferences.Set("DownloadFolder", folder);
            ReloadExternalDownloads();
            Render();
        }));
        _settings.Children.Add(MakeButton(L("استعادة الافتراضي", "Restore default", "Standard wiederherstellen"), async () =>
        {
            Preferences.Remove("DownloadFolder");
#if ANDROID
            await AndroidPublicDownloads.EnsureFolderAsync();
            ReloadExternalDownloads();
#else
            await Task.CompletedTask;
#endif
            Render();
        }));
    }

    private void UpdateDownloadButtons()
    {
        if (_downloadControl is null) return;
        _downloadControl.IsVisible = _activeDownload is not null || _pausedUrl is not null;
        _downloadControl.Text = _activeDownload is null
            ? L("استئناف", "Resume", "Fortsetzen")
            : L("إيقاف مؤقت", "Pause", "Pausieren");
    }

    private Task ToggleDownloadAsync()
    {
        if (_activeDownload is null) return ResumeDownloadAsync();
        _activeDownload.Cancel();
        return Task.CompletedTask;
    }

    private Task ResumeDownloadAsync() => _pausedUrl is null ? Task.CompletedTask : DownloadFromLinkAsync(_pausedUrl, resume: true);

    private async Task PublishDownloadAsync(string path, string folder, CancellationToken token)
    {
#if ANDROID
        if (folder.Length == 0)
            await AndroidPublicDownloads.PublishAsync(path, token);
        else
        {
            await using var input = File.OpenRead(path);
            await AndroidFolders.CopyAsync(folder, Path.GetFileName(path), input, token);
        }
        if (File.Exists(path)) File.Delete(path);
        ReloadExternalDownloads();
#else
        if (folder.Length == 0) return;
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(folder);
        File.Move(path, UniqueName(folder, Path.GetFileName(path)));
        await Task.CompletedTask;
#endif
    }

#if ANDROID
    private static LibraryRow ToDeviceRow(AndroidMediaCatalog.Entry file) =>
        new(file.Uri, file.Name, $"{file.Bytes / 1048576d:N2} MB", false, true);

    private async Task<bool> CopyToDeviceFolderAsync(string path, string name, bool uri = false)
    {
        if (await AndroidFolders.PickAsync() is not { } target) return false;
        await using var source = uri ? AndroidMediaCatalog.Open(path) : File.OpenRead(path);
        await AndroidFolders.CopyAsync(target, name, source);
        return true;
    }

    private async Task DeviceMenuAsync(LibraryRow row)
    {
        string cancel = L("إلغاء", "Cancel", "Abbrechen");
        string delete = L("حذف الملف", "Delete file", "Datei löschen");
        string rename = L("إعادة التسمية", "Rename", "Umbenennen");
        string copy = L("نسخ إلى مجلد…", "Copy to folder…", "In Ordner kopieren…");
        string move = L("نقل إلى مجلد…", "Move to folder…", "In Ordner verschieben…");
        string choice = await DisplayActionSheetAsync(row.Label, cancel, delete, rename, copy, move);
        bool document = AndroidFolders.IsDocument(row.Path);

        async Task<bool> RemoveAsync() => document
            ? AndroidFolders.Delete(row.Path) : await AndroidMediaCatalog.DeleteAsync(row.Path);

        if (choice == copy || choice == move)
        {
            if (!await CopyToDeviceFolderAsync(row.Path, row.Label, uri: true)) return;
            if (choice == move)
            {
                if (_playing == row.Path) StopPlayback();
                if (!await RemoveAsync())
                    ShowStatus(L("تم النسخ وبقي الأصل.", "Copied; the original was kept.", "Kopiert; das Original wurde behalten."));
            }
        }
        else if (choice == delete)
        {
            if (!await DisplayAlertAsync(delete, L("سيُحذف الملف الأصلي من الجهاز.", "The original will be deleted from the device.",
                "Das Original wird vom Gerät gelöscht."), delete, cancel)) return;
            if (_playing == row.Path) StopPlayback();
            await RemoveAsync();
        }
        else if (choice == rename)
        {
            string? name = await DisplayPromptAsync(rename, L("الاسم الجديد", "New name", "Neuer Name"),
                initialValue: Path.GetFileNameWithoutExtension(row.Label));
            if (string.IsNullOrWhiteSpace(name)) return;
            name = MobileLibrary.SafeName(name) + Path.GetExtension(row.Label);
            if (document) AndroidFolders.Rename(row.Path, name);
            else await AndroidMediaCatalog.RenameAsync(row.Path, name);
        }
        else return;

        if (_section is Section.Videos or Section.Music)
            _device[ActiveKind] = await AndroidMediaCatalog.ReadAsync(ActiveKind);
        ReloadExternalDownloads();
        Refresh();
    }
#endif
}





namespace MediaDesk.Mobile;

internal sealed partial class MediaLibraryPage
{
    private async Task ImportIosFilesAsync()
    {
        foreach (var file in (await FilePicker.Default.PickMultipleAsync()) ?? [])
            await ImportIosMediaAsync(file);
        Refresh();
    }

    private async Task ImportIosVideoAsync()
    {
        foreach (var file in (await MediaPicker.Default.PickVideosAsync()) ?? [])
            await ImportIosMediaAsync(file);
        Refresh();
    }

    private async Task ImportIosMediaAsync(FileResult file)
    {
        string name = MobileLibrary.SafeName(file.FileName);
        var kind = MobileLibrary.KindOf(name);
        string folder = kind == ActiveKind && _folder is not null && Directory.Exists(_folder)
            ? _folder : _library.Folder(kind);
        string output = UniqueName(folder, name);
        string part = output + ".mediadesk-part";
        try
        {
            await using (var input = await file.OpenReadAsync())
            await using (var target = File.Create(part))
                await input.CopyToAsync(target);
            File.Move(part, output);
        }
        finally { File.Delete(part); }
    }
}


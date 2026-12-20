using Android.App;
using Android.Content;
using Android.Provider;
using AndroidUri = Android.Net.Uri;

namespace MediaDesk.Mobile;

internal static class AndroidMediaCatalog
{
    internal sealed record Entry(string Uri, string Name, long Bytes, string? Folder);

    public static async Task<Entry[]> ReadAsync(LibraryKind kind)
    {
        var permission = kind == LibraryKind.Music
            ? await Permissions.RequestAsync<AudioPermission>()
            : await Permissions.RequestAsync<VideoPermission>();
        if (permission != PermissionStatus.Granted)
            return [];

        var collection = kind == LibraryKind.Music ? MediaStore.Audio.Media.ExternalContentUri : MediaStore.Video.Media.ExternalContentUri;
        if (collection is null) return [];
        return await Task.Run(() =>
        {
            var files = new List<Entry>();
            var resolver = global::Android.App.Application.Context.ContentResolver!;
            bool hasFolder = OperatingSystem.IsAndroidVersionAtLeast(29);
            string[] columns = hasFolder ? ["_id", "_display_name", "_size", "relative_path"] : ["_id", "_display_name", "_size", "_data"];
            using var cursor = resolver.Query(collection, columns, null, null, "_display_name");
            while (cursor?.MoveToNext() == true)
            {
                var item = ContentUris.WithAppendedId(collection, cursor.GetLong(0));
                if (item is not null)
                    files.Add(new Entry(item.ToString()!, cursor.GetString(1) ?? "Media", cursor.GetLong(2), hasFolder ? cursor.GetString(3) : Path.GetDirectoryName(cursor.GetString(3))));
            }
            return files.ToArray();
        });
    }

    public static Stream Open(string uri) => global::Android.App.Application.Context.ContentResolver!
        .OpenInputStream(AndroidUri.Parse(uri)!) ?? throw new IOException("Cannot read the selected device file.");

    public static async Task<bool> DeleteAsync(string uri)
    {
        var item = AndroidUri.Parse(uri)!;
        var activity = Platform.CurrentActivity as MainActivity ?? throw new InvalidOperationException("The Android activity is unavailable.");
        var resolver = activity.ContentResolver!;
        try { return resolver.Delete(item, null, null) > 0; }
        catch (Java.Lang.SecurityException) when (OperatingSystem.IsAndroidVersionAtLeast(30)) { }
        var prompt = MediaStore.CreateDeleteRequest(resolver, new[] { item });
        return await activity.RequestMediaChangeAsync(prompt);
    }

    public static async Task<bool> RenameAsync(string uri, string name)
    {
        var item = AndroidUri.Parse(uri)!;
        var activity = Platform.CurrentActivity as MainActivity ?? throw new InvalidOperationException("The Android activity is unavailable.");
        var resolver = activity.ContentResolver!;
        using var values = new ContentValues();
        values.Put("_display_name", name);
        try { return resolver.Update(item, values, null, null) > 0; }
        catch (Java.Lang.SecurityException) when (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var prompt = MediaStore.CreateWriteRequest(resolver, new[] { item });
            if (!await activity.RequestMediaChangeAsync(prompt))
                return false;
        }
        return resolver.Update(item, values, null, null) > 0;
    }

    public sealed class AudioPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            [(OperatingSystem.IsAndroidVersionAtLeast(33) ? "android.permission.READ_MEDIA_AUDIO" : "android.permission.READ_EXTERNAL_STORAGE", true)];
    }

    public sealed class VideoPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            [(OperatingSystem.IsAndroidVersionAtLeast(33) ? "android.permission.READ_MEDIA_VIDEO" : "android.permission.READ_EXTERNAL_STORAGE", true)];
    }
}


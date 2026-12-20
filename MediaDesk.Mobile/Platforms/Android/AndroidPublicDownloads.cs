using Android.Content;
using Android.Media;
using Android.Provider;
using Android.Webkit;
using AndroidUri = Android.Net.Uri;

namespace MediaDesk.Mobile;

internal static class AndroidPublicDownloads
{
    internal const string PathLabel = "Download/MediaDesk";
    private const string RelativePath = PathLabel + "/";
    private static ContentResolver Resolver => global::Android.App.Application.Context.ContentResolver!;
    private static string LegacyPath => Path.Combine(global::Android.OS.Environment
        .GetExternalStoragePublicDirectory(global::Android.OS.Environment.DirectoryDownloads)!.AbsolutePath, "MediaDesk");

    internal static async Task EnsureFolderAsync()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            if (Preferences.Get("CreatedPublicDownloadFolder", false)) return;
            var marker = Insert("mediadesk-folder-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using var output = Resolver.OpenOutputStream(marker, "w")
                    ?? throw new IOException("Cannot initialize the MediaDesk folder.");
            }
            finally { Resolver.Delete(marker, null, null); }
            Preferences.Set("CreatedPublicDownloadFolder", true);
        }
        else if (await Permissions.RequestAsync<LegacyWritePermission>() == PermissionStatus.Granted)
            Directory.CreateDirectory(LegacyPath);
    }

    internal static AndroidMediaCatalog.Entry[] List()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29)) return [];
        var collection = MediaStore.Downloads.ExternalContentUri!;
        using var rows = Resolver.Query(collection, ["_id", "_display_name", "_size"],
            "relative_path = ? AND is_pending = 0", [RelativePath], null);
        var files = new List<AndroidMediaCatalog.Entry>();
        while (rows?.MoveToNext() == true)
        {
            var uri = ContentUris.WithAppendedId(collection, rows.GetLong(0));
            files.Add(new AndroidMediaCatalog.Entry(uri.ToString()!, rows.GetString(1) ?? "Media", rows.GetLong(2), RelativePath));
        }
        return files.ToArray();
    }

    internal static IEnumerable<string> LegacyFiles() =>
        !OperatingSystem.IsAndroidVersionAtLeast(29) && Directory.Exists(LegacyPath)
            ? Directory.EnumerateFiles(LegacyPath) : [];

    internal static async Task PublishAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string name = Path.GetFileName(path);
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            if (await Permissions.RequestAsync<LegacyWritePermission>() != PermissionStatus.Granted)
                throw new IOException("Allow storage access to save files in Download/MediaDesk.");
            Directory.CreateDirectory(LegacyPath);
            string target = Path.Combine(LegacyPath, name);
            for (int n = 1; File.Exists(target); n++)
                target = Path.Combine(LegacyPath, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
            File.Move(path, target);
            MediaScannerConnection.ScanFile(global::Android.App.Application.Context, [target], null, null);
            return;
        }

        var item = Insert(name);
        try
        {
            await using (var input = File.OpenRead(path))
            await using (var target = Resolver.OpenOutputStream(item, "w")
                ?? throw new IOException("Cannot open the public download file."))
                await input.CopyToAsync(target, token);
            token.ThrowIfCancellationRequested();
            using var ready = new ContentValues();
            ready.Put("is_pending", 0);
            if (Resolver.Update(item, ready, null, null) != 1)
                throw new IOException("Cannot publish the download.");
        }
        catch
        {
            Resolver.Delete(item, null, null);
            throw;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android29.0")]
    private static AndroidUri Insert(string name)
    {
        using var values = new ContentValues();
        values.Put("_display_name", name);
        values.Put("mime_type", MimeTypeMap.Singleton?.GetMimeTypeFromExtension(Path.GetExtension(name).TrimStart('.').ToLowerInvariant())
            ?? "application/octet-stream");
        values.Put("relative_path", RelativePath);
        values.Put("is_pending", 1);
        return Resolver.Insert(MediaStore.Downloads.ExternalContentUri!, values)
            ?? throw new IOException("Cannot create the public download file.");
    }

    public sealed class LegacyWritePermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            [("android.permission.WRITE_EXTERNAL_STORAGE", true)];
    }
}

using Android.Provider;
using Android.Webkit;
using AndroidUri = Android.Net.Uri;

namespace MediaDesk.Mobile;

internal static class AndroidFolders
{
    internal static Task<string?> PickAsync() =>
        ((MainActivity)Platform.CurrentActivity!).PickDocumentAsync(folder: true);

    private static Android.Content.ContentResolver Resolver =>
        global::Android.App.Application.Context.ContentResolver!;

    internal static async Task<AndroidMediaCatalog.Entry?> PickFileAsync()
    {
        if (await ((MainActivity)Platform.CurrentActivity!).PickDocumentAsync(folder: false) is not { } address)
            return null;
        using var rows = Resolver.Query(AndroidUri.Parse(address)!, ["_display_name", "_size"], null, null, null);
        return rows?.MoveToFirst() == true
            ? new AndroidMediaCatalog.Entry(address, rows.GetString(0) ?? "file", rows.GetLong(1), null)
            : null;
    }

    internal static string Name(string folder) =>
        DocumentsContract.GetTreeDocumentId(AndroidUri.Parse(folder)!) ?? folder;

    internal static AndroidMediaCatalog.Entry[] List(string folder)
    {
        var tree = AndroidUri.Parse(folder)!;
        var children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, DocumentsContract.GetTreeDocumentId(tree))!;
        var files = new List<AndroidMediaCatalog.Entry>();
        using var rows = Resolver.Query(children, ["document_id", "_display_name", "_size", "mime_type"], null, null, null);
        while (rows?.MoveToNext() == true)
        {
            if (rows.GetString(3) == "vnd.android.document/directory") continue;
            var uri = DocumentsContract.BuildDocumentUriUsingTree(tree, rows.GetString(0))!;
            files.Add(new AndroidMediaCatalog.Entry(uri.ToString()!, rows.GetString(1) ?? "Media", rows.GetLong(2), Name(folder)));
        }
        return files.ToArray();
    }

    internal static void CreateFolder(string folder, string name)
    {
        var tree = AndroidUri.Parse(folder)!;
        var parent = DocumentsContract.BuildDocumentUriUsingTree(tree, DocumentsContract.GetTreeDocumentId(tree))!;
        if (DocumentsContract.CreateDocument(Resolver, parent, "vnd.android.document/directory", name) is null)
            throw new IOException("Cannot create the folder in the selected location.");
    }

    internal static async Task CopyAsync(string folder, string name, Stream input, CancellationToken token = default)
    {
        var tree = AndroidUri.Parse(folder)!;
        var parent = DocumentsContract.BuildDocumentUriUsingTree(tree, DocumentsContract.GetTreeDocumentId(tree))!;
        var extension = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        string mime = MimeTypeMap.Singleton?.GetMimeTypeFromExtension(extension) ?? "application/octet-stream";
        var file = DocumentsContract.CreateDocument(Resolver, parent, mime, name)
            ?? throw new IOException("Cannot create the file in the chosen folder.");
        try
        {
            await using var target = Resolver.OpenOutputStream(file, "w") ?? throw new IOException("Cannot write to the chosen folder.");
            await input.CopyToAsync(target, token);
        }
        catch
        {
            try { DocumentsContract.DeleteDocument(Resolver, file); }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
            throw;
        }
    }

    internal static bool IsDocument(string uri) =>
        DocumentsContract.IsDocumentUri(global::Android.App.Application.Context, AndroidUri.Parse(uri));

    internal static bool Delete(string uri) => DocumentsContract.DeleteDocument(Resolver, AndroidUri.Parse(uri)!);
    internal static bool Rename(string uri, string name) =>
        DocumentsContract.RenameDocument(Resolver, AndroidUri.Parse(uri)!, name) is not null;
}


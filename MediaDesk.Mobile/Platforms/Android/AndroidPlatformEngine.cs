using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaDesk.Core;

namespace MediaDesk.Mobile;

internal static class AndroidPlatformEngine
{
    private const string Bridge = "com.mediadesk.engine.MediaDeskEngine";

    internal static async Task<string?> TryDownloadAsync(Uri link, string destination,
        IProgress<double> progress, IProgress<DownloadTransfer> transfer, CancellationToken token)
    {
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture !=
            System.Runtime.InteropServices.Architecture.Arm64)
            return null;
        Java.Lang.Class engine;
        try { engine = global::Android.App.Application.Context.ClassLoader!.LoadClass(Bridge)!; }
        catch (Java.Lang.ClassNotFoundException) { return null; }
        using (engine)
        {
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(link.AbsoluteUri)))[..24];
            string folder = Directory.CreateDirectory(Path.Combine(destination, ".mediadesk-partial", "android-" + key)).FullName;
            using var downloadLock = File.Open(Path.Combine(folder, "download.lock"), FileMode.OpenOrCreate,
                FileAccess.Write, FileShare.None);
            string cancelPath = Path.Combine(folder, "cancel");
            string progressPath = Path.Combine(folder, "progress.json");
            File.Delete(cancelPath);
            File.Delete(progressPath);
            token.ThrowIfCancellationRequested();

            var execution = Task.Run(() => Download(engine, link, folder));
            bool notifiedCancellation = false;
            while (await Task.WhenAny(execution, Task.Delay(350)) != execution)
            {
                if (token.IsCancellationRequested)
                {
                    if (!notifiedCancellation)
                    {
                        File.WriteAllText(cancelPath, "");
                        notifiedCancellation = true;
                    }
                    continue;
                }
                ReportProgress(progressPath, progress, transfer);
            }

            string result = await execution;
            token.ThrowIfCancellationRequested();
            using var json = JsonDocument.Parse(result);
            if (json.RootElement.TryGetProperty("error", out var error))
                throw new IOException(error.GetString() ?? "The platform downloader failed.");
            string name = json.RootElement.GetProperty("filename").GetString() ?? "";
            string source = Path.Combine(folder, name);
            if (name.Length == 0 || name != Path.GetFileName(name) || !File.Exists(source) || new FileInfo(source).Length == 0)
                throw new InvalidDataException("The platform downloader returned no valid file.");

            string target = Path.Combine(destination, name);
            for (int copy = 2; File.Exists(target); copy++)
                target = Path.Combine(destination, $"{Path.GetFileNameWithoutExtension(name)} ({copy}){Path.GetExtension(name)}");
            File.Move(source, target);
            progress.Report(100);
            return target;
        }
    }

    private static string Download(Java.Lang.Class engine, Uri link, string folder)
    {
        using var contextType = Java.Lang.Class.FromType(typeof(global::Android.Content.Context));
        using var stringType = Java.Lang.Class.FromType(typeof(Java.Lang.String));
        using var method = engine.GetMethod("download", contextType, stringType);
        using var argument = new Java.Lang.String(JsonSerializer.Serialize(new
        {
            url = link.AbsoluteUri,
            directory = folder
        }));
        using var result = method.Invoke(null, global::Android.App.Application.Context, argument);
        return result?.ToString() ?? throw new IOException("The platform downloader returned no result.");
    }

    private static void ReportProgress(string path, IProgress<double> progress, IProgress<DownloadTransfer> transfer)
    {
        if (!File.Exists(path)) return;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var snapshot = JsonDocument.Parse(stream);
            long downloaded = snapshot.RootElement.GetProperty("downloaded").GetInt64();
            var totalValue = snapshot.RootElement.GetProperty("total");
            long? total = totalValue.ValueKind == JsonValueKind.Number ? totalValue.GetInt64() : null;
            transfer.Report(new DownloadTransfer(downloaded, total, true));
            if (total is > 0) progress.Report(Math.Min(99, 100d * downloaded / total.Value));
        }
        catch (IOException) { }
        catch (JsonException) { }
    }
}

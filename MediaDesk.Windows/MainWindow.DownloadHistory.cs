using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace MediaDesk.Windows;

public partial class MainWindow
{
    private static readonly string DefaultDownloadHistoryFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MediaDesk", "downloads.json");
    private readonly string _downloadHistoryFile;
    private readonly Dictionary<string, SavedDownload> _history = new(StringComparer.OrdinalIgnoreCase);
    private sealed record SavedDownload(string Path, string Link, string? Platform, DateTime Added);

    private void InitializeDownloadHistory(bool importExisting)
    {
        bool needsImport = !File.Exists(_downloadHistoryFile);
        try
        {
            if (!needsImport)
            {
                var entries = JsonSerializer.Deserialize<SavedDownload[]>(File.ReadAllText(_downloadHistoryFile));
                foreach (var entry in entries ?? [])
                    if (entry?.Path is { } path && Path.IsPathFullyQualified(path))
                        _history[path] = entry;
            }
            else if (importExisting)
            {
                string folder = DefaultDownloadFolder();
                if (Directory.Exists(folder))
                {
                    foreach (string file in Directory.EnumerateFiles(folder).Where(IsFinishedFile))
                    {
                        var info = new FileInfo(file);
                        _history[file] = new SavedDownload(file, new Uri(file).AbsoluteUri, null, info.LastWriteTime);
                    }

                    SaveDownloadHistory();
                }
            }
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(error);
        }

        RefreshDownloadHistory();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => RefreshDownloadHistory();
        Closed += (_, _) => timer.Stop();
        timer.Start();
    }

    private static bool IsFinishedFile(string path)
    {
        var name = Path.GetFileName(path);
        return !name.StartsWith('.') && !name.Contains(".mediadesk-part", StringComparison.OrdinalIgnoreCase);
    }

    private void RememberDownload(DownloadJob job, string path)
    {
        _history[path] = new SavedDownload(path, job.Link.AbsoluteUri, job.IsPlatform ? job.Source : null, job.Added);
        if (!SaveDownloadHistory())
            job.Error = Local("تم التنزيل، لكن تعذّر حفظ سجل التنزيل.", "Downloaded, but download history could not be saved.",
                "Heruntergeladen, aber der Downloadverlauf konnte nicht gespeichert werden.");
    }

    private bool SaveDownloadHistory()
    {
        string temporary = _downloadHistoryFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_downloadHistoryFile)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(_history.Values));
            File.Move(temporary, _downloadHistoryFile, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(error);
            return false;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Debug.WriteLine(error); }
        }
    }

    private void RefreshDownloadHistory()
    {
        var completed = _jobs.Where(job => job.State == JobState.Completed && job.OutputPath is not null).ToArray();
        foreach (var job in completed)
        {
            if (!File.Exists(job.OutputPath))
                _jobs.Remove(job);
        }

        bool changed = false;
        var visible = new HashSet<string>(_jobs.Where(job => job.State == JobState.Completed && job.OutputPath is not null)
            .Select(job => job.OutputPath!), StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _history.Values.OrderBy(entry => entry.Added).ToArray())
        {
            if (visible.Contains(entry.Path))
                continue;
            try
            {
                var file = new FileInfo(entry.Path);
                if (!file.Exists)
                {
                    if (Directory.Exists(file.DirectoryName))
                        changed |= _history.Remove(entry.Path);
                    continue;
                }

                Uri link = Uri.TryCreate(entry.Link, UriKind.Absolute, out var savedLink) ? savedLink : new Uri(file.FullName);
                var job = new DownloadJob(link, file.DirectoryName!, file.Name, entry.Platform)
                {
                    Added = entry.Added,
                    OutputPath = file.FullName
                };
                job.SetProgress(100);
                job.UpdateTransfer(new MediaDesk.Core.DownloadTransfer(file.Length, file.Length, false));
                UpdateState(job, JobState.Completed);
                _jobs.Add(job);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Debug.WriteLine(error);
            }
        }
        if (changed)
            SaveDownloadHistory();
        UpdateQueueButtons();
    }
}

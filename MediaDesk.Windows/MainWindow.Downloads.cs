using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using MediaDesk.Core;
using Microsoft.Win32;

namespace MediaDesk.Windows;

public partial class MainWindow
{
    private readonly ObservableCollection<DownloadJob> _jobs = [];

    private ICollectionView? _downloadView;
    private CancellationTokenSource? _downloadRun;
    private DispatcherTimer? _schedule;
    private DownloadJob? SelectedJob => Downloads.SelectedItem as DownloadJob;

    private void InitializeQueue()
    {
        _downloadView = CollectionViewSource.GetDefaultView(_jobs);
        _downloadView.Filter = item => item is DownloadJob job && Filters.SelectedIndex switch
        {
            1 => job.State != JobState.Completed,
            2 => job.State == JobState.Completed,
            3 => job.IsPlatform || Path.GetExtension(job.Name).ToLowerInvariant() is
                ".mp4" or ".webm" or ".mkv" or ".mov" or ".avi",
            4 => Path.GetExtension(job.Name).ToLowerInvariant() is ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".xz",
            5 => Path.GetExtension(job.Name).ToLowerInvariant() is ".pdf" or ".doc" or ".docx" or ".xlsx" or ".pptx" or ".txt" or ".csv" or ".odt",
            6 => Path.GetExtension(job.Name).ToLowerInvariant() is ".exe" or ".msi" or ".msix" or ".iso" or ".dmg" or ".apk",
            _ => true
        };
        Downloads.ItemsSource = _downloadView;
    }

    private void ApplyQueueLanguage()
    {
        Heading.Text = Local("التنزيلات", "Downloads", "Downloads");
        LinkLabel.Content = Local("رابط فيديو أو ملف", "Video or file URL", "Video- oder Dateilink");
        Link.ToolTip = LinkLabel.Content;
        LanguageLabel.Content = Local("اللغة", "Language", "Sprache");
        SizeColumn.Header = Local("الحجم", "Size", "Größe");
        DownloadFolderLabel.Content = Local("مجلد التنزيلات", "Download folder", "Downloadordner");
        DownloadFolderBrowse.Content = Local("تغيير المجلد", "Change folder", "Ordner ändern");
        DownloadButton.Content = Local("إضافة رابط", "Add URL", "URL hinzufügen");
        StartButton.Content = Local("تشغيل", "Start", "Starten");
        StartQueue.Content = Local("تشغيل الطابور", "Run queue", "Warteschlange starten");
        StopButton.Content = Local("إيقاف", "Stop", "Stoppen");
        RemoveButton.Content = Local("إزالة", "Remove", "Entfernen");
        ClearButton.Content = Local("تحديث الملفات", "Refresh files", "Dateien aktualisieren");
        OpenButton.Content = Local("فتح المجلد", "Open folder", "Ordner öffnen");
        ScheduleButton.Content = Local("جدولة", "Schedule", "Planen");
        SettingsButton.Content = SettingsHeading.Text = Local("الإعدادات", "Settings", "Einstellungen");
        ConvertHeading.Text = Local("تحويل ملفات الوسائط", "Convert media", "Medien konvertieren");
        NameColumn.Header = Local("اسم الملف", "File name", "Dateiname");
        StatusColumn.Header = Local("الحالة", "Status", "Status");
        ProgressColumn.Header = Local("التقدّم", "Progress", "Fortschritt");
        TypeColumn.Header = Local("المصدر", "Source", "Quelle");
        TimeColumn.Header = Local("تاريخ الإضافة", "Added", "Hinzugefügt");
        var selected = Math.Max(0, Filters.SelectedIndex);
        Filters.ItemsSource = new[]
        {
            Local("كل التنزيلات", "All downloads", "Alle Downloads"),
            Local("غير المكتملة", "Unfinished", "Offene Downloads"),
            Local("المكتملة", "Completed", "Abgeschlossen"),
            Local("الفيديو", "Videos", "Videos"),
            Local("أرشيفات", "Archives", "Archive"),
            Local("مستندات", "Documents", "Dokumente"),
            Local("ملفات تثبيت", "Installers", "Installationsdateien")
        };
        Filters.SelectedIndex = selected;
        foreach (var job in _jobs)
            UpdateState(job, job.State);
    }

    private async void Download(object sender, RoutedEventArgs e)
    {
        if (!Uri.TryCreate(Link.Text.Trim(), UriKind.Absolute, out var link) || link.Scheme is not ("http" or "https"))
        {
            Status.Text = Local("أدخل رابط HTTP أو HTTPS صالح.", "Enter a valid HTTP or HTTPS URL.", "Gültige HTTP- oder HTTPS-URL eingeben.");
            return;
        }

        string? platform = YouTubeDownloader.Supports(link) ? "YouTube" : PlatformVideoDownloader.GetPlatform(link);
        var options = ChooseDownloadOptions(platform);
        if (options is null)
            return;

        var folder = DownloadFolderBox.Text;
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status.Text = Local("تعذّر فتح مجلد التنزيلات. غيّره من الإعدادات.", "Cannot use the download folder. Change it in Settings.",
                "Downloadordner nicht verfügbar. Bitte in den Einstellungen ändern.");
            return;
        }

        string name = Uri.UnescapeDataString(link.Segments.LastOrDefault()?.Trim('/') ?? "");
        name = string.Join("_", name.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        if (name.Length == 0)
            name = "download";

        string destination = platform is not null ? folder : Path.Combine(folder, name);
        if (platform is not null)
            name = $"{platform} · {link.PathAndQuery}";

        var job = new DownloadJob(link, destination, name, platform) { Options = options };
        UpdateState(job, JobState.Queued);
        _jobs.Add(job);
        Filters.SelectedIndex = 0;
        Downloads.SelectedItem = job;
        Link.Clear();
        Status.Text = Local("تمت الإضافة إلى الطابور.", "Added to the queue.", "Zur Warteschlange hinzugefügt.");
        UpdateQueueButtons();
        await DownloadJobsAsync([]);
    }

    private async void StartSelected(object sender, RoutedEventArgs e)
    {
        if (SelectedJob is { State: JobState.Stopped or JobState.Failed } job)
            await DownloadJobsAsync([job]);
    }

    private async void RunQueue(object sender, RoutedEventArgs e) =>
        await DownloadJobsAsync(_jobs.Where(job => job.State != JobState.Completed).ToArray());

    private async Task DownloadJobsAsync(DownloadJob[] jobs)
    {
        if (_downloadRun is not null || _operation is not null || (jobs.Length == 0 && !_jobs.Any(job => job.State == JobState.Queued)))
            return;

        using var run = new CancellationTokenSource();
        _downloadRun = run;
        UpdateQueueButtons();
        try
        {
            foreach (var job in jobs)
            {
                if (run.IsCancellationRequested)
                    break;
                await DownloadJobAsync(job, run.Token);
            }
            while (!run.IsCancellationRequested && _jobs.FirstOrDefault(job => job.State == JobState.Queued) is { } next)
            {
                await DownloadJobAsync(next, run.Token);
            }
        }
        finally
        {
            Progress.IsIndeterminate = false;
            _downloadRun = null;
            UpdateQueueButtons();
        }
        if (run.IsCancellationRequested && _jobs.Any(job => job.State == JobState.Queued))
            await DownloadJobsAsync([]);
    }

    private async Task DownloadJobAsync(DownloadJob job, CancellationToken token)
    {
        UpdateState(job, JobState.Running);
        job.Error = null;
        job.SetProgress(double.NaN);
        job.BeginTransfer();
        ShowDownloadWindow(job);
        Progress.IsIndeterminate = true;
        Status.Text = job.Name;
        ShowJobDetails();
        bool reporting = true;
        var progress = new Progress<double>(value =>
        {
            if (!reporting)
                return;
            job.SetProgress(value);
            Progress.IsIndeterminate = double.IsNaN(value);
            if (!Progress.IsIndeterminate)
                Progress.Value = value;
        });

        var transfer = new Progress<DownloadTransfer>(value =>
        {
            if (!reporting)
                return;
            job.UpdateTransfer(value);
            if (value.IsMerging)
            {
                job.Status = Local("جارٍ دمج الصوت والصورة", "Combining audio and video", "Audio und Video werden zusammengeführt");
                Status.Text = job.Status;
                Progress.IsIndeterminate = true;
            }
        });

        try
        {
            string output;
            if (job.Options is { Format: not DownloadFormat.Original } options)
            {
                string folder = job.IsPlatform ? job.Destination : Path.GetDirectoryName(job.Destination)!;
                output = await DownloadPlatformAsync(job.Link, folder, progress, transfer, token, options);
            }
            else if (job.IsYouTube)
            {
                output = await new YouTubeDownloader(_media).DownloadAsync(job.Link, job.Destination, progress, token,
                    ResolveTool(Engine.Text, "ffmpeg"), transfer, ResolveTool("", "yt-dlp"), ResolveTool("", "node"));
            }
            else if (job.IsPlatform)
            {
                output = await DownloadPlatformAsync(job.Link, job.Destination, progress, transfer, token);
            }
            else
            {
                output = job.Destination;
                try
                {
                    output = await _media.DownloadAsync(job.Link, output, progress, token, transfer, useServerFileName: true);
                }
                catch (MediaPageNotSupportedException)
                {
                    output = await DownloadPlatformAsync(job.Link, Path.GetDirectoryName(output)!, progress, transfer, token);
                }
            }

            job.OutputPath = output;
            job.Name = Path.GetFileName(output);
            var file = new FileInfo(output);

            job.UpdateTransfer(new DownloadTransfer(file.Length, file.Length, false));
            job.SetProgress(100);
            Progress.Value = 100;
            UpdateState(job, JobState.Completed);
            RememberDownload(job, output);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            UpdateState(job, JobState.Stopped);
        }
        catch (Exception ex)
        {
            job.Error = ex.Message;
            UpdateState(job, JobState.Failed);
        }
        finally
        {
            reporting = false;
            Progress.IsIndeterminate = false;
            Status.Text = job.Status;
            _downloadView?.Refresh();
            ShowJobDetails();
        }
    }

    private Task<string> DownloadPlatformAsync(Uri link, string directory, IProgress<double> progress,
        IProgress<DownloadTransfer> transfer, CancellationToken token, MediaDownloadOptions? options = null) =>
        new PlatformVideoDownloader().DownloadAsync(link, directory,
            ResolveTool("", "yt-dlp"), ResolveTool(Engine.Text, "ffmpeg"), progress, transfer, token, ResolveTool("", "node"), options);

    private void UpdateState(DownloadJob job, JobState state)
    {
        job.State = state;
        job.Status = state switch
        {
            JobState.Queued => Local("بالطابور", "Queued", "In Warteschlange"),
            JobState.Running => Local("جارٍ التنزيل", "Downloading", "Wird heruntergeladen"),
            JobState.Stopped => Local("متوقف", "Stopped", "Gestoppt"),
            JobState.Completed => Local("مكتمل", "Completed", "Abgeschlossen"),
            _ => Local("تعذّر التنزيل", "Failed", "Fehlgeschlagen")
        };
    }

    private static string ResolveTool(string value, string name)
    {
        value = value.Trim();
        if (value.Length > 0 && value != name)
            return Path.GetFullPath(value);

        var bundled = Path.Combine(AppContext.BaseDirectory, name + ".exe");
        if (File.Exists(bundled))
            return bundled;
        var tool = Path.Combine(AppContext.BaseDirectory, "Tools", name, name + ".exe");
        return File.Exists(tool) ? tool : name;
    }

    private void StopDownloads(object sender, RoutedEventArgs e)
    {
        _downloadRun?.Cancel();
        foreach (var job in _jobs.Where(job => job.State == JobState.Queued))
            UpdateState(job, JobState.Stopped);
        _schedule?.Stop();
        _schedule = null;
        UpdateQueueButtons();
    }

    private void RemoveSelected(object sender, RoutedEventArgs e)
    {
        if (_downloadRun is null && SelectedJob is { State: not JobState.Completed } job)
            _jobs.Remove(job);
        UpdateQueueButtons();
    }

    private void ClearCompleted(object sender, RoutedEventArgs e) => RefreshDownloadHistory();

    private void OpenOutput(object sender, RoutedEventArgs e)
    {
        if (SelectedJob is { } job)
            OpenDownloadFolder(job);
    }

    private void OpenDownloadFolder(DownloadJob job)
    {
        var folder = job.OutputPath is { } path ? Path.GetDirectoryName(path)!
            : job.IsPlatform ? job.Destination : Path.GetDirectoryName(job.Destination)!;
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { Status.Text = ex.Message; }
    }

    private void ScheduleDownloads(object sender, RoutedEventArgs e)
    {
        var minutes = new TextBox { Text = "5", Padding = new Thickness(8) };
        var confirm = new Button { Content = Local("جدولة", "Schedule", "Planen"), IsDefault = true };
        var panel = new StackPanel { Margin = new Thickness(16), FlowDirection = Shell.FlowDirection };
        panel.Children.Add(new Label { Content = Local("ابدأ الطابور بعد كم دقيقة؟", "Start the queue after how many minutes?", "Warteschlange in wie vielen Minuten starten?"), Target = minutes });
        panel.Children.Add(minutes);
        panel.Children.Add(confirm);
        var dialog = new Window
        {
            Owner = this, Title = ScheduleButton.Content.ToString(), Content = panel,
            Width = 390, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        int delay = 0;
        confirm.Click += (_, _) =>
        {
            if (int.TryParse(minutes.Text, out delay) && delay is >= 1 and <= 1440)
                dialog.DialogResult = true;
            else
                minutes.SelectAll();
        };
        if (dialog.ShowDialog() != true)
            return;

        _schedule?.Stop();
        DateTime due = DateTime.Now.AddMinutes(delay);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += async (_, _) =>
        {
            if (DateTime.Now < due || _downloadRun is not null || _operation is not null)
                return;
            timer.Stop();
            _schedule = null;
            UpdateQueueButtons();
            await DownloadJobsAsync(_jobs.Where(job => job.State != JobState.Completed).ToArray());
        };
        _schedule = timer;
        timer.Start();
        Status.Text = Local($"موعد التشغيل {due:t}", $"Scheduled for {due:t}", $"Geplant für {due:t}");
        UpdateQueueButtons();
    }

    private void FilterDownloads(object sender, SelectionChangedEventArgs e) => _downloadView?.Refresh();

    private void SelectDownload(object sender, SelectionChangedEventArgs e)
    {
        ShowJobDetails();
        UpdateQueueButtons();
    }

    private void ShowJobDetails()
    {
        if (Details is not null)
            Details.Text = SelectedJob is { } job
                ? $"{job.Link}{Environment.NewLine}{job.Error ?? job.OutputPath ?? job.Destination}"
                : "";
    }

    private void UpdateQueueButtons()
    {
        if (Downloads is null)
            return;
        bool idle = _downloadRun is null && _operation is null;
        bool pending = _jobs.Any(job => job.State != JobState.Completed);
        DownloadButton.IsEnabled = _operation is null;
        ConvertButton.IsEnabled = idle;
        StartButton.IsEnabled = idle && SelectedJob is { State: JobState.Stopped or JobState.Failed };
        StartQueue.IsEnabled = idle && pending;
        ScheduleButton.IsEnabled = pending;
        StopButton.IsEnabled = _downloadRun is not null || _schedule is not null;
        RemoveButton.IsEnabled = _downloadRun is null && SelectedJob is { State: not JobState.Completed };
        ClearButton.IsEnabled = true;
        OpenButton.IsEnabled = SelectedJob is not null;
    }

    private enum JobState { Queued, Running, Stopped, Completed, Failed }

    private sealed class DownloadJob(Uri link, string destination, string name, string? platform) : INotifyPropertyChanged
    {
        private string _name = name;
        private string _status = "";
        public Uri Link { get; } = link;
        public string Destination { get; } = destination;
        public DateTime Added { get; init; } = DateTime.Now;
        public MediaDownloadOptions? Options { get; init; }
        public bool IsYouTube => platform == "YouTube";
        public bool IsPlatform => platform is not null;
        public string Source => platform ?? "HTTP";
        public string? Error { get; set; }
        public string? OutputPath { get; set; }
        public JobState State { get; set; }
        public string Name { get => _name; set { _name = value; Notify(nameof(Name)); } }
        public string Status { get => _status; set { _status = value; Notify(nameof(Status)); } }
        public string Percent { get; private set; } = "—";
        public DownloadTransfer Transfer { get; private set; }
        public string Size => Transfer.TotalBytes is { } size ? FormatBytes(size) : "—";
        public double Rate { get; private set; }
        private long _sampleBytes;
        private long _sampleTime;

        public void BeginTransfer()
        {
            Transfer = default;
            Rate = 0;
            _sampleTime = 0;
            Notify(nameof(Size));
        }

        public void UpdateTransfer(DownloadTransfer transfer)
        {
            long now = Stopwatch.GetTimestamp();
            if (_sampleTime == 0 || transfer.Bytes < _sampleBytes)
            {
                _sampleTime = now;
                _sampleBytes = transfer.Bytes;
                Rate = 0;
            }
            else if (Stopwatch.GetElapsedTime(_sampleTime, now).TotalSeconds is >= .5 and var elapsed)
            {
                Rate = (transfer.Bytes - _sampleBytes) / elapsed;
                _sampleTime = now;
                _sampleBytes = transfer.Bytes;
            }

            bool changedSize = Transfer.TotalBytes != transfer.TotalBytes;
            Transfer = transfer;
            if (changedSize)
                Notify(nameof(Size));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetProgress(double value)
        {
            Percent = double.IsNaN(value) ? "—" : $"{value:0.#}%";
            Notify(nameof(Percent));
        }

        private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

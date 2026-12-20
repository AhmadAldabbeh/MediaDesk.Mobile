using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MediaDesk.Core;
using Microsoft.Win32;

namespace MediaDesk.Windows;

public partial class MainWindow : Window
{
    private readonly MediaService _media = new();
    private CancellationTokenSource? _operation;
    private Page _page;

    public MainWindow() : this(DefaultDownloadHistoryFile, importExisting: true) { }

    internal MainWindow(string historyFile, bool importExisting)
    {
        _downloadHistoryFile = historyFile;
        InitializeComponent();
        LanguageSelector.SelectionChanged += ChangeLanguage;
        DownloadFolderBox.Text = LoadDownloadFolder();
        InitializeQueue();
        ApplyLanguage();
        InitializeDownloadHistory(importExisting);
    }

    private string Local(string arabic, string english, string german) => LanguageSelector.SelectedIndex switch
    {
        1 => english,
        2 => german,
        _ => arabic
    };

    private void ApplyLanguage()
    {
        Shell.FlowDirection = LanguageSelector.SelectedIndex == 0 ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        DownloadTab.Content = Local("↓  التنزيلات", "↓  Downloads", "↓  Downloads");
        ConvertTab.Content = Local("⇄  التحويل", "⇄  Conversion", "⇄  Konvertierung");
        FormatLabel.Content = Local("صيغة الإخراج", "Output format", "Ausgabeformat");
        EngineLabel.Content = Local("مسار FFmpeg", "FFmpeg path", "FFmpeg-Pfad");
        ConvertButton.Content = Local("＋  اختيار الملفات وتحويلها", "＋  Select files to convert", "＋  Dateien auswählen und konvertieren");
        EngineBrowse.Content = Local("استعراض", "Browse", "Durchsuchen");
        CancelButton.Content = Local("إلغاء", "Cancel", "Abbrechen");
        ApplyQueueLanguage();
        if (_operation is null && _downloadRun is null)
            Status.Text = Local("جاهز", "Ready", "Bereit");
        UpdatePage();
    }

    private void ChangeLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (Heading is not null)
            ApplyLanguage();
    }

    private enum Page { Downloads, Conversion, Settings }

    private void ShowDownloads(object sender, RoutedEventArgs e) => Show(Page.Downloads);
    private void ShowConversion(object sender, RoutedEventArgs e) => Show(Page.Conversion);
    private void ShowSettings(object sender, RoutedEventArgs e) => Show(Page.Settings);

    private void Show(Page page)
    {
        _page = page;
        UpdatePage();
    }

    private void UpdatePage()
    {
        DownloadForm.Visibility = _page == Page.Downloads ? Visibility.Visible : Visibility.Collapsed;
        ConvertForm.Visibility = _page == Page.Conversion ? Visibility.Visible : Visibility.Collapsed;
        SettingsPane.Visibility = _page == Page.Settings ? Visibility.Visible : Visibility.Collapsed;
        UpdateQueueButtons();
    }

    private void BrowseEngine(object sender, RoutedEventArgs e)
    {
        var open = new OpenFileDialog { Filter = "FFmpeg (ffmpeg.exe)|ffmpeg.exe" };
        if (open.ShowDialog(this) == true)
            Engine.Text = open.FileName;
    }

    private async void ConvertFiles(object sender, RoutedEventArgs e)
    {
        var open = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Media|*.mp4;*.mkv;*.webm;*.mov;*.avi;*.mp3;*.wav;*.m4a;*.flac;*.ogg|*|*.*"
        };
        if (open.ShowDialog(this) != true)
            return;

        var folder = new OpenFolderDialog
        {
            Title = Local("اختر مجلد الإخراج", "Choose output folder", "Ausgabeordner auswählen")
        };
        if (folder.ShowDialog(this) != true)
            return;

        string format = ((ComboBoxItem)Format.SelectedItem).Content.ToString()!.ToLowerInvariant();
        string engine = ResolveTool(Engine.Text, "ffmpeg");
        await RunAsync(async token =>
        {
            var files = open.FileNames;
            int failures = 0;
            for (int index = 0; index < files.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                string source = files[index];
                string destination = Path.Combine(folder.FolderName, Path.GetFileNameWithoutExtension(source) + "." + format);
                Status.Text = $"{index + 1}/{files.Length}  ·  {Path.GetFileName(source)}";
                try
                {
                    await _media.ConvertAsync(engine, source, destination, token);
                    AddActivity(Path.GetFileName(destination));
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException)
                {
                    failures++;
                    AddActivity($"✕  {Path.GetFileName(source)}  ·  {ex.Message}");
                }
                Progress.Value = 100d * (index + 1) / files.Length;
            }
            if (failures > 0)
                throw new InvalidOperationException(Local($"تعذّر تحويل {failures} ملف.", $"{failures} file(s) could not be converted.", $"{failures} Datei(en) konnten nicht konvertiert werden."));
        });
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (_operation is not null)
            return;

        using var operation = new CancellationTokenSource();
        _operation = operation;
        CancelButton.IsEnabled = true;
        UpdateQueueButtons();
        DownloadButton.IsEnabled = ConvertButton.IsEnabled = LanguageSelector.IsEnabled = false;
        Progress.Value = 0;
        Status.Text = Local("جاري العمل…", "Working…", "Wird verarbeitet…");

        try
        {
            await work(operation.Token);
            Progress.Value = 100;
            Status.Text = Local("اكتمل", "Completed", "Abgeschlossen");
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            Status.Text = Local("تم الإلغاء", "Cancelled", "Abgebrochen");
        }
        catch (Win32Exception)
        {
            Status.Text = Local("تعذّر تشغيل FFmpeg. حدّد مسار ffmpeg.exe.", "Could not start FFmpeg. Select ffmpeg.exe.", "FFmpeg konnte nicht gestartet werden. ffmpeg.exe auswählen.");
        }
        catch (Exception ex)
        {
            Status.Text = Local("تعذّرت العملية. راجع التفاصيل أدناه.", "Operation failed. See details below.", "Vorgang fehlgeschlagen. Details stehen unten.");
            AddActivity(ex.Message);
        }
        finally
        {
            Progress.IsIndeterminate = false;
            _operation = null;
            CancelButton.IsEnabled = false;
            LanguageSelector.IsEnabled = true;
            UpdateQueueButtons();
        }
    }

    private void AddActivity(string message) => Activity.Items.Insert(0, message);

    private void Cancel(object sender, RoutedEventArgs e) => _operation?.Cancel();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_operation is not null)
        {
            e.Cancel = true;
            _operation.Cancel();
        }
        if (_downloadRun is not null)
        {
            e.Cancel = true;
            _downloadRun.Cancel();
        }
        base.OnClosing(e);
    }

}


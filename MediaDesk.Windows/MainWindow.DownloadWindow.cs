using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace MediaDesk.Windows;

public partial class MainWindow
{
    private Window? _downloadWindow;
    private DownloadJob? _windowJob;
    private Action? _refreshDownloadWindow;

    private void ShowSelectedDownloadDetails(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject element ||
            ItemsControl.ContainerFromElement(Downloads, element) is not DataGridRow { Item: DownloadJob job })
            return;

        if (job.State == JobState.Completed)
            OpenDownloadFolder(job);
        else
            ShowDownloadWindow(job);
        e.Handled = true;
    }

    private void ShowDownloadWindow(DownloadJob job)
    {
        _windowJob = job;
        if (_downloadWindow is not null)
        {
            _refreshDownloadWindow?.Invoke();
            return;
        }

        var blue = new SolidColorBrush(Color.FromRgb(23, 100, 213));
        var window = new Window
        {
            Owner = this, Width = 540, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            FontFamily = FontFamily, FontSize = 14, Foreground = Foreground, Background = Background,
            Icon = Icon, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowActivated = false
        };
        var panel = new StackPanel { Margin = new Thickness(22) };
        window.Content = panel;
        var name = new TextBlock { FontSize = 21, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxHeight = 60 };
        var link = new TextBlock { FlowDirection = FlowDirection.LeftToRight, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 7, 0, 13) };
        panel.Children.Add(name);
        panel.Children.Add(link);

        var fields = new Grid { Background = Brushes.White };
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        panel.Children.Add(fields);

        (TextBlock Label, TextBlock Value) Field()
        {
            int row = fields.RowDefinitions.Count;
            fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Margin = new Thickness(12, 6, 8, 6) };
            var value = new TextBlock { Margin = new Thickness(8, 6, 12, 6), TextWrapping = TextWrapping.Wrap, MaxHeight = 85 };
            Grid.SetRow(label, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            fields.Children.Add(label);
            fields.Children.Add(value);
            return (label, value);
        }

        var state = Field();
        var size = Field();
        var downloaded = Field();
        var speed = Field();
        var remaining = Field();
        var resumable = Field();

        var bar = new ProgressBar { Height = 8, Foreground = blue, Margin = new Thickness(0, 16, 0, 14) };
        panel.Children.Add(bar);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var pause = new Button { Padding = new Thickness(14, 8, 14, 8), Background = blue, Foreground = Brushes.White };
        var close = new Button { Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(8, 0, 0, 0) };
        actions.Children.Add(pause);
        actions.Children.Add(close);
        panel.Children.Add(actions);
        close.Click += (_, _) => window.Close();
        pause.Click += async (_, _) =>
        {
            if (_windowJob is not { } current)
                return;
            if (current.State == JobState.Running)
                StopDownloads(this, new RoutedEventArgs());
            else if (current.State is JobState.Stopped or JobState.Failed)
                await DownloadJobsAsync([current]);
        };

        _refreshDownloadWindow = () =>
        {
            if (_windowJob is not { } current)
                return;
            window.FlowDirection = Shell.FlowDirection;
            window.Title = Local("تفاصيل التنزيل", "Download details", "Downloaddetails");
            name.Text = current.Name;
            link.Text = current.Link.AbsoluteUri;
            link.ToolTip = link.Text;
            var transfer = current.Transfer;
            bool running = current.State == JobState.Running;
            state.Label.Text = Local("الحالة", "Status", "Status");
            state.Value.Text = current.Error ?? current.Status;
            size.Label.Text = Local("حجم الملف", "File size", "Dateigröße");
            size.Value.Text = current.Size;
            downloaded.Label.Text = Local("تم تنزيل", "Downloaded", "Heruntergeladen");
            downloaded.Value.Text = $"{FormatBytes(transfer.Bytes)} · {current.Percent}";
            speed.Label.Text = Local("سرعة النقل", "Transfer speed", "Übertragungsrate");
            speed.Value.Text = running && !transfer.IsMerging && current.Rate > 0 ? $"{FormatBytes((long)current.Rate)}/s" : "—";
            remaining.Label.Text = Local("الوقت المتبقي", "Time remaining", "Verbleibende Zeit");
            double seconds = transfer.TotalBytes is { } total && running && !transfer.IsMerging && current.Rate > 0
                ? Math.Max(0, total - transfer.Bytes) / current.Rate : double.NaN;
            remaining.Value.Text = seconds is >= 0 and < 8640000 ? TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss") : "—";
            resumable.Label.Text = Local("دعم الاستئناف", "Resume support", "Fortsetzen möglich");
            resumable.Value.Text = transfer.CanResume ? Local("نعم", "Yes", "Ja") : "—";
            bar.IsIndeterminate = running && (transfer.IsMerging || transfer.TotalBytes is null);
            bar.Value = current.State == JobState.Completed ? 100 : transfer.TotalBytes is > 0
                ? Math.Min(99, 100d * transfer.Bytes / transfer.TotalBytes.Value) : 0;
            pause.IsEnabled = running || (_downloadRun is null && _operation is null &&
                current.State is JobState.Stopped or JobState.Failed);
            pause.Content = running ? Local("إيقاف مؤقت", "Pause", "Pausieren") : Local("استئناف", "Resume", "Fortsetzen");
            close.Content = Local("إغلاق النافذة", "Close window", "Fenster schließen");
        };

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => _refreshDownloadWindow?.Invoke();
        window.Closed += (_, _) =>
        {
            timer.Stop();
            _downloadWindow = null;
            _refreshDownloadWindow = null;
            _windowJob = null;
        };
        _downloadWindow = window;
        _refreshDownloadWindow();
        window.Show();
        timer.Start();
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:0.##} GiB",
        >= 1048576 => $"{bytes / 1048576d:0.##} MiB",
        >= 1024 => $"{bytes / 1024d:0.##} KiB",
        _ => $"{bytes} B"
    };
}

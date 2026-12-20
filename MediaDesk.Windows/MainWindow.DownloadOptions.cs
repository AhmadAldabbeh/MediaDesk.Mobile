using System.Windows;
using System.Windows.Controls;
using MediaDesk.Core;

namespace MediaDesk.Windows;

public partial class MainWindow
{
    private MediaDownloadOptions? ChooseDownloadOptions(string? platform)
    {
        var panel = new StackPanel { Margin = new Thickness(22), FlowDirection = Shell.FlowDirection };
        panel.Children.Add(new Label { Content = Local("صيغة التنزيل", "Download format", "Downloadformat") });
        var format = new ComboBox
        {
            Padding = new Thickness(7),
            ItemsSource = new[]
            {
                Local("تلقائي / الملف الأصلي", "Automatic / original file", "Automatisch / Originaldatei"),
                "MP4", "WebM",
                Local("صوت فقط — MP3", "Audio only — MP3", "Nur Audio — MP3"),
                Local("صوت فقط — M4A", "Audio only — M4A", "Nur Audio — M4A"),
                Local("صوت فقط — WAV", "Audio only — WAV", "Nur Audio — WAV")
            },
            SelectedIndex = 0
        };
        panel.Children.Add(format);
        var qualityLabel = new Label { Content = Local("أقصى دقة من المتاح بالرابط", "Maximum available resolution", "Maximale verfügbare Auflösung") };
        var quality = new ComboBox
        {
            Padding = new Thickness(7),
            ItemsSource = new[] { Local("أفضل دقة متاحة", "Best available", "Beste verfügbare"), "1080p", "720p", "480p", "360p" },
            SelectedIndex = 2,
            FlowDirection = FlowDirection.LeftToRight
        };
        panel.Children.Add(qualityLabel);
        panel.Children.Add(quality);
        void UpdateQuality()
        {
            quality.IsEnabled = format.SelectedIndex is 1 or 2;
            qualityLabel.IsEnabled = quality.IsEnabled;
        }
        format.SelectionChanged += (_, _) => UpdateQuality();
        UpdateQuality();

        if (platform is null)
            panel.Children.Add(new TextBlock
            {
                Margin = new Thickness(2, 10, 2, 0), TextWrapping = TextWrapping.Wrap,
                Text = Local("للألعاب والمستندات وملفات ZIP، اختَر الملف الأصلي.",
                    "For games, documents, and ZIP files, choose the original file.",
                    "Für Spiele, Dokumente und ZIP-Dateien die Originaldatei wählen.")
            });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 17, 0, 0) };
        var accept = new Button { Content = Local("تنزيل", "Download", "Herunterladen"), IsDefault = true, Padding = new Thickness(15, 5, 15, 5) };
        var cancel = new Button { Content = Local("إلغاء", "Cancel", "Abbrechen"), IsCancel = true, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 5, 12, 5) };
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Owner = this, Title = Local("خيارات التنزيل", "Download options", "Downloadoptionen"),
            Content = panel, Width = 430, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background, Foreground = Foreground
        };
        accept.Click += (_, _) => dialog.DialogResult = true;

        if (dialog.ShowDialog() != true)
            return null;

        int[] heights = [0, 1080, 720, 480, 360];
        int? maxHeight = quality.IsEnabled && quality.SelectedIndex > 0 ? heights[quality.SelectedIndex] : null;
        return new MediaDownloadOptions((DownloadFormat)format.SelectedIndex, maxHeight);
    }
}

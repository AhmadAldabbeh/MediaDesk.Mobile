using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;

namespace MediaDesk.Windows;

public partial class MainWindow
{
    private static readonly string DownloadFolderSettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MediaDesk", "download-folder.txt");

    private static string LoadDownloadFolder()
    {
        try
        {
            if (File.Exists(DownloadFolderSettingsFile))
            {
                string saved = File.ReadAllText(DownloadFolderSettingsFile).Trim();
                if (Path.IsPathFullyQualified(saved))
                    return saved;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A missing or unreadable preference uses the Windows default.
        }

        return DefaultDownloadFolder();
    }

    private static string DefaultDownloadFolder()
    {
        var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        int result = SHGetKnownFolderPath(in downloads, 0x4000, IntPtr.Zero, out IntPtr path);
        try
        {
            string? folder = result == 0 ? Marshal.PtrToStringUni(path) : null;
            return Path.Combine(folder ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "MediaDesk");
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    private void BrowseDownloadFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = DownloadFolderLabel.Content.ToString(),
            InitialDirectory = Directory.Exists(DownloadFolderBox.Text) ? DownloadFolderBox.Text : ""
        };
        if (dialog.ShowDialog(this) != true)
            return;

        string pending = DownloadFolderSettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DownloadFolderSettingsFile)!);
            File.WriteAllText(pending, dialog.FolderName);
            File.Move(pending, DownloadFolderSettingsFile, overwrite: true);
            DownloadFolderBox.Text = dialog.FolderName;
            Status.Text = Local("تم حفظ مجلد التنزيلات.", "Download folder saved.", "Downloadordner gespeichert.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Status.Text = Local("تعذّر حفظ إعداد مجلد التنزيلات.", "Could not save the download folder.", "Downloadordner konnte nicht gespeichert werden.");
        }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid folderId, uint flags, IntPtr token, out IntPtr path);
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Cyrix.Infrastructure;
using Cyrix.Shared;
using Microsoft.Win32;

namespace Cyrix.Client.Pages;

public partial class FilesPage : UserControl, IClientPage
{
    private AgentClient? _client;
    private FileListing? _listing;
    private bool _busy;

    public FilesPage()
    {
        InitializeComponent();
    }

    public void OnActivated(AgentClient? client)
    {
        _client = client;

        if (client is null)
        {
            return;
        }

        _ = LoadAsync(_listing?.Path);
    }

    public void OnDeactivated()
    {
        _client = null;
    }

    private async Task LoadAsync(string? path)
    {
        var client = _client;

        if (client is null || _busy)
        {
            return;
        }

        _busy = true;
        SetBusy(true);
        EmptyText.Visibility = Visibility.Collapsed;

        try
        {
            var listing = await client.GetFilesAsync(path);

            if (client != _client)
            {
                return;
            }

            _listing = listing;
            PlaceList.SelectedItem = null;
            PathBox.Text = listing.Path;
            FileList.ItemsSource = listing.Entries.Select(entry => new FileRow(entry)).ToList();
            EmptyText.Visibility = listing.Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (PlaceList.ItemsSource is null)
            {
                PlaceList.ItemsSource = listing.Locations.Select(location => new PlaceRow(location)).ToList();
            }

            var suffix = listing.Truncated ? " · showing the first 2000" : string.Empty;
            StatusText.Text = $"{listing.Entries.Count} items{suffix} · updated {DateTime.Now:HH:mm:ss}";
            DownloadButton.IsEnabled = false;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not open that folder: {ex.Message}";
            EmptyText.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _busy = false;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        UpButton.IsEnabled = !busy && _listing?.Parent is not null;
        GoButton.IsEnabled = !busy;
        UploadButton.IsEnabled = !busy && _listing is not null && _client is not null;
        RefreshButton.IsEnabled = !busy && _client is not null;
    }

    private async Task DownloadAsync(FileRow row)
    {
        var client = _client;

        if (client is null || row.Entry.IsDirectory)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Save remote file",
            FileName = row.Name,
            Filter = "All files (*.*)|*.*",
            OverwritePrompt = true,
        };

        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        if (!string.IsNullOrEmpty(downloads) && Directory.Exists(downloads))
        {
            dialog.InitialDirectory = downloads;
        }

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        try
        {
            StatusText.Text = $"Downloading {row.Name}…";
            UploadButton.IsEnabled = false;
            DownloadButton.IsEnabled = false;

            await client.DownloadFileAsync(
                row.Entry.Path,
                dialog.FileName,
                new Progress<TransferProgress>(progress =>
                    StatusText.Text = $"Downloading {row.Name} — {Describe(progress)}"));

            StatusText.Text = $"Saved {dialog.FileName} · {Formats.Bytes(new FileInfo(dialog.FileName).Length)} · {DateTime.Now:HH:mm:ss}";
            Log.Info($"Downloaded {row.Entry.Path} to {dialog.FileName}");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Download failed: {ex.Message}";
            MessageBox.Show(
                Window.GetWindow(this),
                ex.Message,
                "Could not download the file",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            SetBusy(false);
            DownloadButton.IsEnabled = FileList.SelectedItem is FileRow { Entry.IsDirectory: false };
        }
    }

    private async void Upload_Click(object sender, RoutedEventArgs e)
    {
        var client = _client;
        var listing = _listing;

        if (client is null || listing is null)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Upload files to the remote PC",
            Multiselect = true,
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true || dialog.FileNames.Length == 0)
        {
            return;
        }

        var files = dialog.FileNames;
        var collisions = files
            .Where(file => listing.Entries.Any(entry =>
                !entry.IsDirectory &&
                string.Equals(entry.Name, Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var overwrite = false;

        if (collisions.Count > 0)
        {
            var names = string.Join(Environment.NewLine, collisions.Select(Path.GetFileName).Take(8));
            var answer = MessageBox.Show(
                Window.GetWindow(this),
                $"These files already exist in {listing.Path}:{Environment.NewLine}{Environment.NewLine}{names}{(collisions.Count > 8 ? Environment.NewLine + "…" : string.Empty)}{Environment.NewLine}{Environment.NewLine}Replace them?",
                "Replace files",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            overwrite = true;
        }

        UploadButton.IsEnabled = false;

        try
        {
            for (var index = 0; index < files.Length; index++)
            {
                var file = files[index];
                var name = Path.GetFileName(file);
                var position = index + 1;

                StatusText.Text = $"Uploading {position} of {files.Length}: {name}…";

                await client.UploadFileAsync(
                    file,
                    Path.Combine(listing.Path, name),
                    overwrite,
                    new Progress<TransferProgress>(progress =>
                        StatusText.Text = $"Uploading {position} of {files.Length}: {name} — {Describe(progress)}"));
            }

            StatusText.Text = $"Uploaded {files.Length} file{(files.Length == 1 ? string.Empty : "s")} · {DateTime.Now:HH:mm:ss}";
            Log.Info($"Uploaded {files.Length} file(s) to {listing.Path}");
            await LoadAsync(listing.Path);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Upload failed: {ex.Message}";
            MessageBox.Show(
                Window.GetWindow(this),
                ex.Message,
                "Could not upload the files",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void Download_Click(object sender, RoutedEventArgs e)
    {
        if (FileList.SelectedItem is FileRow row)
        {
            _ = DownloadAsync(row);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync(_listing?.Path);

    private async void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_listing?.Parent is string parent)
        {
            await LoadAsync(parent);
        }
    }

    private async void Go_Click(object sender, RoutedEventArgs e) => await LoadAsync(PathBox.Text);

    private async void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await LoadAsync(PathBox.Text);
        }
    }

    private void PlaceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PlaceList.SelectedItem is PlaceRow row && row.Path != _listing?.Path)
        {
            _ = LoadAsync(row.Path);
        }
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        DownloadButton.IsEnabled = FileList.SelectedItem is FileRow { Entry.IsDirectory: false };

    private void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(FileList, source) is not ListViewItem ||
            FileList.SelectedItem is not FileRow row)
        {
            return;
        }

        if (row.Entry.IsDirectory)
        {
            _ = LoadAsync(row.Entry.Path);
        }
        else
        {
            _ = DownloadAsync(row);
        }
    }

    private static string Describe(TransferProgress progress) =>
        progress.Total > 0
            ? $"{Formats.Bytes(progress.Transferred)} of {Formats.Bytes(progress.Total)}"
            : Formats.Bytes(progress.Transferred);

    private sealed class PlaceRow
    {
        public PlaceRow(FileLocation location)
        {
            Name = location.Name;
            Path = location.Path;
            Glyph = location.Kind == "drive" ? "\uE7F4" : "\uE8B7";
        }

        public string Name { get; }

        public string Path { get; }

        public string Glyph { get; }
    }

    private sealed class FileRow
    {
        public FileRow(FileEntry entry)
        {
            Entry = entry;
        }

        public FileEntry Entry { get; }

        public string Name => Entry.Name;

        public string Glyph => Entry.IsDirectory ? "\uE8B7" : "\uE8A5";

        public string TypeText
        {
            get
            {
                if (Entry.IsDirectory)
                {
                    return "Folder";
                }

                var extension = System.IO.Path.GetExtension(Entry.Name).TrimStart('.');

                return extension.Length == 0 ? "File" : $"{extension.ToUpperInvariant()} file";
            }
        }

        public string SizeText => Entry.IsDirectory ? "—" : Formats.Bytes(Entry.Size);

        public string ModifiedText => Entry.ModifiedAt?.LocalDateTime.ToString("yyyy-MM-dd HH:mm") ?? "—";
    }
}

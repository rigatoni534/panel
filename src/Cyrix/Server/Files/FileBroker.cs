using Cyrix.Shared;

namespace Cyrix.Server.Files;

public static class FileBroker
{
    public const int MaxEntries = 2000;

    public static string DefaultPath
    {
        get
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return !string.IsNullOrEmpty(profile) && Directory.Exists(profile) ? profile : "C:\\";
        }
    }

    public static IReadOnlyList<FileLocation> Locations()
    {
        var locations = new List<FileLocation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string name, string path, string kind)
        {
            if (string.IsNullOrWhiteSpace(path) ||
                !Directory.Exists(path) ||
                !seen.Add(Path.GetFullPath(path)))
            {
                return;
            }

            locations.Add(new FileLocation
            {
                Name = name,
                Path = Path.GetFullPath(path),
                Kind = kind,
            });
        }

        Add("Home", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "folder");
        Add("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "folder");
        Add("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "folder");
        Add("Downloads", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "folder");
        Add("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "folder");
        Add("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "folder");
        Add("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "folder");

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady)
                {
                    continue;
                }

                var root = drive.RootDirectory.FullName;
                Add(drive.Name.TrimEnd('\\'), root, "drive");
            }
        }
        catch
        {
            // Drive enumeration is best effort; the known folders still work.
        }

        return locations;
    }

    public static bool TryResolve(string? requested, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;

        var value = (requested ?? string.Empty).Trim().Trim('"');

        if (value.Length == 0)
        {
            value = DefaultPath;
        }

        if (value.StartsWith(@"\\", StringComparison.Ordinal) ||
            value.StartsWith("//", StringComparison.Ordinal))
        {
            error = "Network and device paths are not available.";
            return false;
        }

        if (!Path.IsPathFullyQualified(value))
        {
            error = "Enter a full path such as C:\\Users.";
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(value);
        }
        catch
        {
            error = "That path is not valid.";
            return false;
        }

        var root = Path.GetPathRoot(fullPath);

        if (string.IsNullOrEmpty(root) || root.Length < 2 || !char.IsLetter(root[0]))
        {
            error = "Enter a full path such as C:\\Users.";
            return false;
        }

        if (!IsAvailableDrive(root))
        {
            error = "That drive is not available on this PC.";
            return false;
        }

        return true;
    }

    public static bool TryResolveUpload(string? requested, out string fullPath, out string error)
    {
        if (!TryResolve(requested, out fullPath, out error))
        {
            return false;
        }

        if (string.IsNullOrEmpty(Path.GetFileName(fullPath)))
        {
            error = "Choose a file name for the upload.";
            return false;
        }

        return true;
    }

    public static FileListing List(string? path)
    {
        if (!TryResolve(path, out var fullPath, out var error))
        {
            throw new IOException(error);
        }

        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"'{fullPath}' is not a folder on this PC.");
        }

        var entries = new List<FileEntry>();
        var truncated = false;

        try
        {
            foreach (var info in new DirectoryInfo(fullPath).EnumerateFileSystemInfos())
            {
                if (entries.Count >= MaxEntries)
                {
                    truncated = true;
                    break;
                }

                try
                {
                    var isDirectory = (info.Attributes & FileAttributes.Directory) != 0;

                    entries.Add(new FileEntry
                    {
                        Name = info.Name,
                        Path = info.FullName,
                        IsDirectory = isDirectory,
                        Size = isDirectory || info is not FileInfo file ? 0 : file.Length,
                        ModifiedAt = new DateTimeOffset(info.LastWriteTimeUtc),
                        IsHidden = (info.Attributes & FileAttributes.Hidden) != 0,
                    });
                }
                catch
                {
                    // A file can disappear or become unreadable while listing.
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            if (entries.Count == 0)
            {
                throw;
            }

            truncated = true;
        }

        entries = entries
            .OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string? parent = null;

        try
        {
            parent = Directory.GetParent(fullPath)?.FullName;
        }
        catch
        {
            // Drive roots have no parent.
        }

        return new FileListing
        {
            Path = fullPath,
            Parent = parent,
            Truncated = truncated,
            Entries = entries,
            Locations = Locations().ToList(),
        };
    }

    private static bool IsAvailableDrive(string root)
    {
        try
        {
            return DriveInfo.GetDrives().Any(drive =>
                string.Equals(
                    drive.RootDirectory.FullName.TrimEnd('\\'),
                    root.TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }
}

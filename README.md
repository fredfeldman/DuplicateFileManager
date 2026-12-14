# Duplicate File Manager

Duplicate File Manager is a Windows WPF application for finding exact duplicate files in a selected folder tree. It scans locally and does not upload file contents.

## Features

- Native Windows folder selection with a persistent scan root, and **Rescan** to scan it again.
- Exact duplicate detection using file size, a fast first-and-last-chunk fingerprint, and final SHA-256 confirmation.
- Bounded parallel hashing for faster scans. Files that are in use or unreadable are skipped and counted; Windows system files are ignored.
- Hard-link awareness: hard links to the same file count as one copy, are marked **Hard link**, and are not counted as space to reclaim.
- Duplicate groups with file locations, sizes, modified dates, protection status, and removal selection. Columns sort by value.
- Cooperative scan cancellation that preserves the previous completed results.
- Protection for files that Radarr, Sonarr, or Whisparr manage, with any combination turned on at once. When a service's library folders are on this PC, the app asks it for its actual list of library files and protects exactly those. Otherwise it falls back to matching file names against the service's naming format. Every installed provider is turned on at first run, and changing them re-applies protection without rescanning.
- Configurable `config.xml` paths for all three providers, each with **Test connection** to check whether protection will work before scanning.
- Removal to the Recycle Bin by default, or permanent deletion when chosen. Files on network or removable drives have no Recycle Bin, and the confirmation says they will be deleted permanently.
- **Replace with hard links**: turn ticked copies into hard links to a kept copy on the same drive, so every path keeps working (useful when Radarr or Sonarr still seeds the download copy) while the space is freed. Shown only when a group has copies on one drive that supports hard links, such as NTFS.
- **Smart review** keep rules: keep the newest, oldest or shortest-path copy, always keep chosen folders, prefer removing from chosen folders, and prefer provider-managed files. Changing them re-ticks the results without rescanning.
- Safe removal: at least one copy of each group must be kept, files that changed since the scan are left alone, failures are reported, and the list updates afterwards.
- Windows 11 look, using WPF's built-in Fluent theme (light variant) with the app's own colours.

## Requirements

- Windows
- .NET 10 SDK

## Build And Run

From the repository root:

```powershell
dotnet build .\DuplicateFileManager.Wpf\DuplicateFileManager.Wpf.csproj
dotnet run --project .\DuplicateFileManager.Wpf\DuplicateFileManager.Wpf.csproj
```

## Usage

1. Tick the naming providers you use in the sidebar (Radarr, Sonarr, Whisparr), or untick them all for no protection.
2. Open **Settings** if a provider uses a nonstandard `config.xml` location, and use **Test connection** to confirm it can be reached.
3. Select **Choose folder and scan** and choose the root directory.
4. Review the duplicate groups. One copy in each group is kept (listed first) and the others are ticked. By default that is a file a ticked provider manages, otherwise the newest copy; open **Smart review** to keep the oldest or shortest-path copy instead, always keep files in chosen folders, or prefer removing copies from folders such as Downloads. Files a provider manages are never ticked automatically. If a provider can't be reached, the scan still runs and the status line says why no files were protected.
5. Select unwanted copies and choose **Remove selected**. After confirmation, files go to the Recycle Bin; tick **Delete permanently instead** to skip it. Or choose **Replace with hard links** to keep every path and still free the space.

Planned features are listed in [ROADMAP.md](ROADMAP.md).

The selected scan root, naming providers, provider config paths, and keep rules are saved under `%LOCALAPPDATA%\DuplicateFileManager\settings.json`.

## License

This project is licensed under the [GNU General Public License v3.0](LICENSE).

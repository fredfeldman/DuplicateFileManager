# Roadmap

Feature ideas for the WPF app, most useful first. None of these are started yet; finished items are listed under **Done** at the end.

## 1. Replace duplicates with hard links

Replace a duplicate with a hard link to the kept copy. Every path keeps working while the space is freed, which suits Radarr/Sonarr setups that keep seeding the download copy.

- Only possible when both copies are on the same NTFS volume; show the option only then.
- Create the link under a temporary name, then swap it in, so a failure never leaves a path missing.

## 2. Keep rules ("Smart review")

The sidebar's **Smart review** button does nothing yet. Use it for rules that choose which copy to keep:

- Keep the newest, the oldest, or the one with the shortest path.
- Always keep files in chosen folders (for example a Movies library).
- Prefer removing copies from chosen folders (for example Downloads).
- Prefer keeping files a naming provider manages.

Today the newest copy is always kept, so a newer download can win over the library copy.

## 3. Better Radarr/Sonarr/Whisparr protection

- Ask each service for its actual library files (`/api/v3/moviefile`, `/api/v3/episodefile`) instead of matching file names against patterns.
- Allow several providers at once (Radarr and Sonarr together is common).
- Add a **Test connection** button in Settings that reports whether protection will work.

## 4. Live selection summary

Show "5 selected · 2.3 GB to free" next to **Remove selected**, updating as boxes are ticked. Needs `INotifyPropertyChanged` on `DuplicateFile.IsSelected`.

## 5. Scan progress

Replace the indeterminate bar with files and bytes hashed so far, and an estimated time left.

## 6. Hash cache

Store hashes keyed by path, size and modified time (for example in `%LOCALAPPDATA%\DuplicateFileManager`), so rescanning a large library only hashes new or changed files.

## 7. Scan filters

Minimum file size, file types to include or exclude, excluded folders, and more than one root folder per scan.

## 8. Per-file actions and navigation

- Open the containing folder, open the file, copy its path; show the full path on hover.
- Search groups by name, and collapse or expand groups.

## 9. Export results

Save the duplicate list as a CSV report.

## 10. Quarantine folder

Move selected copies to a chosen folder instead of deleting them, as a middle ground before removing them for good.

## Maintenance

- Move scanning, hashing, protection and removal out of `MainWindow.xaml.cs` into their own classes.
- Add a test project, starting with the naming-pattern matching, which is the most fragile logic.
- Delete-time checks compare modified times exactly. Verify this on a NAS or SMB share, where reported times may differ slightly between calls.

## Done

- **Send to Recycle Bin.** Removal now goes to the Recycle Bin by default, with **Delete permanently instead** in the footer. Files on network or removable drives, which have no Recycle Bin, are named in the confirmation as permanent deletions. If a file can't be recycled (for example it is bigger than the Recycle Bin), Windows asks before deleting it permanently. The app calls `SHFileOperation` directly rather than the VisualBasic `FileSystem.DeleteFile` helper, because that helper deletes such files permanently without asking.

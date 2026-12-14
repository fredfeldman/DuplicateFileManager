# Roadmap

Feature ideas for the WPF app, most useful first. None of these are started yet; finished items are listed under **Done** at the end.

## 1. Keep rules ("Smart review")

The sidebar's **Smart review** button does nothing yet. Use it for rules that choose which copy to keep:

- Keep the newest, the oldest, or the one with the shortest path.
- Always keep files in chosen folders (for example a Movies library).
- Prefer removing copies from chosen folders (for example Downloads).
- Prefer keeping files a naming provider manages.

Today the newest copy is always kept, so a newer download can win over the library copy.

## 2. Better Radarr/Sonarr/Whisparr protection

- Ask each service for its actual library files (`/api/v3/moviefile`, `/api/v3/episodefile`) instead of matching file names against patterns.
- Allow several providers at once (Radarr and Sonarr together is common).
- Add a **Test connection** button in Settings that reports whether protection will work.

## 3. Live selection summary

Show "5 selected · 2.3 GB to free" next to **Remove selected**, updating as boxes are ticked. Needs `INotifyPropertyChanged` on `DuplicateFile.IsSelected`.

## 4. Scan progress

Replace the indeterminate bar with files and bytes hashed so far, and an estimated time left.

## 5. Hash cache

Store hashes keyed by path, size and modified time (for example in `%LOCALAPPDATA%\DuplicateFileManager`), so rescanning a large library only hashes new or changed files.

## 6. Scan filters

Minimum file size, file types to include or exclude, excluded folders, and more than one root folder per scan.

## 7. Per-file actions and navigation

- Open the containing folder, open the file, copy its path; show the full path on hover.
- Search groups by name, and collapse or expand groups.

## 8. Export results

Save the duplicate list as a CSV report.

## 9. Quarantine folder

Move selected copies to a chosen folder instead of deleting them, as a middle ground before removing them for good.

## Maintenance

- Move scanning, hashing, protection and removal out of `MainWindow.xaml.cs` into their own classes.
- Add a test project, starting with the naming-pattern matching, which is the most fragile logic.
- Delete-time checks compare modified times exactly. Verify this on a NAS or SMB share, where reported times may differ slightly between calls.

## Done

- **Send to Recycle Bin.** Removal now goes to the Recycle Bin by default, with **Delete permanently instead** in the footer. Files on network or removable drives, which have no Recycle Bin, are named in the confirmation as permanent deletions. If a file can't be recycled (for example it is bigger than the Recycle Bin), Windows asks before deleting it permanently. The app calls `SHFileOperation` directly rather than the VisualBasic `FileSystem.DeleteFile` helper, because that helper deletes such files permanently without asking.
- **Replace duplicates with hard links.** **Replace with hard links** in the footer turns each ticked copy into a hard link to a kept copy on the same volume, so every path keeps working and the space is freed. The button appears only when some group has separate copies on one volume that supports hard links; ticked copies with no such kept copy are named in the confirmation and left alone. The link is created under a temporary name and renamed over the file in one step, so a failure leaves the original file in place.

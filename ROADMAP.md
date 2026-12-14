# Roadmap

Feature ideas for the WPF app, most useful first. None of these are started yet; finished items are listed under **Done** at the end.

## 1. Live selection summary

Show "5 selected · 2.3 GB to free" next to **Remove selected**, updating as boxes are ticked. Needs `INotifyPropertyChanged` on `DuplicateFile.IsSelected`.

## 2. Scan progress

Replace the indeterminate bar with files and bytes hashed so far, and an estimated time left.

## 3. Hash cache

Store hashes keyed by path, size and modified time (for example in `%LOCALAPPDATA%\DuplicateFileManager`), so rescanning a large library only hashes new or changed files.

## 4. Scan filters

Minimum file size, file types to include or exclude, excluded folders, and more than one root folder per scan.

## 5. Per-file actions and navigation

- Open the containing folder, open the file, copy its path; show the full path on hover.
- Search groups by name, and collapse or expand groups.

## 6. Export results

Save the duplicate list as a CSV report.

## 7. Quarantine folder

Move selected copies to a chosen folder instead of deleting them, as a middle ground before removing them for good.

## Maintenance

- Move scanning, hashing and removal out of `MainWindow.xaml.cs` into their own classes, as protection now is (`ProviderProtection.cs`).
- Add a test project, starting with the naming-pattern matching, which is the most fragile logic.
- Delete-time checks compare modified times exactly. Verify this on a NAS or SMB share, where reported times may differ slightly between calls.

## Done

- **Send to Recycle Bin.** Removal now goes to the Recycle Bin by default, with **Delete permanently instead** in the footer. Files on network or removable drives, which have no Recycle Bin, are named in the confirmation as permanent deletions. If a file can't be recycled (for example it is bigger than the Recycle Bin), Windows asks before deleting it permanently. The app calls `SHFileOperation` directly rather than the VisualBasic `FileSystem.DeleteFile` helper, because that helper deletes such files permanently without asking.
- **Replace duplicates with hard links.** **Replace with hard links** in the footer turns each ticked copy into a hard link to a kept copy on the same volume, so every path keeps working and the space is freed. The button appears only when some group has separate copies on one volume that supports hard links; ticked copies with no such kept copy are named in the confirmation and left alone. The link is created under a temporary name and renamed over the file in one step, so a failure leaves the original file in place.
- **Keep rules ("Smart review").** The sidebar's **Smart review** button opens the keep rules: keep the newest, oldest or shortest-path copy; always keep files in chosen folders (never ticked); prefer removing copies from chosen folders; and prefer keeping files the naming provider manages (on by default). Saving re-ticks the current results without rescanning, and the rules are saved with the other settings. The kept copy is listed first and marked **Kept copy** or **Keep folder**.
- **Better Radarr/Sonarr/Whisparr protection.** When a service's library folders are on this PC, the app asks for its actual library files (`/api/v3/movie` for Radarr and Whisparr v3; `/api/v3/series` plus `/api/v3/episodefile` per series for Sonarr and Whisparr v2) and protects exactly those paths. Otherwise, or if the list can't be read in full, it falls back to name matching. The sidebar's provider drop-down is now a checkbox per provider, so several can protect files at once, and Settings has **Test connection** for each. Older settings files with a single provider carry over. The provider code moved out of `MainWindow` into `ProviderProtection.cs`.

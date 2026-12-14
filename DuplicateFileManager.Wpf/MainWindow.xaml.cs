using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace DuplicateFileManager.Wpf;

public partial class MainWindow : Window
{
    private const int ChunkSize = 65536;
    private const string MoviePattern = @"^.+ \(\d{4}\)(?:[\s\-_.\[].*)?$";
    private const string EpisodePattern = @"^.+ - S\d{1,3}E\d{1,3}.*";
    private const string DailyEpisodePattern = @"^.+ - \d{4}[ ._-]\d{2}[ ._-]\d{2}.*";
    private const string ScenePattern = @"^.+ on \d{4}-\d{2}-\d{2} @ .+ - .+";
    private static readonly TimeSpan NamingRulesTimeout = TimeSpan.FromSeconds(10);
    private static readonly string SettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DuplicateFileManager", "settings.json");
    private static readonly HttpClient HttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    private string? savedRootFolder;
    private AppConfigLocations configLocations = AppConfigLocations.Default;
    private CancellationTokenSource? scanCancellation;
    private KeepRules keepRules = KeepRules.Default;
    private NamingRules lastNamingRules = NamingRules.Off;
    public ObservableCollection<DuplicateGroup> DuplicateGroups { get; } = [];

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        var settings = LoadSettings();
        savedRootFolder = settings.RootFolder is { Length: > 0 } rootFolder && Directory.Exists(rootFolder) ? rootFolder : null;
        configLocations = new AppConfigLocations(
            string.IsNullOrWhiteSpace(settings.WhisparrConfigPath) ? AppConfigLocations.Default.WhisparrConfigPath : settings.WhisparrConfigPath,
            string.IsNullOrWhiteSpace(settings.RadarrConfigPath) ? AppConfigLocations.Default.RadarrConfigPath : settings.RadarrConfigPath,
            string.IsNullOrWhiteSpace(settings.SonarrConfigPath) ? AppConfigLocations.Default.SonarrConfigPath : settings.SonarrConfigPath);
        keepRules = settings.KeepRules?.Normalize() ?? KeepRules.Default;
        NamingProviderSelector.SelectedValue = settings.NamingProvider ?? DetectInstalledProvider(configLocations).ToString();
        if (savedRootFolder is not null)
        {
            SidebarRootText.Text = savedRootFolder;
            StatusText.Text = $"Saved root folder: {savedRootFolder}";
        }
        RescanButton.IsEnabled = savedRootFolder is not null;
    }

    private static NamingProvider DetectInstalledProvider(AppConfigLocations locations) =>
        new[] { NamingProvider.Radarr, NamingProvider.Sonarr, NamingProvider.Whisparr }.FirstOrDefault(provider => File.Exists(locations.GetPath(provider)), NamingProvider.None);

    protected override void OnClosing(CancelEventArgs eventArgs)
    {
        scanCancellation?.Cancel();
        base.OnClosing(eventArgs);
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder to scan", InitialDirectory = savedRootFolder ?? string.Empty };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        savedRootFolder = dialog.FolderName;
        RescanButton.IsEnabled = true;
        TrySaveSettings();
        await ScanFolderAsync(dialog.FolderName);
    }

    private async void RescanButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        if (savedRootFolder is null || !Directory.Exists(savedRootFolder))
        {
            MessageBox.Show(this, "The saved root folder no longer exists. Choose a folder to scan.", "Folder not found", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await ScanFolderAsync(savedRootFolder);
    }

    private async void NamingProviderSelector_SelectionChanged(object sender, SelectionChangedEventArgs eventArgs)
    {
        if (!IsLoaded)
        {
            return;
        }

        TrySaveSettings();
        if (DuplicateGroups.Count > 0)
        {
            await ReapplyProtectionAsync();
        }
    }

    private async Task ReapplyProtectionAsync()
    {
        scanCancellation = new CancellationTokenSource();
        var cancellationToken = scanCancellation.Token;
        SetScanning(true);
        try
        {
            StatusText.Text = "Loading naming rules...";
            var namingRules = await LoadNamingRulesAsync(SelectedNamingProvider, cancellationToken);
            var groups = DuplicateGroups.Select(group =>
            {
                ApplyProtection(group.Files, namingRules, keepRules);
                return DuplicateGroup.Create(group.Files);
            }).OfType<DuplicateGroup>().ToList();
            lastNamingRules = namingRules;
            ShowGroups(groups);
            StatusText.Text = $"Protection updated and suggested selections reset. {DescribeProtection(namingRules)}";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Stopped. Protection still reflects the previous provider.";
        }
        finally
        {
            SetScanning(false);
            scanCancellation.Dispose();
            scanCancellation = null;
        }
    }

    private void SmartReviewButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        var window = new KeepRulesWindow(keepRules, savedRootFolder) { Owner = this };
        if (window.ShowDialog() != true)
        {
            return;
        }

        keepRules = window.Rules;
        TrySaveSettings();
        if (DuplicateGroups.Count == 0)
        {
            StatusText.Text = $"Keep rules saved. The next scan keeps {keepRules.Describe()} in each group.";
            return;
        }

        // The naming rules from the last scan still apply, so there is no need to ask the provider again.
        var groups = DuplicateGroups.Select(group =>
        {
            ApplyProtection(group.Files, lastNamingRules, keepRules);
            return DuplicateGroup.Create(group.Files);
        }).OfType<DuplicateGroup>().ToList();
        ShowGroups(groups);
        var preferences = new List<string>();
        if (keepRules.AlwaysKeepFolders.Count > 0 || keepRules.PreferRemoveFolders.Count > 0) preferences.Add("your folder choices");
        if (keepRules.PreferManaged && lastNamingRules.Enabled) preferences.Add($"{lastNamingRules.ProviderName}-managed files");
        StatusText.Text = $"Keep rules applied: each group keeps {keepRules.Describe()}"
            + (preferences.Count > 0 ? $", after {string.Join(" and ", preferences)}" : string.Empty)
            + ". Suggested selections were reset.";
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        var window = new SettingsWindow(configLocations) { Owner = this };
        if (window.ShowDialog() == true)
        {
            configLocations = window.ConfigLocations;
            if (TrySaveSettings())
            {
                StatusText.Text = "Naming-rule config locations saved.";
            }
        }
    }

    private async Task ScanFolderAsync(string rootFolder)
    {
        scanCancellation = new CancellationTokenSource();
        var cancellationToken = scanCancellation.Token;
        SetScanning(true);
        SidebarRootText.Text = rootFolder;

        try
        {
            StatusText.Text = "Loading naming rules...";
            var namingRules = await LoadNamingRulesAsync(SelectedNamingProvider, cancellationToken);
            var rules = keepRules;
            StatusText.Text = "Finding files...";
            var files = await Task.Run(() => EnumerateFiles(rootFolder, cancellationToken), cancellationToken);
            StatusText.Text = $"Hashing {files.Count:N0} files locally...";
            var result = await Task.Run(() => FindDuplicateGroups(files, rootFolder, namingRules, rules, cancellationToken), cancellationToken);

            lastNamingRules = namingRules;
            ShowGroups(result.Groups);
            var status = result.Groups.Count == 0
                ? $"No exact duplicates found in {rootFolder}."
                : $"Scan complete for {rootFolder}. {DescribeProtection(namingRules)}";
            if (result.SkippedFiles > 0)
            {
                status += $" {result.SkippedFiles:N0} file{(result.SkippedFiles == 1 ? " was" : "s were")} in use or unreadable and skipped.";
            }
            StatusText.Text = status;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Scan stopped. Previous results were kept.";
        }
        catch (Exception exception)
        {
            StatusText.Text = "The folder could not be scanned.";
            MessageBox.Show(this, exception.Message, "Scan failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetScanning(false);
            scanCancellation.Dispose();
            scanCancellation = null;
        }
    }

    private void SetScanning(bool isScanning)
    {
        ScanButton.IsEnabled = !isScanning;
        ChangeRootButton.IsEnabled = !isScanning;
        RescanButton.IsEnabled = !isScanning && savedRootFolder is not null;
        RemoveButton.IsEnabled = !isScanning;
        HardLinkButton.IsEnabled = !isScanning;
        SettingsButton.IsEnabled = !isScanning;
        SmartReviewButton.IsEnabled = !isScanning;
        NamingProviderSelector.IsEnabled = !isScanning;
        ScanProgress.Visibility = isScanning ? Visibility.Visible : Visibility.Collapsed;
        StopScanButton.Visibility = isScanning ? Visibility.Visible : Visibility.Collapsed;
        StopScanButton.IsEnabled = isScanning;
    }

    private void ShowGroups(IEnumerable<DuplicateGroup> groups)
    {
        DuplicateGroups.Clear();
        foreach (var group in groups.OrderByDescending(group => group.ReclaimBytes))
        {
            DuplicateGroups.Add(group);
        }

        GroupCountText.Text = $"{DuplicateGroups.Count} group{(DuplicateGroups.Count == 1 ? string.Empty : "s")}";
        PotentialText.Text = FormatBytes(DuplicateGroups.Sum(group => group.ReclaimBytes));

        // Offer hard links only when some group has separate copies that share a volume that supports them.
        var volumes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        HardLinkButton.Visibility = DuplicateGroups.Any(group => group.Files
                .GroupBy(file => GetHardLinkVolume(file.FullPath, volumes), StringComparer.OrdinalIgnoreCase)
                .Any(sameVolume => sameVolume.Key is not null && sameVolume.Select(file => file.PhysicalId).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>Looks up the hard-link volume of a file's folder, remembering answers so a large result set stays quick.</summary>
    private static string? GetHardLinkVolume(string fullPath, Dictionary<string, string?> cache)
    {
        var directory = Path.GetDirectoryName(fullPath) ?? fullPath;
        if (!cache.TryGetValue(directory, out var volume))
        {
            volume = NativeMethods.TryGetHardLinkVolume(directory);
            cache[directory] = volume;
        }

        return volume;
    }

    private static string DescribeProtection(NamingRules rules) => rules.Provider == NamingProvider.None
        ? "Naming protection is off."
        : rules.Enabled
            ? $"{rules.ProviderName} naming rules protect managed files from removal."
            : $"{rules.ProviderName} naming rules were unavailable ({rules.DisabledReason}), so no files were protected.";

    private void StopScanButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        scanCancellation?.Cancel();
        StopScanButton.IsEnabled = false;
        StatusText.Text = "Stopping scan...";
    }

    private static List<FileInfo> EnumerateFiles(string rootFolder, CancellationToken cancellationToken)
    {
        // Skip system files (desktop.ini, thumbnail caches and so on): their "duplicates" are expected and must not be removed.
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        var files = new List<FileInfo>();
        foreach (var file in new DirectoryInfo(rootFolder).EnumerateFiles("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file.Length > 0)
            {
                files.Add(file);
            }
        }
        return files;
    }

    private static ScanSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return ScanSettings.Default;
            }

            return JsonSerializer.Deserialize<ScanSettings>(File.ReadAllText(SettingsPath)) ?? ScanSettings.Default;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return ScanSettings.Default;
        }
    }

    private NamingProvider SelectedNamingProvider => Enum.TryParse<NamingProvider>(NamingProviderSelector.SelectedValue?.ToString(), out var provider) ? provider : NamingProvider.None;

    private bool TrySaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new ScanSettings(savedRootFolder ?? string.Empty, SelectedNamingProvider.ToString(), configLocations.WhisparrConfigPath, configLocations.RadarrConfigPath, configLocations.SonarrConfigPath, keepRules)));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Settings could not be saved: {exception.Message}";
            return false;
        }
    }

    private static ScanResult FindDuplicateGroups(List<FileInfo> files, string rootFolder, NamingRules namingRules, KeepRules keepRules, CancellationToken cancellationToken)
    {
        var skipped = 0;
        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 4), CancellationToken = cancellationToken };
        var groups = new List<DuplicateGroup>();

        foreach (var sizeGroup in files.GroupBy(file => file.Length).Where(group => group.Count() > 1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var byFingerprint = new ConcurrentDictionary<string, ConcurrentBag<FileInfo>>();
            Parallel.ForEach(sizeGroup, parallelOptions, file =>
            {
                if (TryReadFile(() => CreateFastFingerprint(file), out var fingerprint))
                {
                    byFingerprint.GetOrAdd(fingerprint, _ => []).Add(file);
                }
                else
                {
                    Interlocked.Increment(ref skipped);
                }
            });

            var fullHashCandidates = byFingerprint.Values.Where(bag => bag.Count > 1).SelectMany(bag => bag).ToArray();
            var confirmedHashes = new ConcurrentDictionary<string, ConcurrentBag<HashedFile>>();
            Parallel.ForEach(fullHashCandidates, parallelOptions, file =>
            {
                if (TryReadFile(() => HashFile(file), out var result))
                {
                    confirmedHashes.GetOrAdd(result.Hash, _ => []).Add(new HashedFile(file, result.HardLinkId ?? file.FullName));
                }
                else
                {
                    Interlocked.Increment(ref skipped);
                }
            });

            // Every file in a size group has the same length, so each hash bucket here is already complete.
            foreach (var hashedFiles in confirmedHashes.Values.Where(bag => bag.Count > 1))
            {
                if (CreateGroup(hashedFiles.ToList(), rootFolder, namingRules, keepRules) is { } group)
                {
                    groups.Add(group);
                }
            }
        }

        return new ScanResult(groups, skipped);
    }

    private static DuplicateGroup? CreateGroup(List<HashedFile> hashedFiles, string rootFolder, NamingRules namingRules, KeepRules keepRules)
    {
        var fileItems = hashedFiles.OrderByDescending(entry => entry.File.LastWriteTimeUtc).Select(entry =>
        {
            var file = entry.File;
            var relativeDirectory = Path.GetRelativePath(rootFolder, file.DirectoryName ?? rootFolder);
            return new DuplicateFile
            {
                FullPath = file.FullName,
                Name = file.Name,
                Directory = relativeDirectory == "." ? "(scan root)" : relativeDirectory,
                Length = file.Length,
                LastWriteTimeUtc = file.LastWriteTimeUtc,
                PhysicalId = entry.PhysicalId,
                SizeText = FormatBytes(file.Length),
                ModifiedText = file.LastWriteTime.ToString("d"),
            };
        }).ToList();
        ApplyProtection(fileItems, namingRules, keepRules);
        return DuplicateGroup.Create(fileItems);
    }

    /// <summary>
    /// Marks managed files, puts the copy the keep rules choose first, and ticks every other copy except managed
    /// files, files in always-keep folders and hard links to the kept copy.
    /// </summary>
    private static void ApplyProtection(List<DuplicateFile> files, NamingRules namingRules, KeepRules keepRules)
    {
        foreach (var file in files)
        {
            file.ProtectionProvider = IsManagedFile(file.FullPath, namingRules) ? namingRules.ProviderName : null;
            file.InKeepFolder = keepRules.IsInKeepFolder(file.FullPath);
        }

        // Sorting is stable and ends on the full path, so the same files always give the same kept copy.
        var ranked = files
            .OrderByDescending(file => file.InKeepFolder)
            .ThenByDescending(file => keepRules.PreferManaged && file.ProtectionProvider is not null)
            .ThenBy(file => keepRules.IsInRemoveFolder(file.FullPath))
            .ThenBy(file => keepRules.Keep switch
            {
                KeepPreference.Oldest => file.LastWriteTimeUtc.Ticks,
                KeepPreference.ShortestPath => file.FullPath.Length,
                _ => -file.LastWriteTimeUtc.Ticks,
            })
            .ThenByDescending(file => file.LastWriteTimeUtc)
            .ThenBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        files.Clear();
        files.AddRange(ranked);

        var kept = files[0];
        foreach (var file in files)
        {
            file.IsKept = ReferenceEquals(file, kept);
            // A hard link to the copy being kept shares its data, so deleting it frees nothing.
            file.IsSelected = !file.IsKept
                && file.ProtectionProvider is null
                && !file.InKeepFolder
                && !string.Equals(file.PhysicalId, kept.PhysicalId, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool TryReadFile<T>(Func<T> read, [MaybeNullWhen(false)] out T value)
    {
        try
        {
            value = read();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            value = default;
            return false;
        }
    }

    private static (string Hash, string? HardLinkId) HashFile(FileInfo file)
    {
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, FileOptions.SequentialScan);
        var hardLinkId = NativeMethods.TryGetHardLinkId(stream.SafeFileHandle);
        return (Convert.ToHexString(SHA256.HashData(stream)), hardLinkId);
    }

    private static string CreateFastFingerprint(FileInfo file)
    {
        var buffer = new byte[ChunkSize];
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, FileOptions.RandomAccess);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        // ReadExactly keeps reading until the block is full; a single Read can return less, especially on network shares.
        var length = stream.Length;
        var firstCount = (int)Math.Min(length, ChunkSize);
        stream.ReadExactly(buffer, 0, firstCount);
        hash.AppendData(buffer, 0, firstCount);
        if (length > ChunkSize)
        {
            stream.Seek(-ChunkSize, SeekOrigin.End);
            stream.ReadExactly(buffer, 0, ChunkSize);
            hash.AppendData(buffer, 0, ChunkSize);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private async Task<NamingRules> LoadNamingRulesAsync(NamingProvider provider, CancellationToken cancellationToken)
    {
        if (provider == NamingProvider.None)
        {
            return NamingRules.Off;
        }

        var configPath = configLocations.GetPath(provider);
        if (!File.Exists(configPath))
        {
            return NamingRules.Disabled(provider, $"no config.xml at {configPath}");
        }

        try
        {
            var config = XDocument.Load(configPath).Root;
            var port = config?.Element("Port")?.Value.Trim();
            var apiKey = config?.Element("ApiKey")?.Value.Trim();
            if (string.IsNullOrWhiteSpace(port) || string.IsNullOrWhiteSpace(apiKey))
            {
                return NamingRules.Disabled(provider, "config.xml has no port or API key");
            }

            var baseUrl = BuildBaseUrl(config?.Element("BindAddress")?.Value, port, config?.Element("UrlBase")?.Value);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(NamingRulesTimeout);

            using var naming = await GetJsonAsync($"{baseUrl}api/v3/config/naming", apiKey, timeout.Token);
            if (naming is null)
            {
                return NamingRules.Disabled(provider, $"{provider} refused the naming request");
            }

            var rules = naming.RootElement;
            if (!GetBoolean(rules, "renameMovies") && !GetBoolean(rules, "renameEpisodes") && !GetBoolean(rules, "renameScenes"))
            {
                return NamingRules.Disabled(provider, $"renaming is turned off in {provider}");
            }

            return new NamingRules(provider, true, null)
            {
                StandardMovieFormat = GetString(rules, "standardMovieFormat"),
                StandardEpisodeFormat = GetString(rules, "standardEpisodeFormat"),
                DailyEpisodeFormat = GetString(rules, "dailyEpisodeFormat"),
                StandardSceneFormat = GetString(rules, "standardSceneFormat"),
                RootFolders = await LoadRootFoldersAsync(baseUrl, apiKey, timeout.Token),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NamingRules.Disabled(provider, $"{provider} did not respond within {NamingRulesTimeout.TotalSeconds:0} seconds");
        }
        catch (HttpRequestException)
        {
            return NamingRules.Disabled(provider, $"{provider} is not running or could not be reached");
        }
        catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException or JsonException or UriFormatException or InvalidOperationException)
        {
            return NamingRules.Disabled(provider, $"config.xml or the {provider} response could not be read");
        }
    }

    private static string BuildBaseUrl(string? bindAddress, string port, string? urlBase)
    {
        var host = bindAddress?.Trim() is { Length: > 0 } address and not ("*" or "0.0.0.0" or "::" or "[::]") ? address : "localhost";
        if (host.Contains(':') && !host.StartsWith('['))
        {
            host = $"[{host}]";
        }

        var basePath = urlBase?.Trim().Trim('/') is { Length: > 0 } path ? $"{path}/" : string.Empty;
        return $"http://{host}:{port}/{basePath}";
    }

    private static async Task<IReadOnlyList<string>> LoadRootFoldersAsync(string baseUrl, string apiKey, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync($"{baseUrl}api/v3/rootfolder", apiKey, cancellationToken);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        // Only folders this PC can see are usable; a service in Docker reports paths like /movies that don't exist here.
        return document.RootElement.EnumerateArray()
            .Select(folder => GetString(folder, "path"))
            .Where(path => path.Length > 0 && Path.IsPathFullyQualified(path) && Directory.Exists(path))
            .Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
            .ToList();
    }

    private static async Task<JsonDocument?> GetJsonAsync(string url, string apiKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Api-Key", apiKey);
        using var response = await HttpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static bool IsManagedFile(string fullPath, NamingRules rules)
    {
        if (!rules.Enabled)
        {
            return false;
        }

        // When the service reports library folders this PC can see, only files inside them count as managed.
        // Otherwise fall back to the file name alone, which protects more files rather than fewer.
        if (rules.RootFolders.Count > 0 && !rules.RootFolders.Any(root => fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(fullPath);
        return rules.Provider switch
        {
            NamingProvider.Radarr => MatchesConfiguredName(name, rules.StandardMovieFormat, MoviePattern),
            NamingProvider.Whisparr => MatchesConfiguredName(name, rules.StandardMovieFormat, MoviePattern) || MatchesConfiguredName(name, rules.StandardSceneFormat, ScenePattern),
            NamingProvider.Sonarr => MatchesConfiguredName(name, rules.StandardEpisodeFormat, EpisodePattern) || MatchesConfiguredName(name, rules.DailyEpisodeFormat, DailyEpisodePattern),
            _ => false,
        };
    }

    private static bool MatchesConfiguredName(string fileName, string format, string defaultPattern)
    {
        if (string.IsNullOrWhiteSpace(format)) return false;
        var pattern = format.Contains("{Release Year}", StringComparison.OrdinalIgnoreCase) ? MoviePattern
            : format.Contains("{season", StringComparison.OrdinalIgnoreCase) ? EpisodePattern
            : format.Contains("{Air-Date}", StringComparison.OrdinalIgnoreCase) ? DailyEpisodePattern
            : format.Contains("{Scene CleanTitle}", StringComparison.OrdinalIgnoreCase) ? ScenePattern
            : defaultPattern;
        return Regex.IsMatch(fileName, pattern);
    }

    private static bool GetBoolean(JsonElement rules, string propertyName) => rules.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.True;
    private static string GetString(JsonElement rules, string propertyName) => rules.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private void FileGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs eventArgs)
    {
        // The file list sits inside the page's list and would otherwise swallow every wheel event.
        if (eventArgs.Handled || VisualTreeHelper.GetParent((DependencyObject)sender) is not UIElement parent)
        {
            return;
        }

        eventArgs.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(eventArgs.MouseDevice, eventArgs.Timestamp, eventArgs.Delta) { RoutedEvent = MouseWheelEvent, Source = sender });
    }

    /// <summary>
    /// Returns the groups with ticked copies, or null (after telling the user why) when nothing is ticked or
    /// some group has every copy ticked and so nothing left to keep.
    /// </summary>
    private List<DuplicateGroup>? GetGroupsWithSelection(string action)
    {
        var groupsWithSelection = DuplicateGroups.Where(group => group.Files.Any(file => file.IsSelected)).ToList();
        if (groupsWithSelection.Count == 0)
        {
            MessageBox.Show(this, $"Select one or more duplicate copies to {action}.", "Nothing selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        var fullySelected = groupsWithSelection.Where(group => group.Files.All(file => file.IsSelected)).Select(group => group.Name).ToList();
        if (fullySelected.Count > 0)
        {
            MessageBox.Show(this, $"Every copy is selected in {fullySelected.Count} group{(fullySelected.Count == 1 ? string.Empty : "s")}:\n\n{FormatList(fullySelected)}\n\nLeave at least one copy unticked in each group.", "Keep one copy", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        return groupsWithSelection;
    }

    private void HardLinkButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        if (GetGroupsWithSelection("replace with hard links") is not { } groupsWithSelection)
        {
            return;
        }

        // Pair each ticked copy with the first kept copy on the same link-capable volume; others are left alone.
        var volumes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var plan = new List<(DuplicateGroup Group, DuplicateFile File, DuplicateFile Target)>();
        var selectedCount = 0;
        foreach (var group in groupsWithSelection)
        {
            var kept = group.Files.Where(file => !file.IsSelected).ToList();
            foreach (var file in group.Files.Where(file => file.IsSelected))
            {
                selectedCount++;
                var volume = GetHardLinkVolume(file.FullPath, volumes);
                var target = volume is null ? null : kept.FirstOrDefault(candidate => string.Equals(GetHardLinkVolume(candidate.FullPath, volumes), volume, StringComparison.OrdinalIgnoreCase));
                if (target is not null && !string.Equals(target.PhysicalId, file.PhysicalId, StringComparison.OrdinalIgnoreCase))
                {
                    plan.Add((group, file, target));
                }
            }
        }

        var skippedCount = selectedCount - plan.Count;
        if (plan.Count == 0)
        {
            MessageBox.Show(this, $"None of the selected files can be replaced with a hard link. A hard link needs a kept copy on the same drive, and a drive that supports hard links (such as NTFS).", "Replace with hard links", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var message = $"Replace {plan.Count} selected file{(plan.Count == 1 ? string.Empty : "s")} with hard links to a kept copy?\n\n"
            + "Every path keeps working and the space of each separate copy is freed. Linked paths share one copy of the data, so changing the file through any of them changes all of them."
            + (skippedCount > 0 ? $"\n\n{skippedCount} other selected file{(skippedCount == 1 ? " has" : "s have")} no kept copy on the same drive, or {(skippedCount == 1 ? "is" : "are")} on a drive without hard links, and will be left alone." : string.Empty);
        if (MessageBox.Show(this, message, "Replace with hard links", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        var reclaimBefore = DuplicateGroups.Sum(group => group.ReclaimBytes);
        var linked = 0;
        var problems = new List<string>();
        foreach (var (group, file, target) in plan)
        {
            if (!IsUnchangedSinceScan(target))
            {
                problems.Add($"{file.FullPath}: the kept copy {target.FullPath} changed since the scan, so this file was left alone.");
                continue;
            }

            if (!IsUnchangedSinceScan(file))
            {
                problems.Add($"{file.FullPath}: changed since the scan, so it was left alone.");
                continue;
            }

            try
            {
                ReplaceWithHardLink(file.FullPath, target.FullPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{file.FullPath}: {exception.Message}");
                continue;
            }

            // The file is now the same data as the kept copy: give both (and the kept copy's existing links) one id.
            var oldTargetId = target.PhysicalId;
            var linkId = TryReadHardLinkId(target.FullPath) ?? $"linked:{oldTargetId}";
            foreach (var sameData in group.Files.Where(other => string.Equals(other.PhysicalId, oldTargetId, StringComparison.OrdinalIgnoreCase)))
            {
                sameData.PhysicalId = linkId;
            }

            group.Files[group.Files.IndexOf(file)] = new DuplicateFile
            {
                FullPath = file.FullPath,
                Name = file.Name,
                Directory = file.Directory,
                Length = target.Length,
                LastWriteTimeUtc = target.LastWriteTimeUtc,
                PhysicalId = linkId,
                SizeText = target.SizeText,
                ModifiedText = target.ModifiedText,
                ProtectionProvider = file.ProtectionProvider,
                InKeepFolder = file.InKeepFolder,
            };
            linked++;
        }

        var remainingGroups = DuplicateGroups
            .Select(group => DuplicateGroup.Create(group.Files.ToList()))
            .OfType<DuplicateGroup>()
            .ToList();
        ShowGroups(remainingGroups);

        var freed = reclaimBefore - DuplicateGroups.Sum(group => group.ReclaimBytes);
        StatusText.Text = $"Replaced {linked} file{(linked == 1 ? string.Empty : "s")} with hard links, freeing {FormatBytes(freed)}."
            + (problems.Count > 0 ? $" {problems.Count} could not be replaced." : string.Empty);
        if (problems.Count > 0)
        {
            MessageBox.Show(this, FormatList(problems), "Some files were not replaced", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Makes <paramref name="path"/> a hard link to <paramref name="targetPath"/>. The link is made under a temporary
    /// name first and then renamed over the file in one step, so the path never goes missing if something fails.
    /// </summary>
    private static void ReplaceWithHardLink(string path, string targetPath)
    {
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.dfm-link");
        NativeMethods.CreateHardLink(temporaryPath, targetPath);
        try
        {
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temporaryPath); } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static string? TryReadHardLinkId(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return NativeMethods.TryGetHardLinkId(handle);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        if (GetGroupsWithSelection("remove") is not { } groupsWithSelection)
        {
            return;
        }

        var selectedCount = groupsWithSelection.Sum(group => group.Files.Count(file => file.IsSelected));

        var deletePermanently = DeletePermanentlyCheckBox.IsChecked == true;
        var selectedFiles = groupsWithSelection.SelectMany(group => group.Files.Where(file => file.IsSelected)).ToList();
        var noRecycleBinCount = deletePermanently ? 0 : selectedFiles.Count(file => !HasRecycleBin(file.FullPath));
        var confirmation = MessageBox.Show(this, DescribeRemoval(selectedCount, deletePermanently, noRecycleBinCount), "Remove duplicates", MessageBoxButton.YesNo, deletePermanently || noRecycleBinCount > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        var owner = new WindowInteropHelper(this).Handle;
        var recycled = 0;
        var removed = 0;
        var problems = new List<string>();
        foreach (var group in groupsWithSelection)
        {
            if (!group.Files.Where(file => !file.IsSelected).Any(IsUnchangedSinceScan))
            {
                problems.Add($"{group.Name}: none of the copies being kept is unchanged since the scan, so nothing in this group was removed.");
                continue;
            }

            foreach (var file in group.Files.Where(file => file.IsSelected))
            {
                if (!File.Exists(file.FullPath))
                {
                    file.IsDeleted = true;
                    problems.Add($"{file.FullPath}: already gone.");
                    continue;
                }

                if (!IsUnchangedSinceScan(file))
                {
                    problems.Add($"{file.FullPath}: changed since the scan, so it was kept.");
                    continue;
                }

                if (!deletePermanently && HasRecycleBin(file.FullPath))
                {
                    var result = NativeMethods.MoveToRecycleBin(owner, file.FullPath);
                    if (result.WasDeclined)
                    {
                        problems.Add($"{file.FullPath}: can't go to the Recycle Bin and you chose not to delete it permanently, so it was kept.");
                    }
                    else if (!result.Succeeded || File.Exists(file.FullPath))
                    {
                        problems.Add($"{file.FullPath}: Windows could not move it to the Recycle Bin (error 0x{result.Error:X}).");
                    }
                    else
                    {
                        file.IsDeleted = true;
                        recycled++;
                        removed++;
                    }

                    continue;
                }

                try
                {
                    File.Delete(file.FullPath);
                    file.IsDeleted = true;
                    removed++;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    problems.Add($"{file.FullPath}: {exception.Message}");
                }
            }
        }

        var remainingGroups = DuplicateGroups
            .Select(group => DuplicateGroup.Create(group.Files.Where(file => !file.IsDeleted).ToList()))
            .OfType<DuplicateGroup>()
            .ToList();
        ShowGroups(remainingGroups);

        var permanentlyDeleted = removed - recycled;
        StatusText.Text = $"Removed {removed} duplicate file{(removed == 1 ? string.Empty : "s")}"
            + (recycled > 0 && permanentlyDeleted > 0 ? $" ({recycled} to the Recycle Bin, {permanentlyDeleted} deleted permanently)."
                : recycled > 0 ? " to the Recycle Bin."
                : removed > 0 ? " permanently."
                : ".")
            + (problems.Count > 0 ? $" {problems.Count} could not be removed." : string.Empty);
        if (problems.Count > 0)
        {
            MessageBox.Show(this, FormatList(problems), "Some files were not removed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DeletePermanentlyCheckBox_Changed(object sender, RoutedEventArgs eventArgs)
    {
        RemovalModeText.Text = DeletePermanentlyCheckBox.IsChecked == true
            ? "Files marked for removal are deleted permanently."
            : "Files marked for removal go to the Recycle Bin.";
    }

    private static string DescribeRemoval(int count, bool deletePermanently, int noRecycleBinCount)
    {
        var files = $"{count} selected file{(count == 1 ? string.Empty : "s")}";
        if (deletePermanently)
        {
            return $"Permanently delete {files}? This can't be undone.";
        }

        if (noRecycleBinCount == 0)
        {
            return $"Move {files} to the Recycle Bin?";
        }

        var allOfThem = noRecycleBinCount == count;
        var onDrivesWithout = $"{(allOfThem ? (count == 1 ? "It is" : "They are") : $"{noRecycleBinCount} of them {(noRecycleBinCount == 1 ? "is" : "are")}")} on a network or removable drive, which has no Recycle Bin";
        return $"Remove {files}?\n\n{onDrivesWithout}, so {(allOfThem ? (count == 1 ? "it" : "they") : (noRecycleBinCount == 1 ? "that one" : "those"))} will be deleted permanently. This can't be undone.";
    }

    /// <summary>Only local fixed drives have a Recycle Bin; network shares and removable drives delete permanently.</summary>
    private static bool HasRecycleBin(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            return new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsUnchangedSinceScan(DuplicateFile file)
    {
        var info = new FileInfo(file.FullPath);
        return info.Exists && info.Length == file.Length && info.LastWriteTimeUtc == file.LastWriteTimeUtc;
    }

    private static string FormatList(List<string> items, int limit = 10) =>
        string.Join("\n", items.Take(limit)) + (items.Count > limit ? $"\n…and {items.Count - limit} more" : string.Empty);

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        var units = new[] { "KB", "MB", "GB", "TB" };
        var exponent = Math.Min((int)Math.Floor(Math.Log(bytes, 1024)) - 1, units.Length - 1);
        return $"{bytes / Math.Pow(1024, exponent + 1):0.#} {units[exponent]}";
    }

    private sealed record HashedFile(FileInfo File, string PhysicalId);

    private sealed record ScanResult(List<DuplicateGroup> Groups, int SkippedFiles);
}

public sealed class DuplicateGroup
{
    public required string Name { get; init; }
    public required string Kind { get; init; }
    public required int Copies { get; init; }
    public required string Reclaim { get; init; }
    public required long ReclaimBytes { get; init; }
    public required List<DuplicateFile> Files { get; init; }

    /// <summary>Builds a group, or returns null when the files no longer hold two separate copies of the data.</summary>
    public static DuplicateGroup? Create(List<DuplicateFile> files)
    {
        var linkCounts = files.GroupBy(file => file.PhysicalId, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        if (files.Count < 2 || linkCounts.Count < 2)
        {
            return null;
        }

        foreach (var file in files)
        {
            file.IsHardLink = linkCounts[file.PhysicalId] > 1;
        }

        // Hard links share one copy of the data on disk, so only separate copies count towards space reclaimed.
        var reclaimBytes = files[0].Length * (linkCounts.Count - 1);
        var extension = Path.GetExtension(files[0].Name).TrimStart('.').ToUpperInvariant();
        return new DuplicateGroup
        {
            Name = files[0].Name,
            Kind = $"{(string.IsNullOrEmpty(extension) ? "File" : extension)} file",
            Copies = files.Count,
            Reclaim = MainWindow.FormatBytes(reclaimBytes),
            ReclaimBytes = reclaimBytes,
            Files = files,
        };
    }
}

public sealed class DuplicateFile
{
    public required string FullPath { get; init; }
    public required string Name { get; init; }
    public required string Directory { get; init; }
    public required long Length { get; init; }
    public required DateTime LastWriteTimeUtc { get; init; }
    /// <summary>Identifies the data on disk: hard links to the same file share it.</summary>
    public required string PhysicalId { get; set; }
    public required string SizeText { get; init; }
    public required string ModifiedText { get; init; }
    public string? ProtectionProvider { get; set; }
    public bool IsHardLink { get; set; }
    /// <summary>True for the copy the keep rules chose to keep.</summary>
    public bool IsKept { get; set; }
    /// <summary>True when the file is in one of the keep rules' always-keep folders.</summary>
    public bool InKeepFolder { get; set; }
    public string ProtectionStatus =>
        ProtectionProvider is not null ? $"{ProtectionProvider} managed"
        : InKeepFolder ? "Keep folder"
        : IsKept ? "Kept copy"
        : IsHardLink ? "Hard link"
        : "Review copy";
    public bool IsSelected { get; set; }
    public bool IsDeleted { get; set; }
}

public enum NamingProvider
{
    None,
    Whisparr,
    Radarr,
    Sonarr,
}

public sealed record NamingRules(NamingProvider Provider, bool Enabled, string? DisabledReason)
{
    public string StandardMovieFormat { get; init; } = string.Empty;
    public string StandardEpisodeFormat { get; init; } = string.Empty;
    public string DailyEpisodeFormat { get; init; } = string.Empty;
    public string StandardSceneFormat { get; init; } = string.Empty;
    public IReadOnlyList<string> RootFolders { get; init; } = [];
    public static NamingRules Off { get; } = new(NamingProvider.None, false, null);
    public static NamingRules Disabled(NamingProvider provider, string reason) => new(provider, false, reason);
    public string ProviderName => Provider.ToString();
}

public sealed record ScanSettings(string RootFolder, string? NamingProvider, string? WhisparrConfigPath, string? RadarrConfigPath, string? SonarrConfigPath, KeepRules? KeepRules = null)
{
    public static ScanSettings Default { get; } = new(string.Empty, null, null, null, null);
}

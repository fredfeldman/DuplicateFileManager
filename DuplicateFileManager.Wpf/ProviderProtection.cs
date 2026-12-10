using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DuplicateFileManager.Wpf;

public enum NamingProvider
{
    None,
    Whisparr,
    Radarr,
    Sonarr,
}

/// <summary>What one Whisparr, Radarr or Sonarr service reported, and how its files are recognised.</summary>
public sealed record NamingRules(NamingProvider Provider, bool Enabled, string? DisabledReason)
{
    private const string MoviePattern = @"^.+ \(\d{4}\)(?:[\s\-_.\[].*)?$";
    private const string EpisodePattern = @"^.+ - S\d{1,3}E\d{1,3}.*";
    private const string DailyEpisodePattern = @"^.+ - \d{4}[ ._-]\d{2}[ ._-]\d{2}.*";
    private const string ScenePattern = @"^.+ on \d{4}-\d{2}-\d{2} @ .+ - .+";

    public string StandardMovieFormat { get; init; } = string.Empty;
    public string StandardEpisodeFormat { get; init; } = string.Empty;
    public string DailyEpisodeFormat { get; init; } = string.Empty;
    public string StandardSceneFormat { get; init; } = string.Empty;
    /// <summary>The service's library folders that exist on this PC.</summary>
    public IReadOnlyList<string> RootFolders { get; init; } = [];
    /// <summary>Full paths of every file the service manages, or null when only file names can be matched.</summary>
    public IReadOnlySet<string>? LibraryFiles { get; init; }
    /// <summary>Why the actual file list isn't used, when it isn't.</summary>
    public string? LibraryNote { get; init; }

    public static NamingRules Disabled(NamingProvider provider, string reason) => new(provider, false, reason);
    public string ProviderName => Provider.ToString();

    public bool Manages(string fullPath)
    {
        if (!Enabled)
        {
            return false;
        }

        if (LibraryFiles is not null)
        {
            return LibraryFiles.Contains(fullPath);
        }

        // When the service reports library folders this PC can see, only files inside them count as managed.
        // Otherwise fall back to the file name alone, which protects more files rather than fewer.
        if (RootFolders.Count > 0 && !RootFolders.Any(root => fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(fullPath);
        return Provider switch
        {
            NamingProvider.Radarr => MatchesConfiguredName(name, StandardMovieFormat, MoviePattern),
            NamingProvider.Whisparr => MatchesConfiguredName(name, StandardMovieFormat, MoviePattern) || MatchesConfiguredName(name, StandardSceneFormat, ScenePattern),
            NamingProvider.Sonarr => MatchesConfiguredName(name, StandardEpisodeFormat, EpisodePattern) || MatchesConfiguredName(name, DailyEpisodeFormat, DailyEpisodePattern),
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

    /// <summary>One sentence for the status line.</summary>
    public string Describe() => !Enabled
        ? $"{ProviderName} protection was unavailable ({DisabledReason}), so none of its files were protected."
        : LibraryFiles is not null
            ? $"{ProviderName} protects its {LibraryFiles.Count:N0} library file{(LibraryFiles.Count == 1 ? string.Empty : "s")}."
            : $"{ProviderName} protects files named in its naming format{(RootFolders.Count > 0 ? " inside its library folders" : string.Empty)}{(LibraryNote is null ? string.Empty : $" ({LibraryNote})")}.";

    /// <summary>The result of Settings' Test connection button.</summary>
    public string DescribeTest() => !Enabled
        ? $"Protection won't work: {DisabledReason}."
        : LibraryFiles is not null
            ? $"Connected. Protection will use the actual library: {LibraryFiles.Count:N0} file{(LibraryFiles.Count == 1 ? string.Empty : "s")} in {RootFolders.Count} folder{(RootFolders.Count == 1 ? string.Empty : "s")} on this PC."
            : $"Connected, but {LibraryNote ?? "the file list wasn't available"}. Protection will match file names against the naming format instead.";
}

/// <summary>The protection from every naming provider that is turned on.</summary>
public sealed record Protection(IReadOnlyList<NamingRules> Providers)
{
    public static Protection Off { get; } = new([]);

    /// <summary>The name of the first provider that manages the file, or null when none does.</summary>
    public string? ManagedBy(string fullPath) => Providers.FirstOrDefault(rules => rules.Manages(fullPath))?.ProviderName;

    public bool AnyEnabled => Providers.Any(rules => rules.Enabled);

    /// <summary>For example "Radarr" or "Radarr or Sonarr".</summary>
    public string EnabledNames => string.Join(" or ", Providers.Where(rules => rules.Enabled).Select(rules => rules.ProviderName));

    public string Describe() => Providers.Count == 0
        ? "Naming protection is off."
        : string.Join(" ", Providers.Select(rules => rules.Describe()));
}

/// <summary>Reads each service's config.xml and asks its API what it manages.</summary>
public static class ProviderClient
{
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan LibraryTimeout = TimeSpan.FromSeconds(60);
    private static readonly HttpClient HttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task<Protection> LoadAsync(IEnumerable<NamingProvider> providers, AppConfigLocations locations, CancellationToken cancellationToken)
    {
        var rules = await Task.WhenAll(providers.Where(provider => provider != NamingProvider.None).Select(provider => LoadAsync(provider, locations.GetPath(provider), cancellationToken)));
        return new Protection(rules);
    }

    public static async Task<NamingRules> LoadAsync(NamingProvider provider, string configPath, CancellationToken cancellationToken)
    {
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
            timeout.CancelAfter(RequestTimeout);

            var (rootFolders, reportedFolders) = await LoadRootFoldersAsync(baseUrl, apiKey, timeout.Token);
            string? libraryNote = null;
            if (rootFolders.Count > 0)
            {
                // The actual file list beats guessing from names, but it only helps when its paths are paths on this PC.
                try
                {
                    using var libraryTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    libraryTimeout.CancelAfter(LibraryTimeout);
                    if (await LoadLibraryFilesAsync(provider, baseUrl, apiKey, libraryTimeout.Token) is { } libraryFiles)
                    {
                        return new NamingRules(provider, true, null) { RootFolders = rootFolders, LibraryFiles = libraryFiles };
                    }

                    libraryNote = $"{provider} didn't return its file list";
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    libraryNote = $"its file list took longer than {LibraryTimeout.TotalSeconds:0} seconds";
                }
                catch (Exception exception) when (exception is HttpRequestException or JsonException)
                {
                    libraryNote = "its file list could not be read";
                }
            }
            else if (reportedFolders > 0)
            {
                libraryNote = "its library folders aren't on this PC";
            }

            using var naming = await GetJsonAsync($"{baseUrl}api/v3/config/naming", apiKey, timeout.Token);
            if (naming is null)
            {
                return NamingRules.Disabled(provider, $"{provider} refused the request; check the API key");
            }

            var rules = naming.RootElement;
            if (!GetBoolean(rules, "renameMovies") && !GetBoolean(rules, "renameEpisodes") && !GetBoolean(rules, "renameScenes"))
            {
                return NamingRules.Disabled(provider, $"renaming is turned off in {provider}{(libraryNote is null ? string.Empty : $" and {libraryNote}")}");
            }

            return new NamingRules(provider, true, null)
            {
                StandardMovieFormat = GetString(rules, "standardMovieFormat"),
                StandardEpisodeFormat = GetString(rules, "standardEpisodeFormat"),
                DailyEpisodeFormat = GetString(rules, "dailyEpisodeFormat"),
                StandardSceneFormat = GetString(rules, "standardSceneFormat"),
                RootFolders = rootFolders,
                LibraryNote = libraryNote,
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NamingRules.Disabled(provider, $"{provider} did not respond within {RequestTimeout.TotalSeconds:0} seconds");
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

    /// <summary>Returns the library folders this PC can see, and how many folders the service reported in all.</summary>
    private static async Task<(IReadOnlyList<string> Local, int Reported)> LoadRootFoldersAsync(string baseUrl, string apiKey, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync($"{baseUrl}api/v3/rootfolder", apiKey, cancellationToken);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return ([], 0);
        }

        // Only folders this PC can see are usable; a service in Docker reports paths like /movies that don't exist here.
        var reported = document.RootElement.EnumerateArray().Select(folder => GetString(folder, "path")).Where(path => path.Length > 0).ToList();
        var local = reported
            .Where(path => Path.IsPathFullyQualified(path) && Directory.Exists(path))
            .Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
            .ToList();
        return (local, reported.Count);
    }

    /// <summary>
    /// Returns the full path of every file the service manages, or null when it won't list them.
    /// Radarr and Whisparr v3 list movies with their file; Sonarr and Whisparr v2 list files per series.
    /// </summary>
    private static async Task<IReadOnlySet<string>?> LoadLibraryFilesAsync(NamingProvider provider, string baseUrl, string apiKey, CancellationToken cancellationToken)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (provider is NamingProvider.Radarr or NamingProvider.Whisparr)
        {
            using var movies = await GetJsonAsync($"{baseUrl}api/v3/movie", apiKey, cancellationToken);
            if (movies?.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var movie in movies.RootElement.EnumerateArray())
                {
                    if (movie.ValueKind == JsonValueKind.Object && movie.TryGetProperty("movieFile", out var movieFile) && movieFile.ValueKind == JsonValueKind.Object)
                    {
                        AddPath(paths, GetString(movieFile, "path"));
                    }
                }

                return paths;
            }

            if (provider == NamingProvider.Radarr)
            {
                return null;
            }
        }

        using var series = await GetJsonAsync($"{baseUrl}api/v3/series", apiKey, cancellationToken);
        if (series?.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var seriesIds = series.RootElement.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number)
            .Select(item => item.GetProperty("id").GetInt32())
            .ToList();
        var complete = true;
        await Parallel.ForEachAsync(seriesIds, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, async (seriesId, token) =>
        {
            using var files = await GetJsonAsync($"{baseUrl}api/v3/episodefile?seriesId={seriesId}", apiKey, token);
            if (files?.RootElement.ValueKind != JsonValueKind.Array)
            {
                complete = false;
                return;
            }

            foreach (var file in files.RootElement.EnumerateArray())
            {
                lock (paths)
                {
                    AddPath(paths, GetString(file, "path"));
                }
            }
        });

        // A partial list would leave some library files unprotected, so use names instead.
        return complete ? paths : null;
    }

    private static void AddPath(HashSet<string> paths, string path)
    {
        if (path.Length > 0 && Path.IsPathFullyQualified(path))
        {
            paths.Add(Path.GetFullPath(path));
        }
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

    // TryGetProperty throws on anything but an object, so check first: an unexpected reply should read as "no value".
    private static bool GetBoolean(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.True;

    private static string GetString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
}

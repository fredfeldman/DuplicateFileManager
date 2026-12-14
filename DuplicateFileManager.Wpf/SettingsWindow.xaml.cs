using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DuplicateFileManager.Wpf;

public partial class SettingsWindow : Window
{
    public AppConfigLocations ConfigLocations { get; private set; }

    public SettingsWindow(AppConfigLocations configLocations)
    {
        InitializeComponent();
        ConfigLocations = configLocations;
        ShowConfigLocations();
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        var dialog = new OpenFileDialog { Title = "Choose config.xml", Filter = "XML files (*.xml)|*.xml|All files (*.*)|*.*", CheckFileExists = true };
        if (dialog.ShowDialog() != true || sender is not Button { Tag: string provider })
        {
            return;
        }

        ConfigLocations = provider switch
        {
            "Whisparr" => ConfigLocations with { WhisparrConfigPath = dialog.FileName },
            "Radarr" => ConfigLocations with { RadarrConfigPath = dialog.FileName },
            "Sonarr" => ConfigLocations with { SonarrConfigPath = dialog.FileName },
            _ => ConfigLocations,
        };
        ShowConfigLocations();
    }

    private void ResetButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is not Button { Tag: string provider }) return;
        ConfigLocations = provider switch
        {
            "Whisparr" => ConfigLocations with { WhisparrConfigPath = AppConfigLocations.Default.WhisparrConfigPath },
            "Radarr" => ConfigLocations with { RadarrConfigPath = AppConfigLocations.Default.RadarrConfigPath },
            "Sonarr" => ConfigLocations with { SonarrConfigPath = AppConfigLocations.Default.SonarrConfigPath },
            _ => ConfigLocations,
        };
        ShowConfigLocations();
    }

    /// <summary>Tries the config.xml currently shown, so a new path can be checked before saving it.</summary>
    private async void TestButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is not Button { Tag: string name } button || !Enum.TryParse<NamingProvider>(name, out var provider))
        {
            return;
        }

        var result = provider switch
        {
            NamingProvider.Radarr => RadarrTestText,
            NamingProvider.Sonarr => SonarrTestText,
            _ => WhisparrTestText,
        };
        button.IsEnabled = false;
        result.Foreground = (Brush)new BrushConverter().ConvertFrom("#647168")!;
        result.Text = "Testing...";
        try
        {
            var rules = await ProviderClient.LoadAsync(provider, ConfigLocations.GetPath(provider), CancellationToken.None);
            result.Foreground = (Brush)new BrushConverter().ConvertFrom(!rules.Enabled ? "#9A3E34" : rules.LibraryFiles is not null ? "#4E7A2E" : "#8A6A1E")!;
            result.Text = rules.DescribeTest();
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        DialogResult = false;
    }

    private void ShowConfigLocations()
    {
        WhisparrPathTextBox.Text = ConfigLocations.WhisparrConfigPath;
        RadarrPathTextBox.Text = ConfigLocations.RadarrConfigPath;
        SonarrPathTextBox.Text = ConfigLocations.SonarrConfigPath;

        // A result describes the path that was tested, so clear it once a path changes.
        WhisparrTestText.Text = RadarrTestText.Text = SonarrTestText.Text = string.Empty;
    }
}

public sealed record AppConfigLocations(string WhisparrConfigPath, string RadarrConfigPath, string SonarrConfigPath)
{
    public static AppConfigLocations Default { get; } = new(@"C:\ProgramData\Whisparr\config.xml", @"C:\ProgramData\Radarr\config.xml", @"C:\ProgramData\Sonarr\config.xml");

    public string GetPath(NamingProvider provider) => provider switch
    {
        NamingProvider.Whisparr => WhisparrConfigPath,
        NamingProvider.Radarr => RadarrConfigPath,
        NamingProvider.Sonarr => SonarrConfigPath,
        _ => string.Empty,
    };
}
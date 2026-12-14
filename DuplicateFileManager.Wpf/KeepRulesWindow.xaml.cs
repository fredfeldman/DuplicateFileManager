using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace DuplicateFileManager.Wpf;

public partial class KeepRulesWindow : Window
{
    private readonly ObservableCollection<string> keepFolders;
    private readonly ObservableCollection<string> removeFolders;
    private readonly string? initialFolder;

    public KeepRules Rules { get; private set; }

    public KeepRulesWindow(KeepRules rules, string? initialFolder)
    {
        InitializeComponent();
        Rules = rules;
        this.initialFolder = initialFolder;
        keepFolders = new ObservableCollection<string>(rules.AlwaysKeepFolders);
        removeFolders = new ObservableCollection<string>(rules.PreferRemoveFolders);
        KeepFoldersList.ItemsSource = keepFolders;
        RemoveFoldersList.ItemsSource = removeFolders;
        KeepNewestRadio.IsChecked = rules.Keep == KeepPreference.Newest;
        KeepOldestRadio.IsChecked = rules.Keep == KeepPreference.Oldest;
        KeepShortestPathRadio.IsChecked = rules.Keep == KeepPreference.ShortestPath;
        PreferManagedCheckBox.IsChecked = rules.PreferManaged;
    }

    private ObservableCollection<string> ListFor(object sender) =>
        sender is Button { Tag: "Remove" } ? removeFolders : keepFolders;

    private void AddFolderButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder", InitialDirectory = initialFolder ?? string.Empty, Multiselect = true };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var list = ListFor(sender);
        var other = ReferenceEquals(list, keepFolders) ? removeFolders : keepFolders;
        var conflicts = new List<string>();
        foreach (var folder in dialog.FolderNames)
        {
            if (other.Contains(folder, StringComparer.OrdinalIgnoreCase))
            {
                conflicts.Add(folder);
            }
            else if (!list.Contains(folder, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(folder);
            }
        }

        if (conflicts.Count > 0)
        {
            MessageBox.Show(this, $"{string.Join("\n", conflicts)}\n\n{(conflicts.Count == 1 ? "This folder is" : "These folders are")} already in the other list, so {(conflicts.Count == 1 ? "it was" : "they were")} not added. A folder can't be both kept and preferred for removal.", "Folder already listed", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void RemoveFolderButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        var listBox = sender is Button { Tag: "Remove" } ? RemoveFoldersList : KeepFoldersList;
        if (listBox.SelectedItem is string folder)
        {
            ListFor(sender).Remove(folder);
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        var keep = KeepOldestRadio.IsChecked == true ? KeepPreference.Oldest
            : KeepShortestPathRadio.IsChecked == true ? KeepPreference.ShortestPath
            : KeepPreference.Newest;
        Rules = new KeepRules(keep, PreferManagedCheckBox.IsChecked == true, keepFolders.ToList(), removeFolders.ToList());
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        DialogResult = false;
    }
}

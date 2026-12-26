using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace HolikLauncher;

public partial class SettingsWindow : Window
{
    public LauncherSettings Result { get; private set; }

    public SettingsWindow(LauncherSettings current)
    {
        InitializeComponent();
        Result = new LauncherSettings
        {
            RamMb = current.RamMb,
            JavaPath = current.JavaPath,
            FullScreen = current.FullScreen,
            HolikModBuildTag = current.HolikModBuildTag,
            AccountMode = current.AccountMode,
            OfflineUsername = current.OfflineUsername,
            LastMicrosoftUsername = current.LastMicrosoftUsername,
            SkipHolikMod = current.SkipHolikMod,
            SelectedMinecraftVersion = current.SelectedMinecraftVersion,
            SelectedLoaderType = current.SelectedLoaderType,
            SelectedLoaderVersion = current.SelectedLoaderVersion
        };

        RamComboBox.SelectedItem = RamComboBox.Items
            .Cast<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag?.ToString() == Result.RamMb.ToString())
            ?? RamComboBox.Items.Cast<ComboBoxItem>().FirstOrDefault(item => item.Tag?.ToString() == "4096");

        JavaPathTextBox.Text = Result.JavaPath;
        FullScreenCheckBox.IsChecked = Result.FullScreen;
    }

    private void BrowseJava_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выбери Java",
            Filter = "Java executable (javaw.exe;java.exe)|javaw.exe;java.exe|Все файлы (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true)
            JavaPathTextBox.Text = dialog.FileName;
    }

    private void AutoJava_Click(object sender, RoutedEventArgs e)
    {
        JavaPathTextBox.Clear();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (RamComboBox.SelectedItem is not ComboBoxItem ramItem
            || !int.TryParse(ramItem.Tag?.ToString(), out var ramMb)
            || ramMb < 1024)
        {
            MessageBox.Show(this, "Выбери допустимый объём оперативной памяти.",
                "Настройки", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var javaPath = JavaPathTextBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(javaPath))
        {
            if (!File.Exists(javaPath))
            {
                MessageBox.Show(this, "Указанный файл Java не найден.",
                    "Настройки Java", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var executableName = Path.GetFileName(javaPath);
            if (!executableName.Equals("java.exe", StringComparison.OrdinalIgnoreCase)
                && !executableName.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "Выбери файл java.exe или javaw.exe.",
                    "Настройки Java", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            javaPath = Path.GetFullPath(javaPath);
        }

        Result = new LauncherSettings
        {
            RamMb = ramMb,
            JavaPath = javaPath,
            FullScreen = FullScreenCheckBox.IsChecked == true,
            HolikModBuildTag = Result.HolikModBuildTag,
            AccountMode = Result.AccountMode,
            OfflineUsername = Result.OfflineUsername,
            LastMicrosoftUsername = Result.LastMicrosoftUsername,
            SkipHolikMod = Result.SkipHolikMod,
            SelectedMinecraftVersion = Result.SelectedMinecraftVersion,
            SelectedLoaderType = Result.SelectedLoaderType,
            SelectedLoaderVersion = Result.SelectedLoaderVersion
        };
        DialogResult = true;
    }
}

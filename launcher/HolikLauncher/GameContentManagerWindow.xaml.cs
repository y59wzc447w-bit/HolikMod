using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace HolikLauncher;

public partial class GameContentManagerWindow : Window
{
    private readonly GameContentManagerService _service;
    public ObservableCollection<string> ResourcePacks { get; } = new();
    public ObservableCollection<string> ShaderPacks { get; } = new();
    public ObservableCollection<GameWorldInfo> Worlds { get; } = new();

    public GameContentManagerWindow(string gameDirectory, string minecraftVersion, string loaderType)
    {
        InitializeComponent();
        _service = new GameContentManagerService(gameDirectory, minecraftVersion, loaderType);
        ContextText.Text = $"Minecraft {minecraftVersion} · {loaderType}";
        ResourcePacksListBox.ItemsSource = ResourcePacks;
        ShaderPacksListBox.ItemsSource = ShaderPacks;
        WorldsListBox.ItemsSource = Worlds;
        RefreshAll();
    }

    private void RefreshAll()
    {
        ResourcePacks.Clear();
        foreach (var item in _service.GetArchives("resourcepacks")) ResourcePacks.Add(item);
        ShaderPacks.Clear();
        foreach (var item in _service.GetArchives("shaderpacks")) ShaderPacks.Add(item);
        Worlds.Clear();
        foreach (var world in _service.GetWorlds()) Worlds.Add(world);
    }

    private void ImportArchive(string folderName, Action refresh)
    {
        var dialog = new OpenFileDialog { Title = "Выбери ZIP-архив", Filter = "ZIP (*.zip)|*.zip", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var name = _service.ImportPackArchive(folderName, dialog.FileName);
            refresh();
            StatusText.Text = $"Добавлено: {name}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Импорт архива", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RemoveArchive(string folderName, ListBox list, Action refresh)
    {
        if (list.SelectedItem is not string selected)
        {
            MessageBox.Show(this, "Сначала выбери архив.", "Контент игры", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show(this, $"Удалить «{selected}»?", "Удаление архива",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            _service.RemovePackArchive(folderName, selected);
            refresh();
            StatusText.Text = $"Удалено: {selected}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Удаление архива", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ImportResourcePack_Click(object sender, RoutedEventArgs e) => ImportArchive("resourcepacks", () => { ResourcePacks.Clear(); foreach (var p in _service.GetArchives("resourcepacks")) ResourcePacks.Add(p); });
    private void ImportShaderPack_Click(object sender, RoutedEventArgs e) => ImportArchive("shaderpacks", () => { ShaderPacks.Clear(); foreach (var p in _service.GetArchives("shaderpacks")) ShaderPacks.Add(p); });
    private void RemoveResourcePack_Click(object sender, RoutedEventArgs e) => RemoveArchive("resourcepacks", ResourcePacksListBox, () => { ResourcePacks.Clear(); foreach (var p in _service.GetArchives("resourcepacks")) ResourcePacks.Add(p); });
    private void RemoveShaderPack_Click(object sender, RoutedEventArgs e) => RemoveArchive("shaderpacks", ShaderPacksListBox, () => { ShaderPacks.Clear(); foreach (var p in _service.GetArchives("shaderpacks")) ShaderPacks.Add(p); });
    private void OpenResourcePackFolder_Click(object sender, RoutedEventArgs e) => _service.OpenFolder("resourcepacks");
    private void OpenShaderPackFolder_Click(object sender, RoutedEventArgs e) => _service.OpenFolder("shaderpacks");
    private void OpenWorldsFolder_Click(object sender, RoutedEventArgs e) => _service.OpenFolder("saves");
    private void OpenGameFolder_Click(object sender, RoutedEventArgs e) => _service.OpenFolder("");

    private void ImportWorld_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Импортировать мир Minecraft", Filter = "Архив мира (*.zip)|*.zip", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var name = _service.ImportWorld(dialog.FileName);
            RefreshAll();
            StatusText.Text = $"Импортирован мир: {name}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Импорт мира", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BackupWorld_Click(object sender, RoutedEventArgs e)
    {
        if (WorldsListBox.SelectedItem is not GameWorldInfo world)
        {
            MessageBox.Show(this, "Сначала выбери мир.", "Миры", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new SaveFileDialog { Title = "Создать резервную копию", Filter = "ZIP (*.zip)|*.zip", FileName = $"{world.Name}-backup.zip", DefaultExt = ".zip", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _service.BackupWorld(world.Name, dialog.FileName);
            StatusText.Text = "Резервная копия создана.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Резервная копия", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DeleteWorld_Click(object sender, RoutedEventArgs e)
    {
        if (WorldsListBox.SelectedItem is not GameWorldInfo world)
        {
            MessageBox.Show(this, "Сначала выбери мир.", "Миры", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show(this,
                $"Переместить мир «{world.Name}» в папку резервных копий?\n\nЕго папка не будет удалена безвозвратно.",
                "Удаление мира", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            var backup = _service.MoveWorldToBackup(world.Name);
            RefreshAll();
            StatusText.Text = $"Мир сохранён: {backup}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Удаление мира", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ExportPack_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Экспортировать сборку", Filter = "HolikPack (*.holikpack)|*.holikpack", FileName = $"HolikPack-{DateTime.Now:yyyyMMdd-HHmm}.holikpack", DefaultExt = ".holikpack", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var count = _service.ExportPack(dialog.FileName);
            StatusText.Text = $"Экспорт завершён. Файлов: {count:N0}";
            MessageBox.Show(this, $"Сборка экспортирована. Файлов: {count:N0}", "Экспорт", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Экспорт сборки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ImportPack_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Импортировать сборку", Filter = "HolikPack (*.holikpack)|*.holikpack|ZIP (*.zip)|*.zip", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        var choice = MessageBox.Show(this,
            "Заменять файлы с совпадающими именами?\n\nДа — заменить.\nНет — пропустить.",
            "Импорт сборки", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (choice == MessageBoxResult.Cancel) return;
        try
        {
            var result = _service.ImportPack(dialog.FileName, choice == MessageBoxResult.Yes);
            RefreshAll();
            StatusText.Text = $"Импорт завершён. Добавлено: {result.Imported}; пропущено: {result.Skipped}.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Импорт сборки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

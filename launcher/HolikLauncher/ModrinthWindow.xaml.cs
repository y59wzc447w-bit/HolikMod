using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace HolikLauncher;

public partial class ModrinthWindow : Window
{
    private readonly ModrinthService _modrinthService = new();
    private bool _busy;

    public ObservableCollection<ModrinthProject> Projects { get; } = new();
    public ObservableCollection<InstalledMod> InstalledMods { get; } = new();

    public ModrinthWindow()
    {
        InitializeComponent();
        DataContext = this;
        Loaded += async (_, _) =>
        {
            RefreshInstalledList();
            await SearchAsync();
        };
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        await SearchAsync();
    }

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        await SearchAsync();
    }

    private async Task SearchAsync()
    {
        if (_busy)
            return;

        SetBusy(true);
        StatusText.Text = "Ищем моды на Modrinth…";

        try
        {
            var results = await _modrinthService.SearchAsync(SearchBox.Text);
            Projects.Clear();
            foreach (var project in results)
                Projects.Add(project);

            StatusText.Text = results.Count == 0
                ? "Ничего не найдено. Попробуй другое название."
                : $"Найдено модов: {results.Count}";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не удалось загрузить каталог Modrinth";
            MessageBox.Show(this,
                "Ошибка поиска модов.\n\n" + ex.Message,
                "Modrinth",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button button
            || button.DataContext is not ModrinthProject project)
        {
            return;
        }

        SetBusy(true);
        StatusText.Text = $"Готовим {project.Title}…";

        try
        {
            await _modrinthService.InstallProjectAsync(
                project,
                message => Dispatcher.Invoke(() => StatusText.Text = message));

            RefreshInstalledList();
            StatusText.Text = $"{project.Title} установлен вместе с обязательными зависимостями.";
            MessageBox.Show(this,
                $"{project.Title} успешно установлен.\n\nПерезапусти Minecraft, если он уже запущен.",
                "Modrinth",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не удалось установить мод";
            MessageBox.Show(this,
                $"Не удалось установить {project.Title}.\n\n{ex.Message}",
                "Modrinth",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button button
            || button.DataContext is not InstalledMod mod)
        {
            return;
        }

        if (mod.IsProtected)
        {
            MessageBox.Show(this,
                "HolikMod и Fabric API нужны для основной сборки и защищены от удаления.",
                "Modrinth",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var answer = MessageBox.Show(this,
            $"Удалить мод «{mod.DisplayName}»?\n\n{mod.FileName}",
            "Удаление мода",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes)
            return;

        try
        {
            _modrinthService.RemoveMod(mod);
            RefreshInstalledList();
            StatusText.Text = $"Удалён: {mod.DisplayName}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Modrinth",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RefreshInstalled_Click(object sender, RoutedEventArgs e)
    {
        RefreshInstalledList();
        StatusText.Text = $"Установлено JAR-файлов: {InstalledMods.Count}";
    }

    private void RefreshInstalledList()
    {
        InstalledMods.Clear();
        foreach (var mod in _modrinthService.GetInstalledMods())
            InstalledMods.Add(mod);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        SearchBox.IsEnabled = !busy;
        SearchButton.IsEnabled = !busy;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

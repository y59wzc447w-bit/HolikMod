using System.Net.Http;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace HolikLauncher;

public partial class ModrinthWindow : Window
{
    private const int PageSize = 100;

    private readonly ModrinthService _modrinthService;
    private readonly string _loaderType;
    private readonly string _minecraftVersion;
    private readonly string _profileId;
    private int _nextOffset;
    private int _totalHits;
    private bool _busy;

    public ObservableCollection<ModrinthProject> Projects { get; } = new();
    public ObservableCollection<InstalledMod> InstalledMods { get; } = new();

    public ModrinthWindow(string loaderType, string minecraftVersion, string profileId, string gameDirectory)
    {
        _loaderType = loaderType;
        _minecraftVersion = minecraftVersion;
        _profileId = profileId;
        _modrinthService = new ModrinthService(loaderType, minecraftVersion, profileId, gameDirectory);

        InitializeComponent();
        CatalogDescriptionText.Text = $"Каталог модов {loaderType} • Minecraft {minecraftVersion}";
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

    private async void LoadMore_Click(object sender, RoutedEventArgs e)
    {
        await SearchAsync(loadMore: true);
    }

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        await SearchAsync();
    }

    private async Task SearchAsync(bool loadMore = false)
    {
        if (_busy)
            return;

        if (loadMore && _nextOffset >= _totalHits)
            return;

        SetBusy(true);
        StatusText.Text = loadMore
            ? "Загружаем следующую страницу Modrinth…"
            : "Ищем моды на Modrinth…";

        try
        {
            var offset = loadMore ? _nextOffset : 0;
            var sort = (SortComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "downloads";
            var page = await _modrinthService.SearchAsync(SearchBox.Text, offset, sort);

            if (!loadMore)
            {
                Projects.Clear();
                _nextOffset = 0;
            }

            var existingIds = Projects
                .Select(project => project.ProjectId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var project in page.Projects)
            {
                if (existingIds.Add(project.ProjectId))
                    Projects.Add(project);
            }

            _totalHits = page.TotalHits;
            _nextOffset = Math.Max(page.Offset + page.Limit, offset + page.Limit);

            PageInfoText.Text = $"Показано {Projects.Count:N0} из {_totalHits:N0} модов · до {PageSize} за страницу";
            EmptyResultsText.Visibility = Projects.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;

            LoadMoreButton.Visibility = _nextOffset < _totalHits
                ? Visibility.Visible
                : Visibility.Collapsed;

            StatusText.Text = page.TotalHits == 0
                ? "Ничего не найдено. Попробуй другое название."
                : loadMore
                    ? $"Загружено ещё {page.Projects.Count:N0} модов."
                    : $"Найдено модов: {_totalHits:N0}. Загружено: {Projects.Count:N0}.";
        }
        catch (HttpRequestException ex)
        {
            StatusText.Text = "Не удалось связаться с Modrinth";
            MessageBox.Show(this,
                "Modrinth временно недоступен или соединение прервано. Проверь интернет и повтори попытку.\n\n"
                + ex.Message,
                "Modrinth",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (TaskCanceledException)
        {
            StatusText.Text = "Запрос к Modrinth был прерван по тайм-ауту.";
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
        catch (HttpRequestException ex)
        {
            StatusText.Text = "Не удалось скачать мод";
            MessageBox.Show(this,
                "Не удалось связаться с Modrinth/CDN. Проверь интернет и повтори попытку.\n\n"
                + ex.Message,
                "Modrinth",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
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
                "Этот файл является обязательной частью текущей сборки и защищён от удаления.",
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

        InstalledCountText.Text = $"Установлено модов: {InstalledMods.Count:N0}";
        EmptyInstalledText.Visibility = InstalledMods.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        SearchBox.IsEnabled = !busy;
        SearchButton.IsEnabled = !busy;
        SortComboBox.IsEnabled = !busy;
        LoadMoreButton.IsEnabled = !busy && _nextOffset < _totalHits;
        ProjectsListBox.IsEnabled = !busy;
        InstalledListBox.IsEnabled = !busy;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

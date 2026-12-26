using System.Windows;
using System.Windows.Controls;

namespace HolikLauncher;

public partial class MainWindow : Window
{
    private readonly LauncherService _launcherService = new();
    private readonly LauncherUpdateService _updateService = new();
    private CancellationTokenSource? _installCancellation;
    private bool _busy;
    private bool _updateCheckRunning;
    private bool _loaderVersionsLoading;

    public MainWindow()
    {
        InitializeComponent();
        LauncherVersionText.Text = $"v{_updateService.CurrentVersion}";
        UpdateStatusText.Text = "Автопроверка при запуске";
        Loaded += MainWindow_Loaded;
        UpdateLoaderDescription();
        Closed += (_, _) => _updateService.Dispose();
        AccountModeCombo.SelectionChanged += AccountMode_SelectionChanged;
        UpdateAccountModeUi();

        _launcherService.StatusChanged += message =>
            Dispatcher.Invoke(() => StatusText.Text = message);

        _launcherService.ProgressChanged += value =>
            Dispatcher.Invoke(() =>
            {
                DownloadProgress.Value = Math.Clamp(value, 0, 100);
                ProgressLabel.Text = $"{DownloadProgress.Value:0}%";
            });
    }

    private void AccountMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_busy)
            return;

        _launcherService.ClearSession();
        AccountText.Text = "Не выполнен вход";
        UpdatePlayButtonState();
        UpdateAccountModeUi();
        StatusText.Text = AccountModeCombo.SelectedIndex == 1
            ? "Оффлайн-профиль: только для серверов online-mode=false"
            : "Войди через Microsoft для серверов online-mode=true";
        ProgressLabel.Text = "Выбери аккаунт";
    }

    private void UpdateAccountModeUi()
    {
        var offlineMode = AccountModeCombo.SelectedIndex == 1;
        AccountText.Visibility = offlineMode ? Visibility.Collapsed : Visibility.Visible;
        OfflineUsernameBox.Visibility = offlineMode ? Visibility.Visible : Visibility.Collapsed;
        LoginButton.Content = offlineMode ? "ВЫБРАТЬ НИК" : "ВОЙТИ MICROSOFT";
        LoginButton.ToolTip = offlineMode
            ? "Создать оффлайн-профиль для сервера online-mode=false"
            : "Войти через Microsoft";
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        SetBusy(true, AccountModeCombo.SelectedIndex == 1
            ? "Выбираем оффлайн-профиль…"
            : "Открываем безопасный вход Microsoft…");

        try
        {
            if (AccountModeCombo.SelectedIndex == 1)
            {
                var username = _launcherService.SelectOfflineAccount(OfflineUsernameBox.Text);
                AccountText.Text = $"Оффлайн: {username}";
                StatusText.Text = "Оффлайн-профиль выбран";
                ProgressLabel.Text = "Только серверы online-mode=false";
            }
            else
            {
                var username = await _launcherService.LoginAsync();
                AccountText.Text = username;
                StatusText.Text = "Аккаунт Microsoft подключён";
                ProgressLabel.Text = "Можно запускать HolikMod";
            }

            UpdatePlayButtonState();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "Не удалось выбрать аккаунт.\n\n" + ex.Message,
                "Аккаунт HolikLauncher",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            StatusText.Text = "Не удалось выбрать аккаунт";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        if (RamComboBox.SelectedItem is not ComboBoxItem ramItem
            || !int.TryParse(ramItem.Tag?.ToString(), out var ramMb))
        {
            ramMb = 4096;
        }

        var loaderType = (ModLoaderComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        var loaderVersion = (ModLoaderVersionComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()
                            ?? (ModLoaderVersionComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString();

        if (string.IsNullOrWhiteSpace(loaderType) || string.IsNullOrWhiteSpace(loaderVersion))
        {
            MessageBox.Show(this,
                "Сначала выбери загрузчик и его версию.",
                "HolikLauncher",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _installCancellation = new CancellationTokenSource();
        SetBusy(true, $"Подготавливаем Minecraft {loaderType} {loaderVersion}…", allowCancel: true);
        DownloadProgress.Value = 0;

        try
        {
            await _launcherService.InstallAndLaunchAsync(
                ramMb, loaderType, loaderVersion, _installCancellation.Token);
            StatusText.Text = "Minecraft запущен!";
            ProgressLabel.Text = $"Minecraft 1.21.11 · {loaderType} {loaderVersion}";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Установка отменена";
            ProgressLabel.Text = "Можно запустить установку снова";
            CancelButton.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "Не удалось установить или запустить Minecraft.\n\n" + ex.Message,
                "HolikLauncher",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            StatusText.Text = "Ошибка установки или запуска";
            ProgressLabel.Text = "Подробности показаны в окне ошибки";
        }
        finally
        {
            _installCancellation.Dispose();
            _installCancellation = null;
            SetBusy(false);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_installCancellation is null)
            return;

        CancelButton.IsEnabled = false;
        StatusText.Text = "Отменяем текущую операцию…";
        _installCancellation.Cancel();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= MainWindow_Loaded;
        await LoadLoaderVersionsAsync();
        await CheckForUpdatesAsync(interactive: false);
    }

    private async void ModLoader_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _busy || _loaderVersionsLoading)
            return;

        UpdateLoaderDescription();
        await LoadLoaderVersionsAsync();
    }

    private async Task LoadLoaderVersionsAsync()
    {
        if (_busy || ModLoaderComboBox.SelectedItem is not ComboBoxItem selected)
            return;

        var loaderType = selected.Tag?.ToString() ?? selected.Content?.ToString() ?? "Fabric";
        _loaderVersionsLoading = true;
        ModLoaderVersionComboBox.Items.Clear();
        ModLoaderVersionComboBox.IsEnabled = false;
        ModLoaderNoteText.Text = $"Получаем доступные версии {loaderType} для Minecraft 1.21.11…";
        UpdatePlayButtonState();

        try
        {
            var versions = await _launcherService.GetLoaderVersionsAsync(loaderType);
            foreach (var version in versions)
            {
                ModLoaderVersionComboBox.Items.Add(new ComboBoxItem
                {
                    Content = version,
                    Tag = version
                });
            }

            if (ModLoaderVersionComboBox.Items.Count > 0)
                ModLoaderVersionComboBox.SelectedIndex = 0;
            else
                ModLoaderNoteText.Text = $"Для {loaderType} пока нет доступных версий Minecraft 1.21.11.";
        }
        catch (Exception ex)
        {
            ModLoaderNoteText.Text = $"Не удалось получить версии {loaderType}.";
            MessageBox.Show(this,
                $"Не удалось загрузить список версий {loaderType}.\n\n{ex.Message}",
                "Версии загрузчика",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _loaderVersionsLoading = false;
            ModLoaderVersionComboBox.IsEnabled = ModLoaderVersionComboBox.Items.Count > 0;
            UpdateLoaderDescription();
            UpdatePlayButtonState();
        }
    }

    private void UpdateLoaderDescription()
    {
        var loaderType = (ModLoaderComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()
                         ?? "Fabric";

        ModLoaderNoteText.Text = loaderType.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
            ? "HolikMod, Fabric API и встроенный Graphene Browser работают с Fabric."
            : $"{loaderType}: отдельная папка игры. HolikMod пока доступен только на Fabric.";

        PlayButton.Content = loaderType.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
            ? "УСТАНОВИТЬ HOLIKMOD И ИГРАТЬ  →"
            : $"УСТАНОВИТЬ {loaderType.ToUpperInvariant()} И ИГРАТЬ  →";
    }

    private void UpdatePlayButtonState()
    {
        PlayButton.IsEnabled = !_busy
                               && _launcherService.IsAuthenticated
                               && ModLoaderVersionComboBox.SelectedItem is ComboBoxItem;
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesAsync(interactive: true);
    }

    private async Task CheckForUpdatesAsync(bool interactive)
    {
        if (_busy || _updateCheckRunning)
            return;

        _updateCheckRunning = true;
        CheckUpdatesButton.IsEnabled = false;
        UpdateStatusText.Text = "Проверяем GitHub Releases…";

        try
        {
            var update = await _updateService.CheckForUpdateAsync();
            if (update is null)
            {
                UpdateStatusText.Text = "Установлена последняя версия";
                if (interactive)
                {
                    MessageBox.Show(this,
                        $"У тебя уже установлена последняя версия HolikLauncher ({_updateService.CurrentVersion}).",
                        "Обновления HolikLauncher",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }

                return;
            }

            UpdateStatusText.Text = $"Доступна версия {update.Version}";
            var answer = MessageBox.Show(this,
                $"Доступна новая версия HolikLauncher: {update.Version}.\n"
                + $"Текущая версия: {_updateService.CurrentVersion}.\n\n"
                + "Скачать обновление и перезапустить лаунчер сейчас?",
                "Доступно обновление",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (answer != MessageBoxResult.Yes)
            {
                UpdateStatusText.Text = "Обновление отложено";
                return;
            }

            CheckUpdatesButton.Content = "СКАЧИВАЕМ…";
            UpdateStatusText.Text = "Скачиваем и проверяем SHA-256…";
            await _updateService.DownloadAndRestartAsync(update);

            UpdateStatusText.Text = "Устанавливаем обновление и перезапускаем…";
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = "Не удалось проверить или установить обновление";
            if (interactive)
            {
                MessageBox.Show(this,
                    "Не удалось обновить HolikLauncher.\n\n" + ex.Message,
                    "Ошибка обновления",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        finally
        {
            _updateCheckRunning = false;
            CheckUpdatesButton.Content = "ПРОВЕРИТЬ";
            CheckUpdatesButton.IsEnabled = !_busy;
        }
    }

    private void Modrinth_Click(object sender, RoutedEventArgs e)
    {
        var loaderType = (ModLoaderComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()
                         ?? "Fabric";
        var gameDirectory = _launcherService.GetGameDirectoryForLoader(loaderType);
        var window = new ModrinthWindow(loaderType, gameDirectory) { Owner = this };
        window.ShowDialog();
    }

    private void SetBusy(bool busy, string? status = null, bool allowCancel = false)
    {
        _busy = busy;
        LoginButton.IsEnabled = !busy;
        AccountModeCombo.IsEnabled = !busy;
        OfflineUsernameBox.IsEnabled = !busy;
        ModLoaderComboBox.IsEnabled = !busy;
        ModLoaderVersionComboBox.IsEnabled = !busy && ModLoaderVersionComboBox.Items.Count > 0;
        UpdatePlayButtonState();
        CancelButton.Visibility = allowCancel ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy && allowCancel;
        CheckUpdatesButton.IsEnabled = !busy && !_updateCheckRunning;

        if (status is not null)
            StatusText.Text = status;
    }
}

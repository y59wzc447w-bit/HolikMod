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

    public MainWindow()
    {
        InitializeComponent();
        LauncherVersionText.Text = $"v{_updateService.CurrentVersion}";
        UpdateStatusText.Text = "Автопроверка при запуске";
        Loaded += MainWindow_Loaded;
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
        PlayButton.IsEnabled = false;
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

            PlayButton.IsEnabled = true;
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

        if (RamComboBox.SelectedItem is not ComboBoxItem selected
            || !int.TryParse(selected.Tag?.ToString(), out var ramMb))
        {
            ramMb = 4096;
        }

        _installCancellation = new CancellationTokenSource();
        SetBusy(true, "Подготавливаем Minecraft 1.21.11…", allowCancel: true);
        DownloadProgress.Value = 0;

        try
        {
            await _launcherService.InstallAndLaunchAsync(ramMb, _installCancellation.Token);
            StatusText.Text = "Minecraft запущен!";
            ProgressLabel.Text = "Приятной игры ✦";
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
        await CheckForUpdatesAsync(interactive: false);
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
        var window = new ModrinthWindow { Owner = this };
        window.ShowDialog();
    }

    private void SetBusy(bool busy, string? status = null, bool allowCancel = false)
    {
        _busy = busy;
        LoginButton.IsEnabled = !busy;
        AccountModeCombo.IsEnabled = !busy;
        OfflineUsernameBox.IsEnabled = !busy;
        PlayButton.IsEnabled = !busy && _launcherService.IsAuthenticated;
        CancelButton.Visibility = allowCancel ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy && allowCancel;
        CheckUpdatesButton.IsEnabled = !busy && !_updateCheckRunning;

        if (status is not null)
            StatusText.Text = status;
    }
}

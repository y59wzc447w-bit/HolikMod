using System.Windows;
using System.Windows.Controls;

namespace HolikLauncher;

public partial class MainWindow : Window
{
    private readonly LauncherService _launcherService = new();
    private readonly LauncherUpdateService _updateService = new();
    private readonly LauncherProfileStore _profileStore = new();
    private CancellationTokenSource? _installCancellation;
    private bool _busy;
    private bool _updateCheckRunning;
    private bool _loaderVersionsLoading;
    private bool _minecraftVersionsLoading;
    private bool _profilesLoading;

    public MainWindow()
    {
        InitializeComponent();
        LauncherVersionText.Text = $"v{_updateService.CurrentVersion}";
        FooterVersionText.Text = $"HolikLauncher v{_updateService.CurrentVersion}";
        UpdateStatusText.Text = "Автопроверка при запуске";
        Loaded += MainWindow_Loaded;
        UpdateLoaderDescription();
        Closed += (_, _) => _updateService.Dispose();
        AccountModeCombo.SelectionChanged += AccountMode_SelectionChanged;
        ProfileComboBox.SelectionChanged += Profile_SelectionChanged;
        ModLoaderVersionComboBox.SelectionChanged += (_, _) =>
        {
            if (!_profilesLoading && !_loaderVersionsLoading)
                SaveActiveProfileFromUi();
        };
        PopulateProfiles();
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
        var minecraftVersion = (GameVersionComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()
                               ?? (GameVersionComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString();

        if (string.IsNullOrWhiteSpace(minecraftVersion)
            || string.IsNullOrWhiteSpace(loaderType)
            || string.IsNullOrWhiteSpace(loaderVersion))
        {
            MessageBox.Show(this,
                "Сначала выбери версию Minecraft, загрузчик и его версию.",
                "HolikLauncher",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _installCancellation = new CancellationTokenSource();
        SetBusy(true, $"Подготавливаем Minecraft {minecraftVersion} · {loaderType} {loaderVersion}…", allowCancel: true);
        DownloadProgress.Value = 0;

        try
        {
            var profileId = _profileStore.ActiveProfile.Id;
            var skipHolikMod = SkipHolikModCheckBox.IsChecked == true;
            await _launcherService.InstallAndLaunchAsync(
                ramMb, loaderType, loaderVersion, minecraftVersion, profileId,
                _installCancellation.Token, skipHolikMod: skipHolikMod);
            StatusText.Text = "Minecraft запущен!";
            ProgressLabel.Text = $"Minecraft {minecraftVersion} · {loaderType} {loaderVersion}";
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
        await LoadMinecraftVersionsAsync();
        await ApplyActiveProfileAsync(_profileStore.ActiveProfile);
        await CheckForUpdatesAsync(interactive: false);
    }

    private async void GameVersion_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _busy || _minecraftVersionsLoading || _profilesLoading)
            return;

        UpdateLoaderDescription();
        ShowHolikModCompatibilityWarning();
        await LoadLoaderVersionsAsync();
        SaveActiveProfileFromUi();
    }

    private async Task LoadMinecraftVersionsAsync()
    {
        _minecraftVersionsLoading = true;
        GameVersionComboBox.Items.Clear();
        GameVersionComboBox.IsEnabled = false;
        ModLoaderVersionComboBox.Items.Clear();
        ModLoaderVersionComboBox.IsEnabled = false;
        ModLoaderNoteText.Text = "Получаем список официальных версий Minecraft…";
        UpdatePlayButtonState();

        try
        {
            var versions = await _launcherService.GetMinecraftVersionsAsync();
            foreach (var version in versions)
            {
                GameVersionComboBox.Items.Add(new ComboBoxItem
                {
                    Content = version,
                    Tag = version
                });
            }

            if (GameVersionComboBox.Items.Count == 0)
                throw new InvalidOperationException("Официальный манифест Mojang не вернул релизные версии.");

            GameVersionComboBox.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            // Keep the saved game version selectable if Mojang's manifest is unavailable.
            if (GameVersionComboBox.Items.Count == 0)
            {
                var fallbackVersion = string.IsNullOrWhiteSpace(_profileStore.ActiveProfile.MinecraftVersion)
                    ? "1.21.11"
                    : _profileStore.ActiveProfile.MinecraftVersion;
                GameVersionComboBox.Items.Add(new ComboBoxItem
                {
                    Content = fallbackVersion,
                    Tag = fallbackVersion
                });
                GameVersionComboBox.SelectedIndex = 0;
            }

            ModLoaderNoteText.Text =
                $"Не удалось получить список версий Minecraft. Доступна версия профиля: {GetSelectedValue(GameVersionComboBox)}.";
            MessageBox.Show(this,
                "Не удалось загрузить полный список версий Minecraft с серверов Mojang. "
                + "Сохранённая версия профиля оставлена доступной.\n\n"
                + ex.Message,
                "Версии Minecraft",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _minecraftVersionsLoading = false;
            GameVersionComboBox.IsEnabled = GameVersionComboBox.Items.Count > 0;
            UpdateLoaderDescription();
            UpdatePlayButtonState();
        }
    }

    private async void ModLoader_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _busy || _loaderVersionsLoading || _profilesLoading)
            return;

        UpdateLoaderDescription();
        ShowHolikModCompatibilityWarning();
        await LoadLoaderVersionsAsync();
        SaveActiveProfileFromUi();
    }

    private async Task LoadLoaderVersionsAsync(string? preferredVersion = null)
    {
        if (_busy || ModLoaderComboBox.SelectedItem is not ComboBoxItem selected)
            return;

        if (GameVersionComboBox.SelectedItem is not ComboBoxItem gameItem)
            return;

        var loaderType = selected.Tag?.ToString() ?? selected.Content?.ToString() ?? "Fabric";
        var minecraftVersion = gameItem.Tag?.ToString() ?? gameItem.Content?.ToString() ?? "";
        _loaderVersionsLoading = true;
        ModLoaderVersionComboBox.Items.Clear();
        ModLoaderVersionComboBox.IsEnabled = false;
        ModLoaderNoteText.Text = $"Получаем версии {loaderType} для Minecraft {minecraftVersion}…";
        UpdatePlayButtonState();

        try
        {
            var profileId = _profileStore.ActiveProfile.Id;
            var versions = await _launcherService.GetLoaderVersionsAsync(loaderType, minecraftVersion, profileId);
            foreach (var version in versions)
            {
                ModLoaderVersionComboBox.Items.Add(new ComboBoxItem
                {
                    Content = version,
                    Tag = version
                });
            }

            if (ModLoaderVersionComboBox.Items.Count > 0)
            {
                var preferredIndex = string.IsNullOrWhiteSpace(preferredVersion)
                    ? -1
                    : ModLoaderVersionComboBox.Items
                        .Cast<ComboBoxItem>()
                        .ToList()
                        .FindIndex(item => string.Equals(
                            item.Tag?.ToString(), preferredVersion, StringComparison.OrdinalIgnoreCase));
                ModLoaderVersionComboBox.SelectedIndex = preferredIndex >= 0 ? preferredIndex : 0;
            }
            else
                ModLoaderNoteText.Text = $"Для {loaderType} нет доступных версий Minecraft {minecraftVersion}.";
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
            if (!_profilesLoading)
                SaveActiveProfileFromUi();
        }
    }

    private void PopulateProfiles(string? selectProfileId = null)
    {
        _profilesLoading = true;
        ProfileComboBox.Items.Clear();
        foreach (var profile in _profileStore.Profiles)
        {
            ProfileComboBox.Items.Add(new ComboBoxItem
            {
                Content = profile.Name,
                Tag = profile.Id
            });
        }

        var targetId = selectProfileId ?? _profileStore.ActiveProfile.Id;
        var selected = ProfileComboBox.Items
            .Cast<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(
                item.Tag?.ToString(), targetId, StringComparison.OrdinalIgnoreCase));
        ProfileComboBox.SelectedItem = selected ?? ProfileComboBox.Items.Cast<ComboBoxItem>().FirstOrDefault();
        _profilesLoading = false;
    }

    private async void Profile_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_profilesLoading || !IsLoaded || _busy
            || ProfileComboBox.SelectedItem is not ComboBoxItem selected)
            return;

        var id = selected.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(id))
            return;

        _profileStore.SetActive(id);
        await ApplyActiveProfileAsync(_profileStore.ActiveProfile);
    }

    private async Task ApplyActiveProfileAsync(LauncherProfile profile)
    {
        _profilesLoading = true;
        try
        {
            var gameIndex = GameVersionComboBox.Items
                .Cast<ComboBoxItem>()
                .ToList()
                .FindIndex(item => string.Equals(
                    item.Tag?.ToString(), profile.MinecraftVersion, StringComparison.OrdinalIgnoreCase));
            if (gameIndex < 0)
            {
                gameIndex = GameVersionComboBox.Items
                    .Cast<ComboBoxItem>()
                    .ToList()
                    .FindIndex(item => item.Tag?.ToString() == "1.21.11");
            }
            if (gameIndex < 0 && GameVersionComboBox.Items.Count > 0)
                gameIndex = 0;

            if (gameIndex >= 0)
                GameVersionComboBox.SelectedIndex = gameIndex;

            var loaderIndex = ModLoaderComboBox.Items
                .Cast<ComboBoxItem>()
                .ToList()
                .FindIndex(item => string.Equals(
                    item.Tag?.ToString(), profile.LoaderType, StringComparison.OrdinalIgnoreCase));
            ModLoaderComboBox.SelectedIndex = loaderIndex >= 0 ? loaderIndex : 0;
            UpdateLoaderDescription();
        }
        finally
        {
            _profilesLoading = false;
        }

        await LoadLoaderVersionsAsync(profile.LoaderVersion);
    }

    private void SaveActiveProfileFromUi()
    {
        if (_profilesLoading || _loaderVersionsLoading
            || GameVersionComboBox.SelectedItem is not ComboBoxItem gameItem
            || ModLoaderComboBox.SelectedItem is not ComboBoxItem loaderItem
            || ModLoaderVersionComboBox.SelectedItem is not ComboBoxItem loaderVersionItem)
            return;

        var minecraftVersion = gameItem.Tag?.ToString() ?? gameItem.Content?.ToString() ?? "1.21.11";
        var loaderType = loaderItem.Tag?.ToString() ?? loaderItem.Content?.ToString() ?? "Fabric";
        var loaderVersion = loaderVersionItem.Tag?.ToString() ?? loaderVersionItem.Content?.ToString() ?? "";
        _profileStore.UpdateActive(minecraftVersion, loaderType, loaderVersion);
    }

    private async void CreateProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var suggestedName = $"Профиль {_profileStore.Profiles.Count + 1}";
        var name = Microsoft.VisualBasic.Interaction.InputBox(
            "Введи название нового игрового профиля (2–24 символа).",
            "Создать профиль",
            suggestedName).Trim();

        if (name.Length == 0)
            return;

        if (name.Length < 2 || name.Length > 24)
        {
            MessageBox.Show(this, "Название должно содержать от 2 до 24 символов.",
                "Профили", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            SaveActiveProfileFromUi();
            var profile = _profileStore.Create(
                name,
                GetSelectedValue(GameVersionComboBox) ?? "1.21.11",
                GetSelectedValue(ModLoaderComboBox) ?? "Fabric",
                GetSelectedValue(ModLoaderVersionComboBox) ?? "");
            PopulateProfiles(profile.Id);
            _profileStore.SetActive(profile.Id);
            await ApplyActiveProfileAsync(profile);
            StatusText.Text = $"Создан профиль «{profile.Name}».";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Профили",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var profile = _profileStore.ActiveProfile;
        if (profile.Id == LauncherProfileStore.DefaultProfileId)
        {
            MessageBox.Show(this,
                "Основной профиль нельзя удалить. Создай и удали дополнительные профили.",
                "Профили", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MessageBox.Show(this,
            $"Удалить профиль «{profile.Name}» из списка?\n\nФайлы игры, миры и моды останутся на диске.",
            "Удаление профиля",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        _profileStore.DeleteActive();
        PopulateProfiles();
        await ApplyActiveProfileAsync(_profileStore.ActiveProfile);
        StatusText.Text = $"Профиль «{profile.Name}» удалён из списка. Файлы сохранены.";
    }

    private static string? GetSelectedValue(ComboBox comboBox)
    {
        return (comboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()
               ?? (comboBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
    }

    private void SkipHolikMod_Changed(object sender, RoutedEventArgs e)
    {
        UpdateLoaderDescription();
    }

    private void ShowHolikModCompatibilityWarning()
    {
        if (SkipHolikModCheckBox.IsChecked == true)
            return;

        var loaderType = GetSelectedValue(ModLoaderComboBox) ?? "Fabric";
        var minecraftVersion = GetSelectedValue(GameVersionComboBox) ?? "1.21.11";
        var isHolikModCompatible = loaderType.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
                                  && minecraftVersion.Equals("1.21.11", StringComparison.OrdinalIgnoreCase);
        if (isHolikModCompatible)
            return;

        MessageBox.Show(this,
            $"Выбрана конфигурация Minecraft {minecraftVersion} · {loaderType}.\n\n"
            + "HolikMod поддерживает только Minecraft 1.21.11 с Fabric. "
            + "На выбранной конфигурации HolikMod и его функции работать не будут. "
            + "Будет установлена обычная сборка выбранной версии.\n\n"
            + "Чтобы продолжить без HolikMod, включи галочку «Не устанавливать HolikMod».",
            "HolikMod не поддерживается",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void UpdateLoaderDescription()
    {
        var skipHolikMod = SkipHolikModCheckBox.IsChecked == true;
        var loaderType = (ModLoaderComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()
                         ?? "Fabric";
        var minecraftVersion = (GameVersionComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()
                               ?? "1.21.11";
        var isHolikModCompatible = loaderType.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
                                  && minecraftVersion.Equals("1.21.11", StringComparison.OrdinalIgnoreCase);

        ModLoaderNoteText.Text = isHolikModCompatible
            ? skipHolikMod
                ? "HolikMod пропущен. Minecraft, Fabric и Fabric API будут установлены без него."
                : "HolikMod, Fabric API и встроенный Graphene Browser доступны для этой сборки."
            : loaderType.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
                ? $"Чистый Fabric для Minecraft {minecraftVersion}. HolikMod пока доступен только для 1.21.11."
                : $"{loaderType} для Minecraft {minecraftVersion}. HolikMod пока доступен только на Fabric 1.21.11.";

        PlayButton.Content = isHolikModCompatible && !skipHolikMod
            ? "УСТАНОВИТЬ HOLIKMOD И ИГРАТЬ  →"
            : $"УСТАНОВИТЬ {loaderType.ToUpperInvariant()} И ИГРАТЬ  →";
    }

    private void UpdatePlayButtonState()
    {
        PlayButton.IsEnabled = !_busy
                               && _launcherService.IsAuthenticated
                               && GameVersionComboBox.SelectedItem is ComboBoxItem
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
        var minecraftVersion = (GameVersionComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()
                               ?? "1.21.11";
        var profileId = _profileStore.ActiveProfile.Id;
        var gameDirectory = _launcherService.GetGameDirectoryForLoader(loaderType, minecraftVersion, profileId);
        var window = new ModrinthWindow(loaderType, minecraftVersion, profileId, gameDirectory) { Owner = this };
        window.ShowDialog();
    }

    private void SetBusy(bool busy, string? status = null, bool allowCancel = false)
    {
        _busy = busy;
        LoginButton.IsEnabled = !busy;
        AccountModeCombo.IsEnabled = !busy;
        OfflineUsernameBox.IsEnabled = !busy;
        ProfileComboBox.IsEnabled = !busy;
        GameVersionComboBox.IsEnabled = !busy && GameVersionComboBox.Items.Count > 0;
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

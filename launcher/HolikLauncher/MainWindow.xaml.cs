using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HolikLauncher;

public partial class MainWindow : Window
{
    private readonly LauncherService _launcherService = new();
    private readonly LauncherUpdateService _updateService = new();
    private readonly LauncherProfileStore _profileStore = new();
    private readonly LauncherSettingsStore _settingsStore = new();
    private CancellationTokenSource? _installCancellation;
    private bool _busy;
    private bool _updateCheckRunning;
    private bool _loaderVersionsLoading;
    private bool _minecraftVersionsLoading;
    private bool _profilesLoading;
    private bool _holikModBuildsLoading;
    private IReadOnlyList<HolikModBuildInfo> _holikModBuilds = Array.Empty<HolikModBuildInfo>();
    private bool _restoringSettings;

    public MainWindow()
    {
        InitializeComponent();

        _restoringSettings = true;
        AccountModeCombo.SelectedIndex = string.Equals(
            _settingsStore.Current.AccountMode, "Offline", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        OfflineUsernameBox.Text = _settingsStore.Current.OfflineUsername;
        SkipHolikModCheckBox.IsChecked = _settingsStore.Current.SkipHolikMod;
        _restoringSettings = false;

        LauncherVersionText.Text = $"v{_updateService.CurrentVersion}";
        FooterVersionText.Text = $"HolikLauncher v{_updateService.CurrentVersion}";
        UpdateStatusText.Text = "Автопроверка при запуске";
        Loaded += MainWindow_Loaded;
        UpdateLoaderDescription();
        Closed += (_, _) => _updateService.Dispose();
        AccountModeCombo.SelectionChanged += AccountMode_SelectionChanged;
        OfflineUsernameBox.TextChanged += OfflineUsername_TextChanged;
        ModLoaderVersionComboBox.SelectionChanged += (_, _) =>
        {
            if (!_profilesLoading && !_loaderVersionsLoading)
                SaveActiveProfileFromUi();
        };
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

    private void HolikModTitlePanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not FrameworkElement panel || panel.ActualWidth <= 0)
            return;

        var availableWidth = Math.Min(panel.ActualWidth, HolikModTitleTextBlock.MaxWidth);
        if (availableWidth <= 0)
            return;

        var typeface = new Typeface(
            HolikModTitleTextBlock.FontFamily,
            HolikModTitleTextBlock.FontStyle,
            HolikModTitleTextBlock.FontWeight,
            HolikModTitleTextBlock.FontStretch);

        var measuredText = new FormattedText(
            HolikModTitleTextBlock.Text ?? "HOLIKMOD",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            typeface,
            1,
            HolikModTitleTextBlock.Foreground,
            VisualTreeHelper.GetDpi(HolikModTitleTextBlock).PixelsPerDip);

        // Fill 92% of the real available width while preserving the original font proportions.
        var fittedFontSize = availableWidth * 0.92 / Math.Max(1, measuredText.Width);
        HolikModTitleTextBlock.FontSize = Math.Clamp(fittedFontSize, 20, 110);
    }

    private async void AccountMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_busy || _restoringSettings)
            return;

        _launcherService.ClearSession();
        SavePersistentUiState();
        AccountText.Text = "Не выполнен вход";
        UpdatePlayButtonState();
        UpdateAccountModeUi();

        if (AccountModeCombo.SelectedIndex == 1)
        {
            TryRestoreOfflineAccount();
            StatusText.Text = _launcherService.IsAuthenticated
                ? "Оффлайн-профиль восстановлен"
                : "Укажи ник и нажми «Выбрать ник»";
            ProgressLabel.Text = "Только серверы online-mode=false";
        }
        else
        {
            StatusText.Text = "Проверяем сохранённый аккаунт Microsoft…";
            ProgressLabel.Text = "Пробуем восстановить последний вход";
            var username = await _launcherService.TryRestoreMicrosoftSessionAsync();
            if (!string.IsNullOrWhiteSpace(username))
            {
                _settingsStore.Current.LastMicrosoftUsername = username;
                _settingsStore.Save(_settingsStore.Current);
                AccountText.Text = username;
                StatusText.Text = "Аккаунт Microsoft восстановлен";
                ProgressLabel.Text = "Можно запускать Minecraft";
            }
            else
            {
                StatusText.Text = "Войди через Microsoft";
                ProgressLabel.Text = "Сохранённый вход недоступен";
            }
        }

        UpdatePlayButtonState();
    }

    private void OfflineUsername_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_restoringSettings)
            SavePersistentUiState();
    }

    private void SavePersistentUiState()
    {
        if (_restoringSettings)
            return;

        var settings = _settingsStore.Current;
        settings.AccountMode = AccountModeCombo.SelectedIndex == 1 ? "Offline" : "Microsoft";
        settings.OfflineUsername = OfflineUsernameBox.Text.Trim();
        settings.SkipHolikMod = SkipHolikModCheckBox.IsChecked == true;
        _settingsStore.Save(settings);
    }

    private void TryRestoreOfflineAccount()
    {
        var username = OfflineUsernameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(username))
            return;

        try
        {
            var restored = _launcherService.SelectOfflineAccount(username);
            AccountText.Text = $"Оффлайн: {restored}";
        }
        catch
        {
            _launcherService.ClearSession();
            AccountText.Text = "Нужно выбрать ник";
        }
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
                SavePersistentUiState();
                StatusText.Text = "Оффлайн-профиль выбран";
                ProgressLabel.Text = "Только серверы online-mode=false";
            }
            else
            {
                var username = await _launcherService.LoginAsync();
                _settingsStore.Current.LastMicrosoftUsername = username;
                SavePersistentUiState();
                _settingsStore.Save(_settingsStore.Current);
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

        var ramMb = _settingsStore.Current.RamMb;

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
            var selectedBuildTag = GetSelectedValue(HolikModBuildComboBox);
            await _launcherService.InstallAndLaunchAsync(
                ramMb, loaderType, loaderVersion, minecraftVersion, profileId,
                _installCancellation.Token,
                skipHolikMod: skipHolikMod,
                javaPath: _settingsStore.Current.JavaPath,
                fullScreen: _settingsStore.Current.FullScreen,
                holikModBuildTag: skipHolikMod ? null : selectedBuildTag);
            StatusText.Text = "Minecraft запущен!";
            ProgressLabel.Text = $"Minecraft {minecraftVersion} · {loaderType} {loaderVersion}";
            UpdateInstallButtonState();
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

    private async void HolikModAction_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var loaderType = GetSelectedValue(ModLoaderComboBox) ?? "Fabric";
        var minecraftVersion = GetSelectedValue(GameVersionComboBox) ?? "1.21.11";
        if (!loaderType.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
            || !minecraftVersion.Equals("1.21.11", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this,
                "HolikMod доступен только в профиле Fabric для Minecraft 1.21.11.",
                "HolikMod",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var gameDirectory = _launcherService.GetGameDirectoryForLoader(
            loaderType, minecraftVersion, _profileStore.ActiveProfile.Id);
        if (!_launcherService.IsHolikModInstalled(gameDirectory))
        {
            UpdateInstallButtonState();
            return;
        }

        var latestBuild = _holikModBuilds.FirstOrDefault();
        var updateAvailable = _launcherService.IsHolikModUpdateAvailable(gameDirectory, latestBuild);
        if (updateAvailable && latestBuild is not null)
        {
            var answer = MessageBox.Show(this,
                $"Доступна новая сборка HolikMod: {latestBuild.DisplayName}.\n\n"
                + "Скачать и заменить установленный HolikMod? Minecraft должен быть закрыт.",
                "Обновление HolikMod",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (answer != MessageBoxResult.Yes)
                return;

            _installCancellation = new CancellationTokenSource();
            SetBusy(true, $"Обновляем HolikMod до {latestBuild.DisplayName}…", allowCancel: true);
            DownloadProgress.Value = 0;
            try
            {
                await _launcherService.UpdateHolikModToLatestAsync(
                    gameDirectory, _installCancellation.Token);

                SkipHolikModCheckBox.IsChecked = false;
                SavePersistentUiState();

                var latestIndex = HolikModBuildComboBox.Items
                    .Cast<ComboBoxItem>()
                    .ToList()
                    .FindIndex(item => string.Equals(
                        item.Tag?.ToString(), latestBuild.TagName, StringComparison.OrdinalIgnoreCase));
                if (latestIndex >= 0)
                    HolikModBuildComboBox.SelectedIndex = latestIndex;

                _settingsStore.Current.HolikModBuildTag = latestBuild.TagName;
                _settingsStore.Save(_settingsStore.Current);
                HolikModBuildInfoText.Text = $"Установлена последняя сборка: {latestBuild.DisplayName}.";
                StatusText.Text = "HolikMod обновлён";
                ProgressLabel.Text = "Новая версия установлена. Запусти Minecraft.";
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Обновление HolikMod отменено";
                ProgressLabel.Text = "Можно повторить обновление.";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "Не удалось обновить HolikMod. Проверь подключение и закрой Minecraft.\n\n" + ex.Message,
                    "Ошибка обновления HolikMod",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                StatusText.Text = "Не удалось обновить HolikMod";
                ProgressLabel.Text = "Старая сборка сохранена, если загрузка не завершилась.";
            }
            finally
            {
                _installCancellation.Dispose();
                _installCancellation = null;
                SetBusy(false);
                UpdateInstallButtonState();
            }

            return;
        }

        var removeAnswer = MessageBox.Show(this,
            "Удалить только файлы HolikMod из выбранного профиля?\n\n"
            + "Minecraft, Fabric API, Graphene и остальные моды останутся на месте. "
            + "Автоматическая установка HolikMod будет отключена. "
            + "Для полного эффекта закрой Minecraft перед удалением.",
            "Удалить HolikMod",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (removeAnswer != MessageBoxResult.Yes)
            return;

        try
        {
            var removedCount = _launcherService.RemoveHolikMod(gameDirectory);

            SkipHolikModCheckBox.IsChecked = true;
            SavePersistentUiState();
            UpdateLoaderDescription();
            UpdateInstallButtonState();

            StatusText.Text = removedCount > 0
                ? "HolikMod удалён"
                : "Файлы HolikMod не найдены";
            ProgressLabel.Text = removedCount > 0
                ? $"Удалено файлов: {removedCount}. Остальные моды сохранены."
                : "Другие файлы лаунчер не изменял.";
            HolikModBuildInfoText.Text = "HolikMod удалён. Автоматическая установка отключена.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "Не удалось удалить HolikMod. Закрой Minecraft и повтори попытку.\n\n" + ex.Message,
                "Ошибка удаления HolikMod",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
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

        if (AccountModeCombo.SelectedIndex == 1)
        {
            TryRestoreOfflineAccount();
            if (_launcherService.IsAuthenticated)
            {
                StatusText.Text = "Оффлайн-профиль восстановлен";
                ProgressLabel.Text = "Только серверы online-mode=false";
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(_settingsStore.Current.LastMicrosoftUsername))
                AccountText.Text = $"Проверяем: {_settingsStore.Current.LastMicrosoftUsername}";
            var restoredUsername = await _launcherService.TryRestoreMicrosoftSessionAsync();
            if (!string.IsNullOrWhiteSpace(restoredUsername))
            {
                _settingsStore.Current.LastMicrosoftUsername = restoredUsername;
                _settingsStore.Save(_settingsStore.Current);
                AccountText.Text = restoredUsername;
                StatusText.Text = "Аккаунт Microsoft восстановлен";
                ProgressLabel.Text = "Можно запускать Minecraft";
            }
            else
            {
                AccountText.Text = "Не выполнен вход";
                StatusText.Text = "Войди через Microsoft";
                ProgressLabel.Text = "Последний аккаунт будет проверен после входа";
            }
        }

        UpdatePlayButtonState();
        await LoadMinecraftVersionsAsync();
        await ApplyActiveProfileAsync(_profileStore.ActiveProfile);
        await LoadHolikModBuildsAsync();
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
                $"Не удалось получить список версий Minecraft. Доступна сохранённая версия: {GetSelectedValue(GameVersionComboBox)}.";
            MessageBox.Show(this,
                "Не удалось загрузить полный список версий Minecraft с серверов Mojang. "
                + "Сохранённая версия Minecraft оставлена доступной.\n\n"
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
                    .FindIndex(item => string.Equals(
                        item.Tag?.ToString(),
                        _settingsStore.Current.SelectedMinecraftVersion,
                        StringComparison.OrdinalIgnoreCase));
            }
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

            var preferredLoader = string.IsNullOrWhiteSpace(profile.LoaderType)
                ? _settingsStore.Current.SelectedLoaderType
                : profile.LoaderType;
            var loaderIndex = ModLoaderComboBox.Items
                .Cast<ComboBoxItem>()
                .ToList()
                .FindIndex(item => string.Equals(
                    item.Tag?.ToString(), preferredLoader, StringComparison.OrdinalIgnoreCase));
            ModLoaderComboBox.SelectedIndex = loaderIndex >= 0 ? loaderIndex : 0;
            UpdateLoaderDescription();
        }
        finally
        {
            _profilesLoading = false;
        }

        var preferredLoaderVersion = string.IsNullOrWhiteSpace(profile.LoaderVersion)
            ? _settingsStore.Current.SelectedLoaderVersion
            : profile.LoaderVersion;
        await LoadLoaderVersionsAsync(preferredLoaderVersion);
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

        var profile = _profileStore.ActiveProfile;
        if (!string.Equals(profile.MinecraftVersion, minecraftVersion, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(profile.LoaderType, loaderType, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(profile.LoaderVersion, loaderVersion, StringComparison.OrdinalIgnoreCase))
        {
            _profileStore.UpdateActive(minecraftVersion, loaderType, loaderVersion);
        }

        var settings = _settingsStore.Current;
        if (!string.Equals(settings.SelectedMinecraftVersion, minecraftVersion, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(settings.SelectedLoaderType, loaderType, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(settings.SelectedLoaderVersion, loaderVersion, StringComparison.OrdinalIgnoreCase))
        {
            settings.SelectedMinecraftVersion = minecraftVersion;
            settings.SelectedLoaderType = loaderType;
            settings.SelectedLoaderVersion = loaderVersion;
            _settingsStore.Save(settings);
        }
    }

    private static string? GetSelectedValue(ComboBox comboBox)
    {
        return (comboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()
               ?? (comboBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
    }

    private void SkipHolikMod_Changed(object sender, RoutedEventArgs e)
    {
        UpdateLoaderDescription();
        SavePersistentUiState();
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

        var selectedBuild = GetSelectedValue(HolikModBuildComboBox);
        if (isHolikModCompatible && !skipHolikMod && selectedBuild is not null)
            HolikModBuildInfoText.Text = $"Выбрана {selectedBuild}. Она установится при запуске.";

        UpdateInstallButtonState();
        UpdateHolikModBuildControls();
    }

    private void UpdateInstallButtonState()
    {
        var loaderType = GetSelectedValue(ModLoaderComboBox);
        var minecraftVersion = GetSelectedValue(GameVersionComboBox);
        if (string.IsNullOrWhiteSpace(loaderType) || string.IsNullOrWhiteSpace(minecraftVersion))
        {
            PlayButton.Content = "УСТАНОВИТЬ И ИГРАТЬ  →";
            HolikModActionButton.Visibility = Visibility.Collapsed;
            HolikModActionButton.IsEnabled = false;
            return;
        }

        var gameDirectory = _launcherService.GetGameDirectoryForLoader(
            loaderType, minecraftVersion, _profileStore.ActiveProfile.Id);
        var gameVersionInstalled = _launcherService.IsMinecraftVersionInstalled(
            gameDirectory, minecraftVersion);

        var compatibleWithHolikMod = loaderType.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
                                      && minecraftVersion.Equals("1.21.11", StringComparison.OrdinalIgnoreCase);
        var holikModInstalled = compatibleWithHolikMod
                                && _launcherService.IsHolikModInstalled(gameDirectory);

        PlayButton.Content = gameVersionInstalled
            ? "ЗАПУСТИТЬ  →"
            : compatibleWithHolikMod && SkipHolikModCheckBox.IsChecked != true
                ? "УСТАНОВИТЬ HOLIKMOD И ИГРАТЬ  →"
                : $"УСТАНОВИТЬ {loaderType.ToUpperInvariant()} И ИГРАТЬ  →";

        var latestBuild = _holikModBuilds.FirstOrDefault();
        var updateAvailable = holikModInstalled
                              && _launcherService.IsHolikModUpdateAvailable(gameDirectory, latestBuild);

        HolikModActionButton.Visibility = holikModInstalled
            ? Visibility.Visible
            : Visibility.Collapsed;
        HolikModActionButton.Content = updateAvailable
            ? "ОБНОВИТЬ HOLIKMOD"
            : "УДАЛИТЬ HOLIKMOD";
        HolikModActionButton.IsEnabled = !_busy && holikModInstalled;
        HolikModActionButton.ToolTip = updateAvailable && latestBuild is not null
            ? $"Доступна новая сборка: {latestBuild.DisplayName}"
            : "Удалить только HolikMod, не затрагивая остальные моды.";

        if (compatibleWithHolikMod && updateAvailable && latestBuild is not null)
            HolikModBuildInfoText.Text = $"Доступно обновление HolikMod: {latestBuild.DisplayName}.";
        else if (compatibleWithHolikMod && holikModInstalled)
            HolikModBuildInfoText.Text = "HolikMod установлен. Доступно удаление.";
    }

    private void UpdateHolikModBuildControls()
    {
        var loaderType = GetSelectedValue(ModLoaderComboBox) ?? "Fabric";
        var minecraftVersion = GetSelectedValue(GameVersionComboBox) ?? "1.21.11";
        var compatible = loaderType.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
                         && minecraftVersion.Equals("1.21.11", StringComparison.OrdinalIgnoreCase);
        var enabled = !_busy && !_holikModBuildsLoading && compatible
                      && SkipHolikModCheckBox.IsChecked != true
                      && HolikModBuildComboBox.Items.Count > 0;
        HolikModBuildComboBox.IsEnabled = enabled;
        RefreshHolikModBuildsButton.IsEnabled = !_busy && !_holikModBuildsLoading;
    }

    private async Task LoadHolikModBuildsAsync(bool showError = false)
    {
        _holikModBuildsLoading = true;
        HolikModBuildComboBox.Items.Clear();
        HolikModBuildComboBox.IsEnabled = false;
        RefreshHolikModBuildsButton.IsEnabled = false;
        HolikModBuildInfoText.Text = "Загружаем опубликованные сборки HolikMod…";

        try
        {
            var builds = await _launcherService.GetHolikModBuildsAsync();
            _holikModBuilds = builds;
            foreach (var build in builds)
            {
                HolikModBuildComboBox.Items.Add(new ComboBoxItem
                {
                    Content = build.DisplayName,
                    Tag = build.TagName
                });
            }

            if (HolikModBuildComboBox.Items.Count == 0)
                throw new InvalidDataException("В релизах GitHub не найдено сборок HolikMod с JAR-файлом.");

            var savedTag = _settingsStore.Current.HolikModBuildTag;
            var savedIndex = HolikModBuildComboBox.Items.Cast<ComboBoxItem>()
                .ToList()
                .FindIndex(item => string.Equals(
                    item.Tag?.ToString(), savedTag, StringComparison.OrdinalIgnoreCase));
            HolikModBuildComboBox.SelectedIndex = savedIndex >= 0 ? savedIndex : 0;
            SaveSelectedHolikModBuild();
        }
        catch (Exception ex)
        {
            HolikModBuildInfoText.Text = "Не удалось загрузить список сборок. Можно повторить запрос.";
            if (showError)
            {
                MessageBox.Show(this,
                    "Не удалось загрузить сборки HolikMod с GitHub.\n\n" + ex.Message,
                    "Сборки HolikMod", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            _holikModBuildsLoading = false;
            UpdateHolikModBuildControls();
            UpdateLoaderDescription();
            UpdatePlayButtonState();
        }
    }

    private void SaveSelectedHolikModBuild()
    {
        if (HolikModBuildComboBox.SelectedItem is not ComboBoxItem selected
            || string.IsNullOrWhiteSpace(selected.Tag?.ToString()))
            return;

        _settingsStore.Current.HolikModBuildTag = selected.Tag.ToString()!;
        _settingsStore.Save(_settingsStore.Current);
        HolikModBuildInfoText.Text = $"{selected.Content} будет установлена при следующем запуске.";
    }

    private void HolikModBuild_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_holikModBuildsLoading)
            return;
        SaveSelectedHolikModBuild();
    }

    private async void RefreshHolikModBuilds_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _holikModBuildsLoading)
            return;
        await LoadHolikModBuildsAsync(showError: true);
    }

    private void UpdatePlayButtonState()
    {
        PlayButton.IsEnabled = !_busy
                               && _launcherService.IsAuthenticated
                               && GameVersionComboBox.SelectedItem is ComboBoxItem
                               && ModLoaderVersionComboBox.SelectedItem is ComboBoxItem;
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var window = new SettingsWindow(_settingsStore.Current) { Owner = this };
        if (window.ShowDialog() == true)
        {
            _settingsStore.Save(window.Result);
            StatusText.Text = "Настройки сохранены";
            ProgressLabel.Text = $"RAM: {_settingsStore.Current.RamMb / 1024.0:0.#} ГБ · Java: "
                                 + (string.IsNullOrWhiteSpace(_settingsStore.Current.JavaPath)
                                     ? "автоматически"
                                     : "выбрана вручную");
        }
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

    private void ContentTools_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var loaderType = GetSelectedValue(ModLoaderComboBox) ?? "Fabric";
        var minecraftVersion = GetSelectedValue(GameVersionComboBox) ?? "1.21.11";
        var profileId = _profileStore.ActiveProfile.Id;
        var gameDirectory = _launcherService.GetGameDirectoryForLoader(loaderType, minecraftVersion, profileId);
        var window = new GameContentManagerWindow(gameDirectory, minecraftVersion, loaderType) { Owner = this };
        window.ShowDialog();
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
        SettingsButton.IsEnabled = !busy;
        AccountModeCombo.IsEnabled = !busy;
        OfflineUsernameBox.IsEnabled = !busy;
        GameVersionComboBox.IsEnabled = !busy && GameVersionComboBox.Items.Count > 0;
        ModLoaderComboBox.IsEnabled = !busy;
        ModLoaderVersionComboBox.IsEnabled = !busy && ModLoaderVersionComboBox.Items.Count > 0;
        UpdateHolikModBuildControls();
        UpdateInstallButtonState();
        UpdatePlayButtonState();
        CancelButton.Visibility = allowCancel ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy && allowCancel;
        CheckUpdatesButton.IsEnabled = !busy && !_updateCheckRunning;

        if (status is not null)
            StatusText.Text = status;
    }
}

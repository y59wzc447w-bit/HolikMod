using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using System.IO;

namespace HolikLauncher.Linux;

public partial class MainWindow : Window
{
    private readonly LauncherService _launcherService = new();
    private readonly LauncherSettingsStore _settingsStore = new();
    private readonly LauncherProfileStore _profileStore = new();

    private ComboBox _accountModeBox = null!;
    private TextBlock _accountText = null!;
    private TextBox _offlineUsernameBox = null!;
    private Button _loginButton = null!;
    private TextBlock _loginHintText = null!;
    private ComboBox _minecraftVersionBox = null!;
    private ComboBox _loaderBox = null!;
    private ComboBox _loaderVersionBox = null!;
    private TextBox _ramBox = null!;
    private TextBox _javaPathBox = null!;
    private CheckBox _fullScreenCheckBox = null!;
    private CheckBox _skipHolikModCheckBox = null!;
    private Button _playButton = null!;
    private Button _holikModActionButton = null!;
    private Button _cancelButton = null!;
    private ProgressBar _downloadProgress = null!;
    private TextBlock _statusText = null!;
    private TextBlock _progressLabel = null!;
    private ComboBox _holikModBuildBox = null!;
    private TextBlock _holikModBuildInfoText = null!;
    private Button _refreshBuildsButton = null!;
    private TextBlock _holikModTitleTextBlock = null!;

    private IReadOnlyList<HolikModBuildInfo> _holikModBuilds = Array.Empty<HolikModBuildInfo>();
    private CancellationTokenSource? _operationCancellation;
    private bool _initializing = true;
    private bool _loadingLoaderVersions;
    private bool _busy;
    private bool _buildsLoading;

    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        ResolveControls();
        WireEvents();

        _accountModeBox.ItemsSource = new[] { "Microsoft", "Оффлайн-профиль" };
        _accountModeBox.SelectedIndex = string.Equals(
            _settingsStore.Current.AccountMode, "Offline", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        _loaderBox.ItemsSource = new[] { "Fabric", "Quilt", "Forge", "NeoForge" };
        _loaderBox.SelectedItem = string.IsNullOrWhiteSpace(_settingsStore.Current.SelectedLoaderType)
            ? "Fabric"
            : _settingsStore.Current.SelectedLoaderType;

        _offlineUsernameBox.Text = _settingsStore.Current.OfflineUsername;
        _ramBox.Text = _settingsStore.Current.RamMb.ToString();
        _javaPathBox.Text = _settingsStore.Current.JavaPath;
        _fullScreenCheckBox.IsChecked = _settingsStore.Current.FullScreen;
        _skipHolikModCheckBox.IsChecked = _settingsStore.Current.SkipHolikMod;

        _launcherService.StatusChanged += message =>
            Dispatcher.UIThread.Post(() => _statusText.Text = message);
        _launcherService.ProgressChanged += value =>
            Dispatcher.UIThread.Post(() =>
            {
                _downloadProgress.Value = Math.Clamp(value, 0, 100);
                _progressLabel.Text = $"{_downloadProgress.Value:0}%";
            });

        ApplyAccountMode();
        Opened += async (_, _) => await InitializeDataAsync();
        SizeChanged += (_, _) => FitHolikModTitle();
    }

    private void ResolveControls()
    {
        _accountModeBox = this.FindControl<ComboBox>("AccountModeBox");
        _accountText = this.FindControl<TextBlock>("AccountText");
        _offlineUsernameBox = this.FindControl<TextBox>("OfflineUsernameBox");
        _loginButton = this.FindControl<Button>("LoginButton");
        _loginHintText = this.FindControl<TextBlock>("LoginHintText");
        _minecraftVersionBox = this.FindControl<ComboBox>("MinecraftVersionBox");
        _loaderBox = this.FindControl<ComboBox>("LoaderBox");
        _loaderVersionBox = this.FindControl<ComboBox>("LoaderVersionBox");
        _ramBox = this.FindControl<TextBox>("RamBox");
        _javaPathBox = this.FindControl<TextBox>("JavaPathBox");
        _fullScreenCheckBox = this.FindControl<CheckBox>("FullScreenCheckBox");
        _skipHolikModCheckBox = this.FindControl<CheckBox>("SkipHolikModCheckBox");
        _playButton = this.FindControl<Button>("PlayButton");
        _holikModActionButton = this.FindControl<Button>("HolikModActionButton");
        _cancelButton = this.FindControl<Button>("CancelButton");
        _downloadProgress = this.FindControl<ProgressBar>("DownloadProgress");
        _statusText = this.FindControl<TextBlock>("StatusText");
        _progressLabel = this.FindControl<TextBlock>("ProgressLabel");
        _holikModBuildBox = this.FindControl<ComboBox>("HolikModBuildBox");
        _holikModBuildInfoText = this.FindControl<TextBlock>("HolikModBuildInfoText");
        _refreshBuildsButton = this.FindControl<Button>("RefreshBuildsButton");
        _holikModTitleTextBlock = this.FindControl<TextBlock>("HolikModTitleTextBlock");
    }

    private void WireEvents()
    {
        _accountModeBox.SelectionChanged += (_, _) =>
        {
            if (_initializing)
                return;

            _launcherService.ClearSession();
            ApplyAccountMode();
            _accountText.Text = "Не выполнен вход";
            SaveSettings();
            UpdatePlayButtonState();
        };

        _loginButton.Click += async (_, _) => await LoginAsync();
        _minecraftVersionBox.SelectionChanged += async (_, _) => await MinecraftVersionChangedAsync();
        _loaderBox.SelectionChanged += async (_, _) => await LoaderChangedAsync();
        _loaderVersionBox.SelectionChanged += (_, _) =>
        {
            if (!_initializing && !_loadingLoaderVersions)
                SaveProfileAndSettings();
        };
        _holikModBuildBox.SelectionChanged += (_, _) =>
        {
            if (!_initializing && !_buildsLoading)
                SaveSelectedBuild();
        };
        _playButton.Click += async (_, _) => await PlayAsync();
        _holikModActionButton.Click += async (_, _) => await HolikModActionAsync();
        _cancelButton.Click += (_, _) => CancelOperation();
        _refreshBuildsButton.Click += async (_, _) => await LoadHolikModBuildsAsync(showError: true);
        _fullScreenCheckBox.Click += (_, _) => SaveSettings();
        _skipHolikModCheckBox.Click += (_, _) =>
        {
            SaveSettings();
            UpdateInstallButtonState();
        };
    }

    private async Task InitializeDataAsync()
    {
        if (!_initializing)
            return;

        try
        {
            _statusText.Text = "Восстанавливаем профиль…";
            if (_accountModeBox.SelectedIndex == 1)
            {
                TryRestoreOfflineAccount();
            }
            else
            {
                _accountText.Text = string.IsNullOrWhiteSpace(_settingsStore.Current.LastMicrosoftUsername)
                    ? "Не выполнен вход"
                    : $"Проверяем: {_settingsStore.Current.LastMicrosoftUsername}";
                var username = await _launcherService.TryRestoreMicrosoftSessionAsync();
                if (!string.IsNullOrWhiteSpace(username))
                {
                    _settingsStore.Current.LastMicrosoftUsername = username;
                    SaveSettings();
                    _accountText.Text = username;
                }
                else
                {
                    _accountText.Text = "Не выполнен вход";
                }
            }

            _statusText.Text = "Загружаем версии Minecraft…";
            var versions = await _launcherService.GetMinecraftVersionsAsync();
            _minecraftVersionBox.ItemsSource = versions;

            var savedVersion = _settingsStore.Current.SelectedMinecraftVersion;
            if (versions.Contains(savedVersion, StringComparer.OrdinalIgnoreCase))
                _minecraftVersionBox.SelectedItem = savedVersion;
            else if (versions.Contains("1.21.11", StringComparer.OrdinalIgnoreCase))
                _minecraftVersionBox.SelectedItem = "1.21.11";
            else
                _minecraftVersionBox.SelectedIndex = 0;

            await LoadLoaderVersionsAsync(_settingsStore.Current.SelectedLoaderVersion);
            await LoadHolikModBuildsAsync(showError: false);

            _initializing = false;
            SaveProfileAndSettings();
            UpdateInstallButtonState();
            _statusText.Text = _launcherService.IsAuthenticated
                ? "HolikLauncher готов"
                : "Войди в аккаунт или выбери оффлайн-профиль";
            _progressLabel.Text = "Linux x64 · Minecraft Java Edition";
            FitHolikModTitle();
        }
        catch (Exception ex)
        {
            _initializing = false;
            _statusText.Text = "Не удалось загрузить список версий";
            _progressLabel.Text = ex.Message;
            await ShowMessageAsync("Ошибка запуска", ex.Message);
        }
    }

    private void ApplyAccountMode()
    {
        var offline = _accountModeBox.SelectedIndex == 1;
        _offlineUsernameBox.IsVisible = offline;
        _loginButton.Content = offline ? "ВЫБРАТЬ НИК" : "ВОЙТИ MICROSOFT";
        _loginHintText.Text = offline
            ? "Оффлайн-профиль работает только на серверах с online-mode=false."
            : "Откроется авторизация Microsoft для лицензионного аккаунта Minecraft.";
    }

    private void TryRestoreOfflineAccount()
    {
        var username = _offlineUsernameBox.Text?.Trim() ?? "";
        if (username.Length == 0)
            return;

        try
        {
            var restored = _launcherService.SelectOfflineAccount(username);
            _accountText.Text = $"Оффлайн: {restored}";
        }
        catch (ArgumentException)
        {
            _accountText.Text = "Нужно выбрать ник";
        }
    }

    private async Task LoginAsync()
    {
        if (_busy)
            return;

        try
        {
            SetBusy(true, _accountModeBox.SelectedIndex == 1
                ? "Выбираем оффлайн-профиль…"
                : "Открываем безопасную авторизацию Microsoft…");

            if (_accountModeBox.SelectedIndex == 1)
            {
                var username = _launcherService.SelectOfflineAccount(_offlineUsernameBox.Text ?? "");
                _accountText.Text = $"Оффлайн: {username}";
            }
            else
            {
                var username = await _launcherService.LoginAsync();
                _settingsStore.Current.LastMicrosoftUsername = username;
                _accountText.Text = username;
            }

            SaveSettings();
            _statusText.Text = "Аккаунт выбран";
            _progressLabel.Text = "Можно запускать Minecraft";
        }
        catch (Exception ex)
        {
            _statusText.Text = "Не удалось выполнить вход";
            _progressLabel.Text = ex.Message;
            await ShowMessageAsync("Ошибка входа", ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task MinecraftVersionChangedAsync()
    {
        if (_initializing || _busy || _minecraftVersionBox.SelectedItem is null)
            return;

        await LoadLoaderVersionsAsync();
        SaveProfileAndSettings();
        UpdateInstallButtonState();
    }

    private async Task LoaderChangedAsync()
    {
        if (_initializing || _busy || _loaderBox.SelectedItem is null)
            return;

        await LoadLoaderVersionsAsync();
        SaveProfileAndSettings();
        UpdateInstallButtonState();
    }

    private async Task LoadLoaderVersionsAsync(string? preferredVersion = null)
    {
        var minecraftVersion = Selected(_minecraftVersionBox);
        var loaderType = Selected(_loaderBox);
        if (minecraftVersion is null || loaderType is null)
            return;

        _loadingLoaderVersions = true;
        _loaderVersionBox.IsEnabled = false;
        _loaderVersionBox.ItemsSource = Array.Empty<string>();
        _progressLabel.Text = $"Получаем версии {loaderType}…";

        try
        {
            var versions = await _launcherService.GetLoaderVersionsAsync(
                loaderType,
                minecraftVersion,
                _profileStore.ActiveProfile.Id);

            _loaderVersionBox.ItemsSource = versions;
            if (!string.IsNullOrWhiteSpace(preferredVersion)
                && versions.Contains(preferredVersion, StringComparer.OrdinalIgnoreCase))
            {
                _loaderVersionBox.SelectedItem = versions.First(v =>
                    v.Equals(preferredVersion, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                _loaderVersionBox.SelectedIndex = 0;
            }

            _progressLabel.Text = $"{loaderType}: {versions.Count} доступных версий";
        }
        catch (Exception ex)
        {
            _progressLabel.Text = $"Не удалось получить версии {loaderType}: {ex.Message}";
        }
        finally
        {
            _loadingLoaderVersions = false;
            _loaderVersionBox.IsEnabled = !_busy && _loaderVersionBox.ItemCount > 0;
        }
    }

    private async Task LoadHolikModBuildsAsync(bool showError)
    {
        _buildsLoading = true;
        _refreshBuildsButton.IsEnabled = false;
        _holikModBuildBox.IsEnabled = false;
        _holikModBuildInfoText.Text = "Загружаем опубликованные сборки HolikMod…";

        try
        {
            _holikModBuilds = await _launcherService.GetHolikModBuildsAsync();
            _holikModBuildBox.ItemsSource = _holikModBuilds.Select(build => build.DisplayName).ToList();

            if (_holikModBuilds.Count == 0)
                throw new InvalidDataException("В релизах GitHub не найдено сборок HolikMod с JAR-файлом.");

            var savedTag = _settingsStore.Current.HolikModBuildTag;
            var savedIndex = _holikModBuilds.ToList().FindIndex(build =>
                build.TagName.Equals(savedTag, StringComparison.OrdinalIgnoreCase));
            _holikModBuildBox.SelectedIndex = savedIndex >= 0 ? savedIndex : 0;
            _holikModBuildInfoText.Text = $"{_holikModBuilds.Count} сборок доступно с GitHub.";
        }
        catch (Exception ex)
        {
            _holikModBuildInfoText.Text = "Не удалось загрузить сборки HolikMod.";
            if (showError)
                await ShowMessageAsync("Сборки HolikMod", ex.Message);
        }
        finally
        {
            _buildsLoading = false;
            _refreshBuildsButton.IsEnabled = !_busy;
            UpdateHolikModBuildControls();
        }
    }

    private void SaveSelectedBuild()
    {
        var build = GetSelectedBuild();
        if (build is null)
            return;

        _settingsStore.Current.HolikModBuildTag = build.TagName;
        _settingsStore.Save(_settingsStore.Current);
        _holikModBuildInfoText.Text = $"{build.DisplayName} будет установлена при следующей установке.";
    }

    private HolikModBuildInfo? GetSelectedBuild()
    {
        var index = _holikModBuildBox.SelectedIndex;
        return index >= 0 && index < _holikModBuilds.Count
            ? _holikModBuilds[index]
            : null;
    }

    private async Task PlayAsync()
    {
        if (_busy)
            return;

        if (!_launcherService.IsAuthenticated)
        {
            await ShowMessageAsync("Аккаунт не выбран",
                "Сначала войди через Microsoft или выбери оффлайн-профиль.");
            return;
        }

        if (!int.TryParse(_ramBox.Text, out var ramMb) || ramMb < 1024 || ramMb > 131072)
        {
            await ShowMessageAsync("Оперативная память",
                "Укажи объём RAM в мегабайтах от 1024 до 131072.");
            return;
        }

        var minecraftVersion = Selected(_minecraftVersionBox);
        var loaderType = Selected(_loaderBox);
        var loaderVersion = Selected(_loaderVersionBox);
        if (minecraftVersion is null || loaderType is null || loaderVersion is null)
        {
            await ShowMessageAsync("Профиль не готов",
                "Выбери версию Minecraft, загрузчик и версию загрузчика.");
            return;
        }

        SaveProfileAndSettings();
        _operationCancellation = new CancellationTokenSource();
        _downloadProgress.Value = 0;
        SetBusy(true, $"Подготавливаем Minecraft {minecraftVersion} · {loaderType}…");

        try
        {
            await _launcherService.InstallAndLaunchAsync(
                ramMb,
                loaderType,
                loaderVersion,
                minecraftVersion,
                _profileStore.ActiveProfile.Id,
                _operationCancellation.Token,
                skipHolikMod: _skipHolikModCheckBox.IsChecked == true,
                javaPath: string.IsNullOrWhiteSpace(_javaPathBox.Text) ? null : _javaPathBox.Text.Trim(),
                fullScreen: _fullScreenCheckBox.IsChecked == true,
                holikModBuildTag: _settingsStore.Current.HolikModBuildTag);

            _statusText.Text = "Minecraft запущен!";
            _progressLabel.Text = $"{minecraftVersion} · {loaderType} {loaderVersion}";
            UpdateInstallButtonState();
        }
        catch (OperationCanceledException)
        {
            _statusText.Text = "Операция отменена";
            _progressLabel.Text = "Можно повторить установку.";
        }
        catch (Exception ex)
        {
            _statusText.Text = "Не удалось запустить Minecraft";
            _progressLabel.Text = ex.Message;
            await ShowMessageAsync("Ошибка установки или запуска", ex.Message);
        }
        finally
        {
            _operationCancellation?.Dispose();
            _operationCancellation = null;
            SetBusy(false);
        }
    }

    private async Task HolikModActionAsync()
    {
        if (_busy)
            return;

        var loader = Selected(_loaderBox) ?? "Fabric";
        var minecraftVersion = Selected(_minecraftVersionBox) ?? "1.21.11";
        if (!loader.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
            || !minecraftVersion.Equals("1.21.11", StringComparison.OrdinalIgnoreCase))
        {
            await ShowMessageAsync("HolikMod", "HolikMod совместим только с Fabric для Minecraft 1.21.11.");
            return;
        }

        var gameDirectory = _launcherService.GetGameDirectoryForLoader(
            loader, minecraftVersion, _profileStore.ActiveProfile.Id);
        if (!_launcherService.IsHolikModInstalled(gameDirectory))
        {
            UpdateInstallButtonState();
            return;
        }

        var latestBuild = _holikModBuilds.FirstOrDefault();
        var updateAvailable = _launcherService.IsHolikModUpdateAvailable(gameDirectory, latestBuild);

        if (updateAvailable && latestBuild is not null)
        {
            var confirmed = await ConfirmAsync(
                "Обновление HolikMod",
                $"Доступна новая сборка {latestBuild.DisplayName}. Скачать и заменить установленный JAR? Перед обновлением закрой Minecraft.");
            if (!confirmed)
                return;

            _operationCancellation = new CancellationTokenSource();
            _downloadProgress.Value = 0;
            SetBusy(true, $"Обновляем HolikMod до {latestBuild.DisplayName}…");
            try
            {
                await _launcherService.UpdateHolikModToLatestAsync(
                    gameDirectory, _operationCancellation.Token);
                _skipHolikModCheckBox.IsChecked = false;
                _settingsStore.Current.HolikModBuildTag = latestBuild.TagName;
                SaveSettings();
                _holikModBuildBox.SelectedIndex = 0;
                _statusText.Text = "HolikMod обновлён";
                _progressLabel.Text = "Новая сборка установлена. Запусти Minecraft.";
            }
            catch (Exception ex)
            {
                _statusText.Text = "Не удалось обновить HolikMod";
                _progressLabel.Text = ex.Message;
                await ShowMessageAsync("Ошибка обновления HolikMod", ex.Message);
            }
            finally
            {
                _operationCancellation?.Dispose();
                _operationCancellation = null;
                SetBusy(false);
                UpdateInstallButtonState();
            }

            return;
        }

        var removeConfirmed = await ConfirmAsync(
            "Удалить HolikMod",
            "Удалить только JAR-файлы HolikMod? Остальные моды останутся на месте. Автоматическая установка HolikMod будет отключена.");
        if (!removeConfirmed)
            return;

        try
        {
            var removed = _launcherService.RemoveHolikMod(gameDirectory);
            _skipHolikModCheckBox.IsChecked = true;
            SaveSettings();
            _statusText.Text = removed > 0 ? "HolikMod удалён" : "Файлы HolikMod не найдены";
            _progressLabel.Text = $"Удалено файлов: {removed}. Остальные моды не изменены.";
            UpdateInstallButtonState();
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Ошибка удаления HolikMod", ex.Message);
        }
    }

    private void UpdateInstallButtonState()
    {
        var loader = Selected(_loaderBox);
        var minecraftVersion = Selected(_minecraftVersionBox);
        if (loader is null || minecraftVersion is null)
            return;

        var gameDirectory = _launcherService.GetGameDirectoryForLoader(
            loader, minecraftVersion, _profileStore.ActiveProfile.Id);
        var installed = _launcherService.IsMinecraftVersionInstalled(gameDirectory, minecraftVersion);
        _playButton.Content = installed ? "ЗАПУСТИТЬ  →" : "УСТАНОВИТЬ И ИГРАТЬ  →";

        var compatible = loader.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
                         && minecraftVersion.Equals("1.21.11", StringComparison.OrdinalIgnoreCase);
        var holikModInstalled = compatible && _launcherService.IsHolikModInstalled(gameDirectory);
        var latestBuild = _holikModBuilds.FirstOrDefault();
        var updateAvailable = holikModInstalled
                              && _launcherService.IsHolikModUpdateAvailable(gameDirectory, latestBuild);

        _holikModActionButton.IsVisible = holikModInstalled;
        _holikModActionButton.Content = updateAvailable ? "ОБНОВИТЬ HOLIKMOD" : "УДАЛИТЬ HOLIKMOD";
        _holikModActionButton.IsEnabled = !_busy;
        if (updateAvailable && latestBuild is not null)
            _holikModBuildInfoText.Text = $"Доступно обновление: {latestBuild.DisplayName}.";
        UpdateHolikModBuildControls();
    }

    private void UpdateHolikModBuildControls()
    {
        var compatible = (Selected(_loaderBox) ?? "").Equals("Fabric", StringComparison.OrdinalIgnoreCase)
                         && (Selected(_minecraftVersionBox) ?? "").Equals("1.21.11", StringComparison.OrdinalIgnoreCase);
        _holikModBuildBox.IsEnabled = !_busy && !_buildsLoading && compatible
                                      && _skipHolikModCheckBox.IsChecked != true
                                      && _holikModBuilds.Count > 0;
        _refreshBuildsButton.IsEnabled = !_busy && !_buildsLoading;
    }

    private void SaveProfileAndSettings()
    {
        var minecraftVersion = Selected(_minecraftVersionBox);
        var loader = Selected(_loaderBox);
        var loaderVersion = Selected(_loaderVersionBox);
        if (minecraftVersion is not null && loader is not null && loaderVersion is not null)
        {
            _profileStore.UpdateActive(minecraftVersion, loader, loaderVersion);
            _settingsStore.Current.SelectedMinecraftVersion = minecraftVersion;
            _settingsStore.Current.SelectedLoaderType = loader;
            _settingsStore.Current.SelectedLoaderVersion = loaderVersion;
        }

        SaveSettings();
    }

    private void SaveSettings()
    {
        if (_initializing)
            return;

        var settings = _settingsStore.Current;
        settings.AccountMode = _accountModeBox.SelectedIndex == 1 ? "Offline" : "Microsoft";
        settings.OfflineUsername = _offlineUsernameBox.Text?.Trim() ?? "";
        settings.RamMb = int.TryParse(_ramBox.Text, out var ram) ? Math.Clamp(ram, 1024, 131072) : 4096;
        settings.JavaPath = _javaPathBox.Text?.Trim() ?? "";
        settings.FullScreen = _fullScreenCheckBox.IsChecked == true;
        settings.SkipHolikMod = _skipHolikModCheckBox.IsChecked == true;
        _settingsStore.Save(settings);
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        _loginButton.IsEnabled = !busy;
        _accountModeBox.IsEnabled = !busy;
        _offlineUsernameBox.IsEnabled = !busy;
        _minecraftVersionBox.IsEnabled = !busy && _minecraftVersionBox.ItemCount > 0;
        _loaderBox.IsEnabled = !busy;
        _loaderVersionBox.IsEnabled = !busy && _loaderVersionBox.ItemCount > 0;
        _ramBox.IsEnabled = !busy;
        _javaPathBox.IsEnabled = !busy;
        _fullScreenCheckBox.IsEnabled = !busy;
        _skipHolikModCheckBox.IsEnabled = !busy;
        _playButton.IsEnabled = !busy && _launcherService.IsAuthenticated;
        _cancelButton.IsVisible = busy && _operationCancellation is not null;
        _cancelButton.IsEnabled = busy && _operationCancellation is not null;
        _refreshBuildsButton.IsEnabled = !busy && !_buildsLoading;
        UpdateHolikModBuildControls();
        UpdateInstallButtonState();

        if (status is not null)
            _statusText.Text = status;
    }

    private void UpdatePlayButtonState()
    {
        _playButton.IsEnabled = !_busy && _launcherService.IsAuthenticated
                                && _minecraftVersionBox.SelectedItem is not null
                                && _loaderVersionBox.SelectedItem is not null;
    }

    private void CancelOperation()
    {
        if (_operationCancellation is null)
            return;

        _cancelButton.IsEnabled = false;
        _statusText.Text = "Отменяем операцию…";
        _operationCancellation.Cancel();
    }

    private void FitHolikModTitle()
    {
        var availableWidth = Math.Max(200, Width * 0.53 - 100);
        var estimatedWidthAtOnePoint = 4.65;
        _holikModTitleTextBlock.FontSize = Math.Clamp(
            availableWidth * 0.92 / estimatedWidthAtOnePoint, 28, 72);
    }

    private static string? Selected(ComboBox comboBox) => comboBox.SelectedItem?.ToString();

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            Height = 210,
            MinWidth = 440,
            MinHeight = 210,
            MaxWidth = 440,
            MaxHeight = 210,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Avalonia.Media.Brush.Parse("#191E2B"),
            Foreground = Avalonia.Media.Brush.Parse("#F4F5F7")
        };

        var yes = new Button { Content = "ПРОДОЛЖИТЬ", Classes = { "primary" }, MinWidth = 120 };
        var no = new Button { Content = "ОТМЕНА", MinWidth = 100 };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(22),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { no, yes }
                }
            }
        };

        return await dialog.ShowDialog<bool>(this);
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 480,
            Height = 230,
            MinWidth = 420,
            MinHeight = 200,
            MaxWidth = 640,
            MaxHeight = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Avalonia.Media.Brush.Parse("#191E2B"),
            Foreground = Avalonia.Media.Brush.Parse("#F4F5F7")
        };

        var close = new Button { Content = "ЗАКРЫТЬ", MinWidth = 110, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        close.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(22),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                close
            }
        };

        await dialog.ShowDialog(this);
    }
}

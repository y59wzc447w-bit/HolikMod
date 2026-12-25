using System.Windows;
using System.Windows.Controls;

namespace HolikLauncher;

public partial class MainWindow : Window
{
    private readonly LauncherService _launcherService = new();
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();

        _launcherService.StatusChanged += message =>
            Dispatcher.Invoke(() => StatusText.Text = message);

        _launcherService.ProgressChanged += value =>
            Dispatcher.Invoke(() =>
            {
                DownloadProgress.Value = Math.Clamp(value, 0, 100);
                ProgressLabel.Text = $"{DownloadProgress.Value:0}%";
            });
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        SetBusy(true, "Открываем безопасный вход Microsoft…");
        try
        {
            var username = await _launcherService.LoginAsync();
            AccountText.Text = username;
            LoginButton.Content = "АККАУНТ ПОДКЛЮЧЁН";
            PlayButton.IsEnabled = true;
            StatusText.Text = "Аккаунт Microsoft подключён";
            ProgressLabel.Text = "Можно запускать HolikMod";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "Не удалось войти в Minecraft.\n\n" + ex.Message,
                "Вход Microsoft",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            StatusText.Text = "Не удалось выполнить вход";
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

        SetBusy(true, "Подготавливаем Minecraft 1.21.11…");
        DownloadProgress.Value = 0;

        try
        {
            await _launcherService.InstallAndLaunchAsync(ramMb);
            StatusText.Text = "Minecraft запущен!";
            ProgressLabel.Text = "Приятной игры ✦";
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
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        LoginButton.IsEnabled = !busy;
        PlayButton.IsEnabled = !busy && _launcherService.IsAuthenticated;

        if (status is not null)
            StatusText.Text = status;
    }
}

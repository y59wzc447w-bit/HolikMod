using System.IO;
using System.Text.Json;

namespace HolikLauncher;

public sealed class LauncherSettings
{
    public int RamMb { get; set; } = 4096;
    public string JavaPath { get; set; } = "";
    public bool FullScreen { get; set; }
    public string HolikModBuildTag { get; set; } = "";
    public string AccountMode { get; set; } = "Microsoft";
    public string OfflineUsername { get; set; } = "";
    public string LastMicrosoftUsername { get; set; } = "";
    public bool SkipHolikMod { get; set; }
    public string SelectedMinecraftVersion { get; set; } = "1.21.11";
    public string SelectedLoaderType { get; set; } = "Fabric";
    public string SelectedLoaderVersion { get; set; } = "";
}

public sealed class LauncherSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly string _path;

    public LauncherSettings Current { get; private set; } = new();

    public LauncherSettingsStore()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "HolikLauncher");
        Directory.CreateDirectory(root);
        _path = Path.Combine(root, "settings.json");

        if (File.Exists(_path))
        {
            try
            {
                Current = JsonSerializer.Deserialize<LauncherSettings>(
                    File.ReadAllText(_path), JsonOptions) ?? new LauncherSettings();
            }
            catch (JsonException)
            {
                var backupPath = _path + ".corrupt-backup";
                File.Copy(_path, backupPath, true);
                Current = new LauncherSettings();
            }
        }

        Normalize(Current);
    }

    public void Save(LauncherSettings settings)
    {
        var next = new LauncherSettings
        {
            RamMb = settings.RamMb,
            JavaPath = settings.JavaPath?.Trim() ?? "",
            FullScreen = settings.FullScreen,
            HolikModBuildTag = settings.HolikModBuildTag?.Trim() ?? "",
            AccountMode = string.Equals(settings.AccountMode, "Offline", StringComparison.OrdinalIgnoreCase)
                ? "Offline"
                : "Microsoft",
            OfflineUsername = settings.OfflineUsername?.Trim() ?? "",
            LastMicrosoftUsername = settings.LastMicrosoftUsername?.Trim() ?? "",
            SkipHolikMod = settings.SkipHolikMod,
            SelectedMinecraftVersion = settings.SelectedMinecraftVersion?.Trim() ?? "1.21.11",
            SelectedLoaderType = settings.SelectedLoaderType?.Trim() ?? "Fabric",
            SelectedLoaderVersion = settings.SelectedLoaderVersion?.Trim() ?? ""
        };

        Normalize(next);
        var temporaryPath = _path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(next, JsonOptions));
        File.Move(temporaryPath, _path, true);
        Current = next;
    }

    private static void Normalize(LauncherSettings settings)
    {
        if (settings.RamMb < 1024)
            settings.RamMb = 4096;

        settings.JavaPath ??= "";
        settings.HolikModBuildTag ??= "";
        settings.AccountMode = string.Equals(
            settings.AccountMode, "Offline", StringComparison.OrdinalIgnoreCase)
            ? "Offline"
            : "Microsoft";
        settings.OfflineUsername ??= "";
        settings.LastMicrosoftUsername ??= "";
        settings.SelectedMinecraftVersion ??= "1.21.11";
        settings.SelectedLoaderType ??= "Fabric";
        settings.SelectedLoaderVersion ??= "";
    }
}

using System.IO;
using System.Text.Json;

namespace HolikLauncher;

public sealed class LauncherSettings
{
    public int RamMb { get; set; } = 4096;
    public string JavaPath { get; set; } = "";
    public bool FullScreen { get; set; }
    public string HolikModBuildTag { get; set; } = "";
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

        if (!File.Exists(_path))
            return;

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

        if (Current.RamMb < 1024)
            Current.RamMb = 4096;
        Current.JavaPath ??= "";
        Current.HolikModBuildTag ??= "";
    }

    public void Save(LauncherSettings settings)
    {
        var next = new LauncherSettings
        {
            RamMb = settings.RamMb,
            JavaPath = settings.JavaPath?.Trim() ?? "",
            FullScreen = settings.FullScreen,
            HolikModBuildTag = settings.HolikModBuildTag?.Trim() ?? ""
        };

        var temporaryPath = _path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(next, JsonOptions));
        File.Move(temporaryPath, _path, true);
        Current = next;
    }
}

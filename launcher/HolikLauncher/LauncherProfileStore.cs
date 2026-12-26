using System.IO;
using System.Text.Json;

namespace HolikLauncher;

public sealed class LauncherProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string MinecraftVersion { get; set; } = "1.21.11";
    public string LoaderType { get; set; } = "Fabric";
    public string LoaderVersion { get; set; } = "";
}

public sealed class LauncherProfileStore
{
    public const string DefaultProfileId = "default";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly string _path;
    private readonly List<LauncherProfile> _profiles;
    private string _activeProfileId;

    public IReadOnlyList<LauncherProfile> Profiles => _profiles;

    public LauncherProfile ActiveProfile =>
        _profiles.FirstOrDefault(profile => profile.Id == _activeProfileId)
        ?? _profiles.First(profile => profile.Id == DefaultProfileId);

    public LauncherProfileStore()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "HolikLauncher");
        Directory.CreateDirectory(root);
        _path = Path.Combine(root, "profiles.json");

        ProfileStoreDocument? document = null;
        if (File.Exists(_path))
        {
            try
            {
                document = JsonSerializer.Deserialize<ProfileStoreDocument>(
                    File.ReadAllText(_path), JsonOptions);
            }
            catch (JsonException)
            {
                var backup = _path + ".corrupt-backup";
                File.Copy(_path, backup, true);
            }
        }

        _profiles = document?.Profiles?
            .Where(IsValidProfile)
            .GroupBy(profile => profile.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList() ?? new List<LauncherProfile>();

        if (_profiles.All(profile => profile.Id != DefaultProfileId))
        {
            _profiles.Insert(0, new LauncherProfile
            {
                Id = DefaultProfileId,
                Name = "Основной",
                MinecraftVersion = "1.21.11",
                LoaderType = "Fabric"
            });
        }

        _activeProfileId = document?.ActiveProfileId ?? DefaultProfileId;
        if (_profiles.All(profile => profile.Id != _activeProfileId))
            _activeProfileId = DefaultProfileId;

        Save();
    }

    public LauncherProfile Create(
        string name,
        string minecraftVersion,
        string loaderType,
        string loaderVersion)
    {
        var normalizedName = name.Trim();
        if (_profiles.Any(profile =>
                profile.Name.Equals(normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Профиль с таким названием уже существует.");
        }

        var profile = new LauncherProfile
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = normalizedName,
            MinecraftVersion = minecraftVersion,
            LoaderType = loaderType,
            LoaderVersion = loaderVersion
        };
        _profiles.Add(profile);
        _activeProfileId = profile.Id;
        Save();
        return profile;
    }

    public void SetActive(string id)
    {
        if (!_profiles.Any(profile => profile.Id == id))
            throw new InvalidOperationException("Выбранный профиль не найден.");
        _activeProfileId = id;
        Save();
    }

    public void UpdateActive(string minecraftVersion, string loaderType, string loaderVersion)
    {
        var profile = ActiveProfile;
        profile.MinecraftVersion = minecraftVersion;
        profile.LoaderType = loaderType;
        profile.LoaderVersion = loaderVersion;
        Save();
    }

    public void DeleteActive()
    {
        if (_activeProfileId == DefaultProfileId)
            throw new InvalidOperationException("Основной профиль нельзя удалить.");

        _profiles.RemoveAll(profile => profile.Id == _activeProfileId);
        _activeProfileId = DefaultProfileId;
        Save();
    }

    private void Save()
    {
        var document = new ProfileStoreDocument
        {
            Profiles = _profiles,
            ActiveProfileId = _activeProfileId
        };
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, JsonOptions));
        File.Move(temporary, _path, true);
    }

    private static bool IsValidProfile(LauncherProfile? profile)
    {
        if (profile is null
            || string.IsNullOrWhiteSpace(profile.Id)
            || string.IsNullOrWhiteSpace(profile.Name)
            || string.IsNullOrWhiteSpace(profile.MinecraftVersion)
            || string.IsNullOrWhiteSpace(profile.LoaderType))
            return false;

        return profile.Id == DefaultProfileId || Guid.TryParseExact(profile.Id, "N", out _);
    }

    private sealed class ProfileStoreDocument
    {
        public List<LauncherProfile> Profiles { get; set; } = new();
        public string ActiveProfileId { get; set; } = DefaultProfileId;
    }
}

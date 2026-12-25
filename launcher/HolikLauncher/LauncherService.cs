using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Auth.Microsoft;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.ProcessBuilder;

namespace HolikLauncher;

public sealed class LauncherService
{
    private const string MinecraftVersion = "1.21.11";
    private const string HolikModReleasesApi =
        "https://api.github.com/repos/y59wzc447w-bit/HolikMod/releases/latest";

    private readonly string _rootDirectory;
    private readonly string _gameDirectory;
    private readonly MinecraftPath _minecraftPath;
    private readonly MinecraftLauncher _minecraftLauncher;
    private readonly HttpClient _httpClient;
    private MSession? _session;
    private string? _fabricProfileName;

    public event Action<string>? StatusChanged;
    public event Action<double>? ProgressChanged;

    public bool IsAuthenticated => _session is not null;

    public LauncherService()
    {
        _rootDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "HolikLauncher");

        _gameDirectory = Path.Combine(_rootDirectory, "game");
        Directory.CreateDirectory(_rootDirectory);

        _minecraftPath = new MinecraftPath(_gameDirectory);
        _minecraftLauncher = new MinecraftLauncher(_minecraftPath);

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("HolikLauncher/0.1.0");
        _httpClient.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json"));

        _minecraftLauncher.FileProgressChanged += (_, args) =>
        {
            if (args.TotalTasks > 0)
            {
                var percent = 100.0 * args.ProgressedTasks / args.TotalTasks;
                ProgressChanged?.Invoke(Math.Clamp(percent, 0, 100));
            }

            StatusChanged?.Invoke($"Загрузка: {args.Name}");
        };

        _minecraftLauncher.ByteProgressChanged += (_, args) =>
        {
            ProgressChanged?.Invoke(Math.Clamp(args.ToRatio() * 100.0, 0, 100));
        };
    }

    public async Task<string> LoginAsync()
    {
        StatusChanged?.Invoke("Открываем окно авторизации Microsoft…");

        var loginHandler = new JELoginHandlerBuilder()
            .WithAccountManager(Path.Combine(_rootDirectory, "accounts.json"))
            .Build();

        _session = await loginHandler.Authenticate();
        if (string.IsNullOrWhiteSpace(_session.Username))
            throw new InvalidOperationException("Microsoft не вернул имя игрового профиля.");

        return _session.Username;
    }

    public string SelectOfflineAccount(string username)
    {
        var normalized = username.Trim();
        if (!Regex.IsMatch(normalized, "^[A-Za-z0-9_]{3,16}$", RegexOptions.CultureInvariant))
        {
            throw new ArgumentException(
                "Ник должен содержать от 3 до 16 символов: латинские буквы, цифры или _.",
                nameof(username));
        }

        _session = MSession.CreateOfflineSession(normalized);
        return _session.Username;
    }

    public void ClearSession()
    {
        _session = null;
    }

    public async Task InstallAndLaunchAsync(int ramMb, CancellationToken cancellationToken = default)
    {
        if (_session is null)
            throw new InvalidOperationException("Сначала выбери способ входа и аккаунт.");

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.Combine(_gameDirectory, "mods"));

        StatusChanged?.Invoke("Устанавливаем Minecraft 1.21.11…");
        ProgressChanged?.Invoke(2);
        await _minecraftLauncher.InstallAsync(MinecraftVersion, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        StatusChanged?.Invoke("Устанавливаем Fabric Loader…");
        ProgressChanged?.Invoke(35);

        using var fabricHttp = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(2)
        };
        var fabricInstaller = new FabricInstaller(fabricHttp);
        var loaders = await fabricInstaller.GetLoaders(MinecraftVersion);
        cancellationToken.ThrowIfCancellationRequested();

        var minimumLoader = new Version(0, 19, 3);
        var selectedLoader = loaders
            .Where(loader => TryParseVersion(loader.Version ?? string.Empty, out var parsed)
                             && parsed >= minimumLoader)
            .OrderByDescending(loader =>
            {
                TryParseVersion(loader.Version ?? string.Empty, out var parsed);
                return parsed;
            })
            .FirstOrDefault();

        if (selectedLoader is null)
        {
            throw new InvalidOperationException(
                "Для Minecraft 1.21.11 не найден Fabric Loader 0.19.3 или новее.");
        }

        var loaderVersion = selectedLoader.Version
            ?? throw new InvalidOperationException("Fabric вернул пустую версию загрузчика.");

        _fabricProfileName = await fabricInstaller.Install(
            MinecraftVersion,
            loaderVersion,
            _minecraftPath);

        cancellationToken.ThrowIfCancellationRequested();

        // Refresh the internal version list after Fabric created its profile.
        await _minecraftLauncher.GetAllVersionsAsync();

        StatusChanged?.Invoke("Проверяем библиотеки Fabric и Java…");
        ProgressChanged?.Invoke(48);
        await _minecraftLauncher.InstallAsync(_fabricProfileName, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        StatusChanged?.Invoke("Скачиваем HolikMod с GitHub…");
        ProgressChanged?.Invoke(65);
        await InstallLatestHolikModAsync(cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        StatusChanged?.Invoke("Устанавливаем Fabric API…");
        ProgressChanged?.Invoke(76);
        await InstallLatestModrinthJarAsync(
            "fabric-api",
            "fabric-api",
            "0.141.6",
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        // Graphene is bundled inside the official HolikMod JAR by Gradle's
        // include(...) dependency, so a separate browser download is not needed.
        StatusChanged?.Invoke("Проверяем встроенный браузер Graphene…");
        ProgressChanged?.Invoke(88);

        StatusChanged?.Invoke("Запускаем HolikMod…");
        ProgressChanged?.Invoke(96);

        var launchOptions = new MLaunchOption
        {
            Session = _session,
            MinimumRamMb = Math.Min(1024, ramMb / 2),
            MaximumRamMb = ramMb,
            FullScreen = false,
            VersionType = "HolikLauncher"
        };

        cancellationToken.ThrowIfCancellationRequested();
        var process = await _minecraftLauncher.BuildProcessAsync(
            _fabricProfileName,
            launchOptions);

        cancellationToken.ThrowIfCancellationRequested();
        if (!process.Start())
            throw new InvalidOperationException("Windows не смог запустить процесс Minecraft.");

        ProgressChanged?.Invoke(100);
        StatusChanged?.Invoke("Minecraft запущен!");
    }

    private async Task InstallLatestHolikModAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, HolikModReleasesApi);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var releaseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(
            releaseStream,
            cancellationToken: cancellationToken);

        var root = document.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean())
            throw new InvalidOperationException("Последний релиз HolikMod ещё не опубликован.");
        if (root.TryGetProperty("prerelease", out var prerelease) && prerelease.GetBoolean())
            throw new InvalidOperationException("Последний релиз HolikMod является тестовой сборкой.");

        var assets = root.GetProperty("assets");
        JsonElement selectedAsset = default;
        var found = false;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var nameElement)
                ? nameElement.GetString()
                : null;

            if (!string.IsNullOrWhiteSpace(name)
                && name.StartsWith("HolikMod-", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                && !name.Contains("sources", StringComparison.OrdinalIgnoreCase))
            {
                selectedAsset = asset;
                found = true;
                break;
            }
        }

        if (!found)
            throw new InvalidOperationException("В последнем релизе GitHub не найден JAR HolikMod.");

        var fileName = selectedAsset.GetProperty("name").GetString()
            ?? throw new InvalidOperationException("GitHub вернул пустое имя файла.");
        var downloadUrl = selectedAsset.GetProperty("browser_download_url").GetString()
            ?? throw new InvalidOperationException("GitHub не вернул ссылку на HolikMod.");

        var uri = new Uri(downloadUrl);
        if (uri.Scheme != Uri.UriSchemeHttps
            || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || !uri.AbsolutePath.StartsWith(
                "/y59wzc447w-bit/HolikMod/releases/download/",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Отклонена неожиданная ссылка на HolikMod.");
        }

        var bytes = await _httpClient.GetByteArrayAsync(uri, cancellationToken);
        if (bytes.Length < 4 || bytes[0] != (byte)'P' || bytes[1] != (byte)'K')
            throw new InvalidDataException("Скачанный файл HolikMod не является корректным JAR.");

        if (selectedAsset.TryGetProperty("digest", out var digestElement))
        {
            var digest = digestElement.GetString();
            if (!string.IsNullOrWhiteSpace(digest) && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                var expected = digest["sha256:".Length..];
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256 HolikMod не совпал. Файл отклонён.");
            }
        }

        using (var jar = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            if (!jar.Entries.Any(entry =>
                    entry.FullName.Equals("fabric.mod.json", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException("В JAR не найден fabric.mod.json.");
            }
        }

        await SaveManagedJarAsync("HolikMod-", fileName, bytes, cancellationToken);
    }

    private async Task InstallLatestModrinthJarAsync(
        string projectSlug,
        string managedPrefix,
        string minimumVersion,
        CancellationToken cancellationToken)
    {
        var gameVersions = Uri.EscapeDataString("[\"1.21.11\"]");
        var loaders = Uri.EscapeDataString("[\"fabric\"]");
        var url = $"https://api.modrinth.com/v2/project/{projectSlug}/version"
                  + $"?game_versions={gameVersions}&loaders={loaders}";

        using var response = await _httpClient.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var versions = JsonSerializer.Deserialize<List<ModrinthVersion>>(
            json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        var chosenVersion = versions?
            .Where(version => IsAtLeast(version.VersionNumber, minimumVersion))
            .OrderByDescending(version => version.DatePublished)
            .FirstOrDefault();

        var selectedFile = chosenVersion?.Files?
            .FirstOrDefault(file => file.Primary && file.Filename.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            ?? chosenVersion?.Files?.FirstOrDefault(file =>
                file.Filename.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));

        if (selectedFile is null)
        {
            throw new InvalidOperationException(
                $"На Modrinth не найден совместимый JAR для {projectSlug} и Minecraft {MinecraftVersion}.");
        }

        var uri = new Uri(selectedFile.Url);
        if (uri.Scheme != Uri.UriSchemeHttps
            || !(uri.Host.Equals("modrinth.com", StringComparison.OrdinalIgnoreCase)
                 || uri.Host.EndsWith(".modrinth.com", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Отклонена неожиданная ссылка загрузки {projectSlug}.");
        }

        var bytes = await _httpClient.GetByteArrayAsync(uri, cancellationToken);
        if (bytes.Length < 4 || bytes[0] != (byte)'P' || bytes[1] != (byte)'K')
            throw new InvalidDataException($"Скачанный файл {selectedFile.Filename} не является JAR.");

        if (selectedFile.Hashes is not null)
        {
            if (selectedFile.Hashes.TryGetValue("sha512", out var sha512))
                VerifyHash(bytes, SHA512.HashData(bytes), sha512, projectSlug);
            else if (selectedFile.Hashes.TryGetValue("sha1", out var sha1))
                VerifyHash(bytes, SHA1.HashData(bytes), sha1, projectSlug);
        }

        await SaveManagedJarAsync(managedPrefix, selectedFile.Filename, bytes, cancellationToken);
    }

    private async Task SaveManagedJarAsync(
        string managedPrefix,
        string fileName,
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var safeName = Path.GetFileName(fileName);
        if (!safeName.Equals(fileName, StringComparison.Ordinal)
            || !safeName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Сервер вернул недопустимое имя файла мода.");
        }

        var modsDirectory = Path.Combine(_gameDirectory, "mods");
        Directory.CreateDirectory(modsDirectory);
        var target = Path.Combine(modsDirectory, safeName);
        var temporary = target + ".download";

        await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        File.Move(temporary, target, true);

        foreach (var oldFile in Directory.EnumerateFiles(modsDirectory, "*.jar"))
        {
            var oldName = Path.GetFileName(oldFile);
            if (!oldName.Equals(safeName, StringComparison.OrdinalIgnoreCase)
                && oldName.StartsWith(managedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(oldFile); }
                catch (IOException) { /* Leave a locked old file in place. */ }
                catch (UnauthorizedAccessException) { /* Leave a protected file in place. */ }
            }
        }
    }

    private static void VerifyHash(byte[] bytes, byte[] actualHash, string expectedHash, string project)
    {
        var actual = Convert.ToHexString(actualHash).ToLowerInvariant();
        if (!actual.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Хеш файла {project} не совпал. Загрузка отменена.");
    }

    private static bool IsAtLeast(string versionText, string minimumText)
    {
        return TryParseVersion(versionText, out var version)
               && TryParseVersion(minimumText, out var minimum)
               && version >= minimum;
    }

    private static bool TryParseVersion(string value, out Version version)
    {
        var numericPart = value.Split('+', '-')[0];
        var pieces = numericPart.Split('.');
        if (pieces.Length < 3
            || !int.TryParse(pieces[0], out var major)
            || !int.TryParse(pieces[1], out var minor)
            || !int.TryParse(pieces[2], out var patch))
        {
            version = new Version(0, 0, 0);
            return false;
        }

        version = new Version(major, minor, patch);
        return true;
    }

    private sealed class ModrinthVersion
    {
        [JsonPropertyName("version_number")]
        public string VersionNumber { get; set; } = "";

        [JsonPropertyName("date_published")]
        public DateTimeOffset DatePublished { get; set; }

        [JsonPropertyName("files")]
        public List<ModrinthFile>? Files { get; set; }
    }

    private sealed class ModrinthFile
    {
        [JsonPropertyName("filename")]
        public string Filename { get; set; } = "";

        [JsonPropertyName("url")]
        public string Url { get; set; } = "";

        [JsonPropertyName("primary")]
        public bool Primary { get; set; }

        [JsonPropertyName("hashes")]
        public Dictionary<string, string>? Hashes { get; set; }
    }
}

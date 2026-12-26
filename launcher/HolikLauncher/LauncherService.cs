using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Auth.Microsoft;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.Installer.NeoForge;
using CmlLib.Core.Installer.NeoForge.Installers;
using CmlLib.Core.Installers;
using CmlLib.Core.ProcessBuilder;

namespace HolikLauncher;

public sealed class LauncherService
{
    private const string DefaultMinecraftVersion = "1.21.11";
    private const string MinecraftVersionManifestUrl =
        "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    private const string HolikModReleasesApi =
        "https://api.github.com/repos/y59wzc447w-bit/HolikMod/releases/latest";
    private const string ForgeMavenMetadata =
        "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml";

    private readonly string _rootDirectory;
    private readonly HttpClient _httpClient;
    private MSession? _session;

    public event Action<string>? StatusChanged;
    public event Action<double>? ProgressChanged;

    public bool IsAuthenticated => _session is not null;

    public LauncherService()
    {
        _rootDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "HolikLauncher");

        Directory.CreateDirectory(_rootDirectory);

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("HolikLauncher/0.1.0");
        _httpClient.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json"));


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

    public async Task<IReadOnlyList<string>> GetMinecraftVersionsAsync(
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.GetAsync(MinecraftVersionManifestUrl, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var manifest = await JsonSerializer.DeserializeAsync<MinecraftVersionManifest>(
            stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
            cancellationToken);

        var versions = manifest?.Versions?
            .Where(item => item.Type.Equals("release", StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Id)
            .Where(IsSafeMinecraftVersion)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? new List<string>();

        if (versions.Count == 0)
            throw new InvalidDataException("Список релизных версий Minecraft от Mojang пуст.");

        return versions;
    }

    public string GetGameDirectoryForLoader(
        string loaderType,
        string minecraftVersion = DefaultMinecraftVersion,
        string profileId = LauncherProfileStore.DefaultProfileId)
    {
        var normalizedLoader = NormalizeLoader(loaderType);
        ValidateMinecraftVersion(minecraftVersion);
        ValidateProfileId(profileId);

        // The built-in profile keeps the existing game folders for backwards compatibility.
        if (profileId == LauncherProfileStore.DefaultProfileId)
        {
            if (minecraftVersion.Equals(DefaultMinecraftVersion, StringComparison.OrdinalIgnoreCase))
            {
                return normalizedLoader switch
                {
                    "Fabric" => Path.Combine(_rootDirectory, "game"),
                    "Forge" => Path.Combine(_rootDirectory, "game-forge"),
                    "NeoForge" => Path.Combine(_rootDirectory, "game-neoforge"),
                    _ => throw new ArgumentOutOfRangeException(nameof(loaderType))
                };
            }

            return Path.Combine(_rootDirectory, "instances", minecraftVersion, normalizedLoader.ToLowerInvariant());
        }

        return Path.Combine(_rootDirectory, "profiles", profileId, minecraftVersion, normalizedLoader.ToLowerInvariant());

    }

    public async Task<IReadOnlyList<string>> GetLoaderVersionsAsync(
        string loaderType,
        string minecraftVersion,
        string profileId = LauncherProfileStore.DefaultProfileId,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeLoader(loaderType);
        ValidateMinecraftVersion(minecraftVersion);
        ValidateProfileId(profileId);

        if (normalized == "Fabric")
        {
            using var fabricHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            var installer = new FabricInstaller(fabricHttp);
            var loaders = await installer.GetLoaders(minecraftVersion);
            cancellationToken.ThrowIfCancellationRequested();

            var versions = loaders
                .Select(loader => loader.Version)
                .Where(version => !string.IsNullOrWhiteSpace(version))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(version => TryParseVersion(version, out _))
                .OrderByDescending(version => ParseNumericVersion(version))
                .ToList();

            if (versions.Count == 0)
                throw new InvalidOperationException($"Fabric Meta API не вернул версии для Minecraft {minecraftVersion}.");

            return versions;
        }

        if (normalized == "Forge")
        {
            var xml = await _httpClient.GetStringAsync(ForgeMavenMetadata, cancellationToken);
            var document = XDocument.Parse(xml);
            var prefix = minecraftVersion + "-";

            var versions = document.Descendants("version")
                .Select(node => node.Value.Trim())
                .Where(version => version.StartsWith(prefix, StringComparison.Ordinal))
                .Select(version => version[prefix.Length..])
                .Where(version => TryParseVersion(version, out _))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(version => ParseNumericVersion(version))
                .ToList();

            if (versions.Count == 0)
                throw new InvalidOperationException($"На официальном Maven Forge не найдены сборки для Minecraft {minecraftVersion}.");

            return versions;
        }

        var launcher = CreateMinecraftLauncher(GetGameDirectoryForLoader(normalized, minecraftVersion, profileId));
        var neoForgeInstaller = new NeoForgeInstaller(launcher);
        var neoForgeVersions = await neoForgeInstaller.GetForgeVersions(minecraftVersion);
        cancellationToken.ThrowIfCancellationRequested();

        var neoVersions = neoForgeVersions
            .Select(version => version.VersionName)
            .Where(version => !string.IsNullOrWhiteSpace(version))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (neoVersions.Count == 0)
            throw new InvalidOperationException($"Официальный Maven NeoForge не вернул версии для Minecraft {minecraftVersion}.");

        return neoVersions;
    }

    public async Task InstallAndLaunchAsync(
        int ramMb,
        string loaderType,
        string loaderVersion,
        string minecraftVersion,
        string profileId,
        CancellationToken cancellationToken = default,
        bool skipHolikMod = false,
        string? javaPath = null,
        bool fullScreen = false)
    {
        if (_session is null)
            throw new InvalidOperationException("Сначала выбери способ входа и аккаунт.");

        var normalizedLoader = NormalizeLoader(loaderType);
        ValidateMinecraftVersion(minecraftVersion);
        ValidateProfileId(profileId);
        if (string.IsNullOrWhiteSpace(loaderVersion))
            throw new InvalidOperationException("Выбери версию загрузчика.");

        if (!string.IsNullOrWhiteSpace(javaPath))
        {
            javaPath = Path.GetFullPath(javaPath);
            var javaName = Path.GetFileName(javaPath);
            if (!File.Exists(javaPath)
                || (!javaName.Equals("java.exe", StringComparison.OrdinalIgnoreCase)
                    && !javaName.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Выбранный путь Java больше не существует или не указывает на java.exe/javaw.exe.");
            }
        }

        var gameDirectory = GetGameDirectoryForLoader(normalizedLoader, minecraftVersion, profileId);
        var minecraftPath = new MinecraftPath(gameDirectory);
        var minecraftLauncher = CreateMinecraftLauncher(gameDirectory);
        Directory.CreateDirectory(Path.Combine(gameDirectory, "mods"));

        cancellationToken.ThrowIfCancellationRequested();
        StatusChanged?.Invoke($"Устанавливаем Minecraft {minecraftVersion}…");
        ProgressChanged?.Invoke(2);
        await minecraftLauncher.InstallAsync(minecraftVersion, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        string profileName;

        if (normalizedLoader == "Fabric")
        {
            StatusChanged?.Invoke($"Устанавливаем Fabric Loader {loaderVersion}…");
            ProgressChanged?.Invoke(35);

            using var fabricHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            var fabricInstaller = new FabricInstaller(fabricHttp);
            var available = await fabricInstaller.GetLoaders(minecraftVersion);
            var selected = available.FirstOrDefault(item =>
                string.Equals(item.Version, loaderVersion, StringComparison.OrdinalIgnoreCase));

            if (selected is null)
                throw new InvalidOperationException($"Fabric Loader {loaderVersion} больше не доступен для Minecraft {minecraftVersion}.");

            profileName = await fabricInstaller.Install(minecraftVersion, loaderVersion, minecraftPath);
            cancellationToken.ThrowIfCancellationRequested();

            await minecraftLauncher.GetAllVersionsAsync();
            StatusChanged?.Invoke("Проверяем библиотеки Fabric и Java…");
            ProgressChanged?.Invoke(48);
            await minecraftLauncher.InstallAsync(profileName, cancellationToken);

            if (minecraftVersion.Equals(DefaultMinecraftVersion, StringComparison.OrdinalIgnoreCase)
                && !skipHolikMod)
            {
                StatusChanged?.Invoke("Скачиваем HolikMod с GitHub…");
                ProgressChanged?.Invoke(65);
                await InstallLatestHolikModAsync(gameDirectory, cancellationToken);
            }
            else if (skipHolikMod)
            {
                StatusChanged?.Invoke("Пропускаем установку HolikMod по настройке.");
                ProgressChanged?.Invoke(65);
            }
            else
            {
                StatusChanged?.Invoke($"HolikMod пока не поддерживает Minecraft {minecraftVersion}; устанавливаем чистый Fabric.");
                ProgressChanged?.Invoke(65);
            }

            StatusChanged?.Invoke("Устанавливаем совместимую версию Fabric API…");
            ProgressChanged?.Invoke(76);
            await InstallLatestModrinthJarAsync(
                gameDirectory,
                "fabric-api",
                "fabric-api",
                minecraftVersion.Equals(DefaultMinecraftVersion, StringComparison.OrdinalIgnoreCase)
                    ? "0.141.6"
                    : "0.0.0",
                minecraftVersion,
                cancellationToken);

            StatusChanged?.Invoke("Завершаем подготовку Fabric…");
            ProgressChanged?.Invoke(88);
        }
        else if (normalizedLoader == "Forge")
        {
            StatusChanged?.Invoke($"Устанавливаем Minecraft Forge {loaderVersion}…");
            ProgressChanged?.Invoke(35);
            profileName = await InstallForgeAsync(
                minecraftLauncher,
                gameDirectory,
                loaderVersion,
                minecraftVersion,
                javaPath,
                cancellationToken);

            await minecraftLauncher.GetAllVersionsAsync();
            StatusChanged?.Invoke("Проверяем библиотеки Forge…");
            ProgressChanged?.Invoke(76);
            await minecraftLauncher.InstallAsync(profileName, cancellationToken);

            StatusChanged?.Invoke("Forge установлен. HolikMod пока совместим только с Fabric.");
            ProgressChanged?.Invoke(88);
        }
        else
        {
            StatusChanged?.Invoke($"Устанавливаем NeoForge {loaderVersion}…");
            ProgressChanged?.Invoke(35);

            var neoForgeInstaller = new NeoForgeInstaller(minecraftLauncher);
            var available = await neoForgeInstaller.GetForgeVersions(minecraftVersion);
            if (!available.Any(item =>
                    string.Equals(item.VersionName, loaderVersion, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"NeoForge {loaderVersion} больше не доступен для Minecraft {minecraftVersion}.");
            }

            var fileProgress = new Progress<InstallerProgressChangedEventArgs>(args =>
            {
                if (args.TotalTasks > 0)
                {
                    ProgressChanged?.Invoke(
                        Math.Clamp(35 + 40.0 * args.ProgressedTasks / args.TotalTasks, 35, 75));
                }

                StatusChanged?.Invoke($"NeoForge: {args.Name}");
            });
            var byteProgress = new Progress<ByteProgress>(args =>
                ProgressChanged?.Invoke(Math.Clamp(35 + args.ToRatio() * 40.0, 35, 75)));

            profileName = await neoForgeInstaller.Install(
                minecraftVersion,
                loaderVersion,
                new NeoForgeInstallOptions
                {
                    FileProgress = fileProgress,
                    ByteProgress = byteProgress,
                    CancellationToken = cancellationToken
                });

            cancellationToken.ThrowIfCancellationRequested();
            await minecraftLauncher.GetAllVersionsAsync();
            StatusChanged?.Invoke("Проверяем библиотеки NeoForge…");
            ProgressChanged?.Invoke(80);
            await minecraftLauncher.InstallAsync(profileName, cancellationToken);

            StatusChanged?.Invoke("NeoForge установлен. HolikMod пока совместим только с Fabric.");
            ProgressChanged?.Invoke(88);
        }

        cancellationToken.ThrowIfCancellationRequested();
        StatusChanged?.Invoke($"Запускаем Minecraft {minecraftVersion} ({normalizedLoader})…");
        ProgressChanged?.Invoke(96);

        var launchOptions = new MLaunchOption
        {
            Session = _session,
            MinimumRamMb = Math.Min(1024, ramMb / 2),
            MaximumRamMb = ramMb,
            JavaPath = javaPath,
            FullScreen = fullScreen,
            VersionType = $"HolikLauncher-{normalizedLoader}"
        };

        var process = await minecraftLauncher.BuildProcessAsync(
            profileName,
            launchOptions,
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        if (!process.Start())
            throw new InvalidOperationException("Windows не смог запустить процесс Minecraft.");

        ProgressChanged?.Invoke(100);
        StatusChanged?.Invoke("Minecraft запущен!");
    }

    private MinecraftLauncher CreateMinecraftLauncher(string gameDirectory)
    {
        var launcher = new MinecraftLauncher(new MinecraftPath(gameDirectory));

        launcher.FileProgressChanged += (_, args) =>
        {
            if (args.TotalTasks > 0)
            {
                var percent = 100.0 * args.ProgressedTasks / args.TotalTasks;
                ProgressChanged?.Invoke(Math.Clamp(percent, 0, 100));
            }

            StatusChanged?.Invoke($"Загрузка: {args.Name}");
        };

        launcher.ByteProgressChanged += (_, args) =>
            ProgressChanged?.Invoke(Math.Clamp(args.ToRatio() * 100.0, 0, 100));

        return launcher;
    }

    private async Task<string> InstallForgeAsync(
        MinecraftLauncher launcher,
        string gameDirectory,
        string forgeVersion,
        string minecraftVersion,
        string? customJavaPath,
        CancellationToken cancellationToken)
    {
        var artifactVersion = $"{minecraftVersion}-{forgeVersion}";
        var downloadUri = new Uri(
            $"https://maven.minecraftforge.net/net/minecraftforge/forge/{artifactVersion}/forge-{artifactVersion}-installer.jar");

        var installerDirectory = Path.Combine(_rootDirectory, "installers");
        Directory.CreateDirectory(installerDirectory);
        var installerPath = Path.Combine(installerDirectory, $"forge-{artifactVersion}-installer.jar");
        var temporaryPath = installerPath + ".download";

        using (var response = await _httpClient.GetAsync(
                   downloadUri,
                   HttpCompletionOption.ResponseHeadersRead,
                   cancellationToken))
        {
            response.EnsureSuccessStatusCode();

            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is null
                || finalUri.Scheme != Uri.UriSchemeHttps
                || !finalUri.Host.Equals("maven.minecraftforge.net", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Ссылка на установщик Forge не прошла проверку домена.");
            }

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var destination = new FileStream(
                temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None,
                81920, useAsync: true);
            await source.CopyToAsync(destination, cancellationToken);
            await destination.FlushAsync(cancellationToken);
        }

        try
        {
            using (var archive = new ZipArchive(File.OpenRead(temporaryPath), ZipArchiveMode.Read))
            {
                if (!archive.Entries.Any(entry =>
                        entry.FullName.Equals("META-INF/MANIFEST.MF", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Скачанный установщик Forge не является корректным JAR.");
            }

            File.Move(temporaryPath, installerPath, true);
        }
        catch
        {
            try { File.Delete(temporaryPath); } catch { }
            throw;
        }

        var baseVersion = await launcher.GetVersionAsync(minecraftVersion, cancellationToken);
        var javaPath = string.IsNullOrWhiteSpace(customJavaPath)
            ? launcher.GetJavaPath(baseVersion) ?? launcher.GetDefaultJavaPath()
            : Path.GetFullPath(customJavaPath);

        if (string.IsNullOrWhiteSpace(javaPath) || !File.Exists(javaPath))
        {
            throw new InvalidOperationException(
                "Не удалось найти Java 21 для установщика Forge. Сначала установи Java 21 и повтори запуск.");
        }

        if (Path.GetFileName(javaPath).Equals("javaw.exe", StringComparison.OrdinalIgnoreCase))
        {
            var consoleJava = Path.Combine(Path.GetDirectoryName(javaPath)!, "java.exe");
            if (File.Exists(consoleJava))
                javaPath = consoleJava;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = javaPath,
            WorkingDirectory = gameDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("-jar");
        startInfo.ArgumentList.Add(installerPath);
        startInfo.ArgumentList.Add("--installClient");
        startInfo.ArgumentList.Add(gameDirectory);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException("Не удалось запустить официальный установщик Forge.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        var output = await stdoutTask;
        var error = await stderrTask;
        if (process.ExitCode != 0)
        {
            var details = string.IsNullOrWhiteSpace(error) ? output : error;
            if (details.Length > 3000)
                details = details[^3000..];

            throw new InvalidOperationException(
                $"Установщик Forge завершился с кодом {process.ExitCode}.\n{details}");
        }

        return $"{minecraftVersion}-forge-{forgeVersion}";
    }

    private static void ValidateProfileId(string profileId)
    {
        if (profileId != LauncherProfileStore.DefaultProfileId
            && !Guid.TryParseExact(profileId, "N", out _))
        {
            throw new ArgumentException("Недопустимый идентификатор игрового профиля.", nameof(profileId));
        }
    }

    private static bool IsSafeMinecraftVersion(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
               && Regex.IsMatch(value, "^[0-9A-Za-z._-]{1,32}$", RegexOptions.CultureInvariant);
    }

    private static void ValidateMinecraftVersion(string minecraftVersion)
    {
        if (!IsSafeMinecraftVersion(minecraftVersion))
            throw new ArgumentException("Недопустимый идентификатор версии Minecraft.", nameof(minecraftVersion));
    }

    private sealed class MinecraftVersionManifest
    {
        [JsonPropertyName("versions")]
        public List<MinecraftVersionEntry> Versions { get; set; } = new();
    }

    private sealed class MinecraftVersionEntry
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("type")]
        public string Type { get; set; } = "";
    }

    private static string NormalizeLoader(string loaderType)
    {
        if (loaderType.Equals("Fabric", StringComparison.OrdinalIgnoreCase))
            return "Fabric";
        if (loaderType.Equals("Forge", StringComparison.OrdinalIgnoreCase))
            return "Forge";
        if (loaderType.Equals("NeoForge", StringComparison.OrdinalIgnoreCase)
            || loaderType.Equals("Neo Forge", StringComparison.OrdinalIgnoreCase))
            return "NeoForge";

        throw new ArgumentException("Неизвестный загрузчик Minecraft.", nameof(loaderType));
    }

    private static Version ParseNumericVersion(string value)
    {
        var numeric = value.Split('-', '+')[0];
        return Version.TryParse(numeric, out var parsed)
            ? parsed
            : new Version(0, 0, 0);
    }

    private async Task InstallLatestHolikModAsync(string gameDirectory, CancellationToken cancellationToken)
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

        await SaveManagedJarAsync(gameDirectory, "HolikMod-", fileName, bytes, cancellationToken);
    }

    private async Task InstallLatestModrinthJarAsync(
        string gameDirectory,
        string projectSlug,
        string managedPrefix,
        string minimumVersion,
        string minecraftVersion,
        CancellationToken cancellationToken)
    {
        var gameVersions = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { minecraftVersion }));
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
                $"На Modrinth не найден совместимый JAR для {projectSlug} и Minecraft {minecraftVersion}.");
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

        await SaveManagedJarAsync(gameDirectory, managedPrefix, selectedFile.Filename, bytes, cancellationToken);
    }

    private async Task SaveManagedJarAsync(
        string gameDirectory,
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

        var modsDirectory = Path.Combine(gameDirectory, "mods");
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

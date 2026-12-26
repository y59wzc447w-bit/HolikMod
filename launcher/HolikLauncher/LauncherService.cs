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
        "https://api.github.com/repos/y59wzc447w-bit/HolikMod/releases?per_page=100";
    private const string QuiltInstallerMavenMetadata =
        "https://maven.quiltmc.org/repository/release/org/quiltmc/quilt-installer/maven-metadata.xml";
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

    public async Task<string?> TryRestoreMicrosoftSessionAsync()
    {
        var loginHandler = new JELoginHandlerBuilder()
            .WithAccountManager(Path.Combine(_rootDirectory, "accounts.json"))
            .Build();

        try
        {
            // AuthenticateSilently refreshes the most recently saved account without opening a login window.
            _session = await loginHandler.AuthenticateSilently();
            if (string.IsNullOrWhiteSpace(_session.Username))
            {
                _session = null;
                return null;
            }

            return _session.Username;
        }
        catch
        {
            // Missing/expired saved account is not fatal: the user can sign in interactively.
            _session = null;
            return null;
        }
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

    public async Task<IReadOnlyList<HolikModBuildInfo>> GetHolikModBuildsAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, HolikModReleasesApi);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await _httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GitHub вернул некорректный список релизов HolikMod.");

        var builds = new List<HolikModBuildInfo>();
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if ((release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                || (release.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True))
                continue;

            var tag = release.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag) || tag.Length > 100
                || !Regex.IsMatch(tag, "^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant))
                continue;

            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)
                    || !name.StartsWith("HolikMod-", StringComparison.OrdinalIgnoreCase)
                    || !name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("sources", StringComparison.OrdinalIgnoreCase))
                    continue;

                var url = asset.TryGetProperty("browser_download_url", out var urlElement) ? urlElement.GetString() : null;
                if (string.IsNullOrWhiteSpace(url))
                    continue;

                var digest = asset.TryGetProperty("digest", out var digestElement) ? digestElement.GetString() : null;
                var publishedAt = DateTimeOffset.MinValue;
                if (release.TryGetProperty("published_at", out var published)
                    && DateTimeOffset.TryParse(published.GetString(), out var parsed))
                    publishedAt = parsed;

                var displayName = release.TryGetProperty("name", out var releaseName)
                    ? releaseName.GetString()
                    : null;

                builds.Add(new HolikModBuildInfo(
                    tag, string.IsNullOrWhiteSpace(displayName) ? tag : displayName!,
                    name, url, digest, publishedAt));
                break;
            }
        }

        return builds.OrderByDescending(item => item.PublishedAt)
            .ThenByDescending(item => item.TagName, StringComparer.OrdinalIgnoreCase)
            .ToList();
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
                    "Quilt" => Path.Combine(_rootDirectory, "game-quilt"),
                    "Forge" => Path.Combine(_rootDirectory, "game-forge"),
                    "NeoForge" => Path.Combine(_rootDirectory, "game-neoforge"),
                    _ => throw new ArgumentOutOfRangeException(nameof(loaderType))
                };
            }

            return Path.Combine(_rootDirectory, "instances", minecraftVersion, normalizedLoader.ToLowerInvariant());
        }

        return Path.Combine(_rootDirectory, "profiles", profileId, minecraftVersion, normalizedLoader.ToLowerInvariant());

    }

    public bool IsMinecraftVersionInstalled(string gameDirectory, string minecraftVersion)
    {
        ValidateMinecraftVersion(minecraftVersion);
        if (string.IsNullOrWhiteSpace(gameDirectory))
            return false;

        var versionDirectory = Path.Combine(gameDirectory, "versions", minecraftVersion);
        var versionJson = Path.Combine(versionDirectory, minecraftVersion + ".json");
        var versionJar = Path.Combine(versionDirectory, minecraftVersion + ".jar");
        return File.Exists(versionJson)
               && File.Exists(versionJar)
               && new FileInfo(versionJar).Length > 0;
    }

    public bool IsHolikModInstalled(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
            return false;

        var modsDirectory = Path.Combine(gameDirectory, "mods");
        return Directory.Exists(modsDirectory)
               && Directory.EnumerateFiles(
                   modsDirectory, "HolikMod-*.jar", SearchOption.TopDirectoryOnly).Any();
    }

    public string? GetInstalledHolikModFileName(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
            return null;

        var modsDirectory = Path.Combine(gameDirectory, "mods");
        if (!Directory.Exists(modsDirectory))
            return null;

        return Directory.EnumerateFiles(
                modsDirectory, "HolikMod-*.jar", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .OrderByDescending(name => name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    public bool IsHolikModUpdateAvailable(string gameDirectory, HolikModBuildInfo? latestBuild)
    {
        if (latestBuild is null)
            return false;

        var installedFileName = GetInstalledHolikModFileName(gameDirectory);
        return installedFileName is not null
               && !installedFileName.Equals(
                   Path.GetFileName(latestBuild.FileName),
                   StringComparison.OrdinalIgnoreCase);
    }

    public async Task UpdateHolikModToLatestAsync(
        string gameDirectory,
        CancellationToken cancellationToken = default)
    {
        await InstallHolikModBuildAsync(gameDirectory, selectedTag: null, cancellationToken);
        ProgressChanged?.Invoke(100);
    }

    public int RemoveHolikMod(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
            return 0;

        var modsDirectory = Path.Combine(gameDirectory, "mods");
        if (!Directory.Exists(modsDirectory))
            return 0;

        var files = Directory.EnumerateFiles(
            modsDirectory, "HolikMod-*.jar", SearchOption.TopDirectoryOnly).ToList();
        foreach (var file in files)
            File.Delete(file);

        return files.Count;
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

        if (normalized == "Quilt")
        {
            var quiltUrl = $"https://meta.quiltmc.org/v3/versions/loader/{Uri.EscapeDataString(minecraftVersion)}";
            using var response = await _httpClient.GetAsync(quiltUrl, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Quilt Meta API вернул некорректный список версий.");

            var quiltVersions = document.RootElement.EnumerateArray()
                .Select(item => item.TryGetProperty("loader", out var loader)
                                && loader.TryGetProperty("version", out var value)
                    ? value.GetString()
                    : null)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(version => ParseNumericVersion(version))
                .ThenByDescending(version => version, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (quiltVersions.Count == 0)
                throw new InvalidOperationException($"Quilt Meta API не вернул загрузчики для Minecraft {minecraftVersion}.");
            return quiltVersions;
        }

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
        bool fullScreen = false,
        string? holikModBuildTag = null)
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
            if (!File.Exists(javaPath) || !IsJavaExecutableName(javaName))
            {
                var expected = OperatingSystem.IsWindows() ? "java.exe/javaw.exe" : "java";
                throw new InvalidOperationException(
                    $"Выбранный путь Java больше не существует или не указывает на исполняемый файл {expected}.");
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

        if (normalizedLoader == "Quilt")
        {
            StatusChanged?.Invoke($"Устанавливаем Quilt Loader {loaderVersion}…");
            ProgressChanged?.Invoke(35);
            profileName = await InstallQuiltAsync(
                minecraftLauncher, gameDirectory, minecraftVersion, loaderVersion, javaPath, cancellationToken);
            await minecraftLauncher.GetAllVersionsAsync();
            StatusChanged?.Invoke("Проверяем библиотеки Quilt…");
            ProgressChanged?.Invoke(76);
            await minecraftLauncher.InstallAsync(profileName, cancellationToken);
            StatusChanged?.Invoke("Quilt установлен. Для некоторых модов понадобится Quilt Standard Libraries.");
            ProgressChanged?.Invoke(88);
        }
        else if (normalizedLoader == "Fabric")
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
                await InstallHolikModBuildAsync(gameDirectory, holikModBuildTag, cancellationToken);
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
        StatusChanged?.Invoke("Определяем Java для Minecraft…");
        var resolvedJavaPath = await ResolveJavaPathAsync(
            minecraftLauncher, minecraftVersion, javaPath, cancellationToken);

        StatusChanged?.Invoke($"Запускаем Minecraft {minecraftVersion} ({normalizedLoader})…");
        ProgressChanged?.Invoke(96);

        var launchOptions = new MLaunchOption
        {
            Session = _session,
            MinimumRamMb = Math.Min(1024, ramMb / 2),
            MaximumRamMb = ramMb,
            JavaPath = resolvedJavaPath,
            FullScreen = fullScreen,
            VersionType = $"HolikLauncher-{normalizedLoader}"
        };

        var process = await minecraftLauncher.BuildProcessAsync(
            profileName,
            launchOptions,
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        if (!process.Start())
            throw new InvalidOperationException("Операционная система не смогла запустить процесс Minecraft.");

        ProgressChanged?.Invoke(100);
        StatusChanged?.Invoke("Minecraft запущен!");
    }

    private async Task<string> ResolveJavaPathAsync(
        MinecraftLauncher launcher,
        string minecraftVersion,
        string? preferredJavaPath,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(preferredJavaPath))
        {
            var selected = Path.GetFullPath(preferredJavaPath);
            if (File.Exists(selected))
                return selected;

            throw new InvalidOperationException(
                $"Указанный в настройках файл Java не найден: {selected}");
        }

        string? managedJavaPath = null;
        string? defaultJavaPath = null;

        try
        {
            var version = await launcher.GetVersionAsync(minecraftVersion, cancellationToken);
            managedJavaPath = launcher.GetJavaPath(version);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // If the launcher-managed runtime is unavailable, try its default and system Java.
        }

        try
        {
            defaultJavaPath = launcher.GetDefaultJavaPath();
        }
        catch
        {
            // Continue with JAVA_HOME and PATH.
        }

        var candidates = new[]
        {
            managedJavaPath,
            defaultJavaPath,
            FindSystemJavaPath()
        };

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            try
            {
                var fullPath = Path.GetFullPath(candidate);
                var fileName = Path.GetFileName(fullPath);
                if (File.Exists(fullPath) && IsJavaExecutableName(fileName))
                {
                    return fullPath;
                }
            }
            catch
            {
                // Ignore unusable candidates and continue to the next source.
            }
        }

        var javaHint = OperatingSystem.IsWindows()
            ? "Выбери javaw.exe или java.exe в настройках."
            : "Установи Java через пакетный менеджер или укажи полный путь к java.";
        throw new InvalidOperationException(
            $"Не удалось автоматически найти Java для Minecraft {minecraftVersion}.\n\n"
            + javaHint + " Установи Java, подходящую для выбранной версии Minecraft.");
    }

    private static bool IsJavaExecutableName(string fileName)
    {
        if (OperatingSystem.IsWindows())
        {
            return fileName.Equals("java.exe", StringComparison.OrdinalIgnoreCase)
                   || fileName.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase);
        }

        return fileName.Equals("java", StringComparison.Ordinal);
    }

    private static string[] GetJavaExecutableNames()
    {
        return OperatingSystem.IsWindows()
            ? new[] { "javaw.exe", "java.exe" }
            : new[] { "java" };
    }

    private static string? FindSystemJavaPath()
    {
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
        {
            foreach (var executable in GetJavaExecutableNames())
            {
                var candidate = Path.Combine(javaHome, "bin", executable);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        var pathValue = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathValue))
        {
            foreach (var directory in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (var executable in new[] { "javaw.exe", "java.exe" })
                {
                    try
                    {
                        var candidate = Path.Combine(directory.Trim(), executable);
                        if (File.Exists(candidate))
                            return candidate;
                    }
                    catch
                    {
                        // Ignore malformed PATH entries.
                    }
                }
            }
        }

        return null;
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

        if (OperatingSystem.IsWindows()
            && Path.GetFileName(javaPath).Equals("javaw.exe", StringComparison.OrdinalIgnoreCase))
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
        if (loaderType.Equals("Quilt", StringComparison.OrdinalIgnoreCase))
            return "Quilt";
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

    private async Task InstallHolikModBuildAsync(
        string gameDirectory,
        string? selectedTag,
        CancellationToken cancellationToken)
    {
        var builds = await GetHolikModBuildsAsync(cancellationToken);
        if (builds.Count == 0)
            throw new InvalidOperationException("В релизах GitHub не найдено сборок HolikMod с JAR-файлом.");

        var build = string.IsNullOrWhiteSpace(selectedTag)
            ? builds[0]
            : builds.FirstOrDefault(item => item.TagName.Equals(selectedTag, StringComparison.OrdinalIgnoreCase));
        if (build is null)
            throw new InvalidOperationException($"Сборка HolikMod {selectedTag} больше не найдена.");

        var uri = new Uri(build.DownloadUrl);
        var expectedPrefix = $"/y59wzc447w-bit/HolikMod/releases/download/{build.TagName}/";
        if (uri.Scheme != Uri.UriSchemeHttps
            || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || !uri.AbsolutePath.StartsWith(expectedPrefix, StringComparison.Ordinal))
            throw new InvalidDataException("Ссылка выбранной сборки HolikMod не прошла проверку.");

        StatusChanged?.Invoke($"Скачиваем HolikMod {build.DisplayName}…");
        var bytes = await _httpClient.GetByteArrayAsync(uri, cancellationToken);
        if (bytes.Length < 4 || bytes[0] != (byte)'P' || bytes[1] != (byte)'K')
            throw new InvalidDataException("Скачанный файл HolikMod не является корректным JAR.");

        if (!string.IsNullOrWhiteSpace(build.Digest)
            && build.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!actual.Equals(build.Digest["sha256:".Length..], StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256 выбранной сборки HolikMod не совпал.");
        }

        using (var jar = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            if (!jar.Entries.Any(entry => entry.FullName.Equals("fabric.mod.json", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("В JAR выбранной сборки не найден fabric.mod.json.");
        }

        var safeFileName = Path.GetFileName(build.FileName);
        if (!safeFileName.Equals(build.FileName, StringComparison.Ordinal)
            || !safeFileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("GitHub вернул недопустимое имя JAR-файла.");

        await SaveManagedJarAsync(gameDirectory, "HolikMod-", safeFileName, bytes, cancellationToken);
    }

    private async Task<string> InstallQuiltAsync(
        MinecraftLauncher launcher,
        string gameDirectory,
        string minecraftVersion,
        string loaderVersion,
        string? customJavaPath,
        CancellationToken cancellationToken)
    {
        if (!Regex.IsMatch(loaderVersion, "^[0-9A-Za-z.+_-]{1,64}$", RegexOptions.CultureInvariant))
            throw new InvalidDataException("Quilt вернул недопустимый номер версии загрузчика.");

        var profileUrl = new Uri(
            $"https://meta.quiltmc.org/v3/versions/loader/{Uri.EscapeDataString(minecraftVersion)}/{Uri.EscapeDataString(loaderVersion)}/profile/json");
        StatusChanged?.Invoke($"Получаем профиль Quilt {loaderVersion}…");
        var profileBytes = await _httpClient.GetByteArrayAsync(profileUrl, cancellationToken);

        using var document = JsonDocument.Parse(profileBytes);
        var root = document.RootElement;
        var profileName = root.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
        var inheritedVersion = root.TryGetProperty("inheritsFrom", out var inheritsElement)
            ? inheritsElement.GetString()
            : null;
        var mainClass = root.TryGetProperty("mainClass", out var mainClassElement)
            ? mainClassElement.GetString()
            : null;

        var expectedProfileName = $"quilt-loader-{loaderVersion}-{minecraftVersion}";
        if (!string.Equals(profileName, expectedProfileName, StringComparison.Ordinal)
            || !string.Equals(inheritedVersion, minecraftVersion, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(mainClass)
            || !root.TryGetProperty("libraries", out var libraries)
            || libraries.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Quilt Meta API вернул неполный или неожиданный профиль запуска.");
        }

        if (!libraries.EnumerateArray().Any(library =>
                library.TryGetProperty("name", out var nameElement)
                && nameElement.GetString()?.StartsWith("org.quiltmc:quilt-loader:", StringComparison.OrdinalIgnoreCase) == true))
        {
            throw new InvalidDataException("В профиле Quilt не найден сам Quilt Loader.");
        }

        var profileDirectory = Path.Combine(gameDirectory, "versions", profileName!);
        Directory.CreateDirectory(profileDirectory);
        var profilePath = Path.Combine(profileDirectory, profileName + ".json");
        var temporaryProfilePath = profilePath + ".download";
        try
        {
            await File.WriteAllBytesAsync(temporaryProfilePath, profileBytes, cancellationToken);
            File.Move(temporaryProfilePath, profilePath, true);

            var placeholderJar = Path.Combine(profileDirectory, profileName + ".jar");
            if (!File.Exists(placeholderJar))
                await File.WriteAllBytesAsync(placeholderJar, Array.Empty<byte>(), cancellationToken);
        }
        catch
        {
            try { File.Delete(temporaryProfilePath); } catch { }
            throw;
        }

        StatusChanged?.Invoke("Профиль Quilt создан. Загружаем обязательные библиотеки…");
        ProgressChanged?.Invoke(70);
        return profileName!;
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

public sealed record HolikModBuildInfo(
    string TagName,
    string DisplayName,
    string FileName,
    string DownloadUrl,
    string? Digest,
    DateTimeOffset PublishedAt);

using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HolikLauncher;

public sealed class ModrinthService
{
    private const string ApiBase = "https://api.modrinth.com/v2";
    private const int MaxDependencyDepth = 12;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly HttpClient _httpClient;
    private readonly string _modsDirectory;
    private readonly string _manifestPath;
    private readonly string _loaderId;
    private readonly string _loaderName;
    private readonly string _minecraftVersion;
    private readonly string _profileId;

    public ModrinthService(string loaderType, string minecraftVersion, string profileId, string gameDirectory)
    {
        _loaderName = loaderType;
        _minecraftVersion = minecraftVersion;
        _profileId = profileId;
        if (string.IsNullOrWhiteSpace(_minecraftVersion)
            || _minecraftVersion.Length > 32
            || _minecraftVersion.Any(ch => !char.IsLetterOrDigit(ch) && ch != '.' && ch != '_' && ch != '-'))
        {
            throw new ArgumentException("Недопустимая версия Minecraft.", nameof(minecraftVersion));
        }

        _loaderId = loaderType.ToLowerInvariant() switch
        {
            "fabric" => "fabric",
            "quilt" => "quilt",
            "forge" => "forge",
            "neoforge" => "neoforge",
            _ => throw new ArgumentException("Неизвестный загрузчик Modrinth.", nameof(loaderType))
        };

        var launcherDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "HolikLauncher");

        _modsDirectory = Path.Combine(gameDirectory, "mods");
        var safeVersion = _minecraftVersion.Replace('.', '_');
        var profileSuffix = _profileId == LauncherProfileStore.DefaultProfileId
            ? ""
            : $"-{_profileId}";
        _manifestPath = Path.Combine(launcherDirectory, $"modrinth-installed-{_loaderId}-{safeVersion}{profileSuffix}.json");
        Directory.CreateDirectory(_modsDirectory);

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "HolikLauncher/0.2.0 (https://github.com/y59wzc447w-bit/HolikMod)");
        _httpClient.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public async Task<ModrinthSearchPage> SearchAsync(
        string query,
        int offset = 0,
        string sort = "downloads",
        CancellationToken cancellationToken = default)
    {
        const int pageSize = 100;
        offset = Math.Max(0, offset);

        var safeSort = sort switch
        {
            "relevance" => "relevance",
            "downloads" => "downloads",
            "follows" => "follows",
            "newest" => "newest",
            "updated" => "updated",
            _ => "downloads"
        };

        var facets = JsonSerializer.Serialize(new[]
        {
            new[] { "project_type:mod" },
            new[] { $"versions:{_minecraftVersion}" },
            new[] { $"categories:{_loaderId}" }
        });

        var normalizedQuery = (query ?? string.Empty).Trim();
        var url = $"{ApiBase}/search?query={Uri.EscapeDataString(normalizedQuery)}"
                  + $"&facets={Uri.EscapeDataString(facets)}"
                  + $"&limit={pageSize}&offset={offset}&index={safeSort}";

        using var response = await _httpClient.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var result = await JsonSerializer.DeserializeAsync<SearchResponse>(
            stream, JsonOptions, cancellationToken);

        if (result is null)
            throw new InvalidDataException("Modrinth вернул пустой ответ поиска.");

        var projects = result.Hits
            .Where(hit => !string.IsNullOrWhiteSpace(hit.ProjectId)
                          && !string.IsNullOrWhiteSpace(hit.Title))
            .Select(hit => new ModrinthProject
            {
                ProjectId = hit.ProjectId,
                Slug = hit.Slug,
                Title = hit.Title,
                Author = hit.Author,
                Description = hit.Description,
                Downloads = hit.Downloads,
                IconUrl = hit.IconUrl,
                Categories = hit.Categories ?? new List<string>()
            })
            .ToList();

        return new ModrinthSearchPage
        {
            Projects = projects,
            Offset = result.Offset,
            Limit = result.Limit > 0 ? result.Limit : pageSize,
            TotalHits = Math.Max(result.TotalHits, result.Offset + projects.Count)
        };
    }

    public async Task InstallProjectAsync(
        ModrinthProject project,
        Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);

        var installedProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        progress?.Invoke($"Получаем версии {project.Title}…");

        await InstallProjectRecursiveAsync(
            project.ProjectId,
            project.Title,
            installedProjects,
            progress,
            cancellationToken,
            0);
    }

    public IReadOnlyList<InstalledMod> GetInstalledMods()
    {
        Directory.CreateDirectory(_modsDirectory);
        var manifest = ReadManifest();
        var manifestEntries = manifest.Mods ?? new List<InstalledModRecord>();
        var byFileName = manifestEntries
            .GroupBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

        return Directory.EnumerateFiles(_modsDirectory, "*.jar")
            .Select(path =>
            {
                var fileName = Path.GetFileName(path);
                byFileName.TryGetValue(fileName, out var metadata);
                var isProtected = IsProtectedFile(fileName);

                return new InstalledMod
                {
                    FileName = fileName,
                    DisplayName = metadata?.Title ?? Path.GetFileNameWithoutExtension(fileName),
                    Version = metadata?.Version ?? "Локальный файл",
                    IsProtected = isProtected
                };
            })
            .OrderBy(mod => mod.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void RemoveMod(InstalledMod mod)
    {
        ArgumentNullException.ThrowIfNull(mod);

        var fileName = Path.GetFileName(mod.FileName);
        if (!fileName.Equals(mod.FileName, StringComparison.Ordinal)
            || !fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Недопустимое имя файла мода.");
        }

        if (IsProtectedFile(fileName))
        {
            throw new InvalidOperationException(
                "Этот файл нужен лаунчеру для работы HolikMod или Fabric API и не может быть удалён здесь.");
        }

        var path = Path.Combine(_modsDirectory, fileName);
        if (File.Exists(path))
            File.Delete(path);

        var manifest = ReadManifest();
        manifest.Mods.RemoveAll(entry =>
            entry.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
        WriteManifest(manifest);
    }

    private async Task InstallProjectRecursiveAsync(
        string projectId,
        string displayName,
        HashSet<string> installedProjects,
        Action<string>? progress,
        CancellationToken cancellationToken,
        int depth)
    {
        if (depth > MaxDependencyDepth)
            throw new InvalidOperationException("Слишком много уровней обязательных зависимостей мода.");

        if (!installedProjects.Add(projectId))
            return;

        var version = await GetLatestCompatibleVersionAsync(projectId, cancellationToken);
        await InstallVersionRecursiveAsync(
            version,
            displayName,
            installedProjects,
            progress,
            cancellationToken,
            depth);
    }

    private async Task InstallVersionRecursiveAsync(
        ModrinthVersion version,
        string displayName,
        HashSet<string> installedProjects,
        Action<string>? progress,
        CancellationToken cancellationToken,
        int depth)
    {
        if (depth > MaxDependencyDepth)
            throw new InvalidOperationException("Слишком много уровней обязательных зависимостей.");

        EnsureCompatible(version);

        foreach (var dependency in version.Dependencies ?? new List<ModrinthDependency>())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!dependency.DependencyType.Equals("required", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.IsNullOrWhiteSpace(dependency.VersionId))
            {
                var fixedVersion = await GetVersionByIdAsync(
                    dependency.VersionId, cancellationToken);
                EnsureCompatible(fixedVersion);

                var dependencyId = string.IsNullOrWhiteSpace(fixedVersion.ProjectId)
                    ? dependency.ProjectId
                    : fixedVersion.ProjectId;

                if (!string.IsNullOrWhiteSpace(dependencyId)
                    && installedProjects.Add(dependencyId))
                {
                    await InstallVersionRecursiveAsync(
                        fixedVersion,
                        dependency.FileName ?? fixedVersion.Name,
                        installedProjects,
                        progress,
                        cancellationToken,
                        depth + 1);
                }
            }
            else if (!string.IsNullOrWhiteSpace(dependency.ProjectId))
            {
                await InstallProjectRecursiveAsync(
                    dependency.ProjectId,
                    dependency.FileName ?? dependency.ProjectId,
                    installedProjects,
                    progress,
                    cancellationToken,
                    depth + 1);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await InstallVersionFileAsync(version, displayName, progress, cancellationToken);
    }

    private async Task<ModrinthVersion> GetLatestCompatibleVersionAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        var gameVersions = Uri.EscapeDataString($"[\"{_minecraftVersion}\"]");
        var loaders = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { _loaderId }));
        var url = $"{ApiBase}/project/{Uri.EscapeDataString(projectId)}/version"
                  + $"?game_versions={gameVersions}&loaders={loaders}";

        using var response = await _httpClient.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();

        var versions = await response.Content.ReadFromJsonAsync<List<ModrinthVersion>>(
            JsonOptions, cancellationToken);

        var selected = versions?
            .Where(version => version.GameVersions.Contains(_minecraftVersion)
                              && version.Loaders.Contains(_loaderId, StringComparer.OrdinalIgnoreCase))
            .OrderBy(version => version.VersionType.Equals("release", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(version => version.DatePublished)
            .FirstOrDefault();

        return selected ?? throw new InvalidOperationException(
            $"Для {projectId} не найдена версия {_loaderName} под Minecraft {_minecraftVersion}.");
    }

    private async Task<ModrinthVersion> GetVersionByIdAsync(
        string versionId,
        CancellationToken cancellationToken)
    {
        var url = $"{ApiBase}/version/{Uri.EscapeDataString(versionId)}";
        using var response = await _httpClient.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();

        var version = await response.Content.ReadFromJsonAsync<ModrinthVersion>(
            JsonOptions, cancellationToken);

        return version ?? throw new InvalidDataException("Modrinth вернул пустую информацию о зависимости.");
    }

    private void EnsureCompatible(ModrinthVersion version)
    {
        if (!version.GameVersions.Contains(_minecraftVersion)
            || !version.Loaders.Contains(_loaderId, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Зависимость {version.Name} несовместима с {_loaderName} для Minecraft {_minecraftVersion}.");
        }
    }

    private async Task InstallVersionFileAsync(
        ModrinthVersion version,
        string displayName,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        var file = version.Files?
            .FirstOrDefault(item => item.Primary && item.Filename.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            ?? version.Files?.FirstOrDefault(item =>
                item.Filename.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));

        if (file is null)
        {
            throw new InvalidOperationException(
                $"В версии {version.Name} не найден JAR-файл.");
        }

        var downloadUri = new Uri(file.Url);
        EnsureModrinthDownloadUri(downloadUri);

        progress?.Invoke($"Скачиваем {displayName} ({version.VersionNumber})…");

        using var response = await _httpClient.GetAsync(
            downloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var finalUri = response.RequestMessage?.RequestUri;
        if (finalUri is null)
            throw new InvalidDataException("Не удалось проверить адрес загрузки Modrinth.");
        EnsureModrinthDownloadUri(finalUri);

        if (response.Content.Headers.ContentLength is > 268435456)
            throw new InvalidDataException("Файл мода слишком большой (более 256 МБ).");

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (bytes.Length < 4 || bytes[0] != (byte)'P' || bytes[1] != (byte)'K')
            throw new InvalidDataException($"Файл {file.Filename} не является корректным JAR.");

        VerifyFileHash(bytes, file.Hashes, file.Filename);

        using (var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            if (!archive.Entries.Any(entry => HasLoaderMetadata(entry.FullName)))
            {
                var metadataFile = _loaderId switch
                {
                    "fabric" => "fabric.mod.json",
                    "forge" => "META-INF/mods.toml",
                    "neoforge" => "META-INF/neoforge.mods.toml",
                    _ => "файл метаданных загрузчика"
                };

                throw new InvalidDataException(
                    $"В {file.Filename} не найден {metadataFile}. Файл не установлен.");
            }
        }

        var safeFileName = Path.GetFileName(file.Filename);
        if (!safeFileName.Equals(file.Filename, StringComparison.Ordinal)
            || !safeFileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Modrinth вернул недопустимое имя файла.");
        }

        Directory.CreateDirectory(_modsDirectory);
        var destination = Path.Combine(_modsDirectory, safeFileName);
        var temporary = destination + ".download";

        await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        File.Move(temporary, destination, true);

        var manifest = ReadManifest();
        manifest.Mods.RemoveAll(entry =>
            entry.FileName.Equals(safeFileName, StringComparison.OrdinalIgnoreCase));
        manifest.Mods.Add(new InstalledModRecord
        {
            ProjectId = version.ProjectId,
            Title = displayName,
            FileName = safeFileName,
            Version = version.VersionNumber,
            InstalledAt = DateTimeOffset.UtcNow
        });
        WriteManifest(manifest);
    }

    private static void EnsureModrinthDownloadUri(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps
            || !(uri.Host.Equals("modrinth.com", StringComparison.OrdinalIgnoreCase)
                 || uri.Host.EndsWith(".modrinth.com", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("Загрузка отклонена: адрес не принадлежит Modrinth.");
        }
    }

    private static void VerifyFileHash(
        byte[] bytes,
        Dictionary<string, string>? hashes,
        string fileName)
    {
        if (hashes is null || hashes.Count == 0)
            throw new InvalidDataException($"Modrinth не предоставил хеш для {fileName}.");

        var sha512 = hashes.FirstOrDefault(pair =>
            pair.Key.Equals("sha512", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(sha512.Value))
        {
            var actual = Convert.ToHexString(SHA512.HashData(bytes)).ToLowerInvariant();
            if (!actual.Equals(sha512.Value, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"SHA-512 файла {fileName} не совпал.");
            return;
        }

        var sha1 = hashes.FirstOrDefault(pair =>
            pair.Key.Equals("sha1", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(sha1.Value))
        {
            var actual = Convert.ToHexString(SHA1.HashData(bytes)).ToLowerInvariant();
            if (!actual.Equals(sha1.Value, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"SHA-1 файла {fileName} не совпал.");
            return;
        }

        throw new InvalidDataException($"Modrinth не предоставил поддерживаемый хеш для {fileName}.");
    }

    private bool IsProtectedFile(string fileName)
    {
        return _loaderId == "fabric"
               && (fileName.StartsWith("HolikMod-", StringComparison.OrdinalIgnoreCase)
                   || fileName.StartsWith("fabric-api", StringComparison.OrdinalIgnoreCase));
    }

    private bool HasLoaderMetadata(string entryName)
    {
        if (_loaderId == "fabric")
            return entryName.Equals("fabric.mod.json", StringComparison.OrdinalIgnoreCase);

        if (_loaderId == "forge")
            return entryName.Equals("META-INF/mods.toml", StringComparison.OrdinalIgnoreCase);

        return entryName.Equals("META-INF/neoforge.mods.toml", StringComparison.OrdinalIgnoreCase)
               || entryName.Equals("META-INF/mods.toml", StringComparison.OrdinalIgnoreCase);
    }

    private ManifestData ReadManifest()
    {
        try
        {
            if (!File.Exists(_manifestPath))
                return new ManifestData();

            var json = File.ReadAllText(_manifestPath);
            return JsonSerializer.Deserialize<ManifestData>(json, JsonOptions)
                   ?? new ManifestData();
        }
        catch (IOException)
        {
            return new ManifestData();
        }
        catch (JsonException)
        {
            return new ManifestData();
        }
    }

    private void WriteManifest(ManifestData manifest)
    {
        var directory = Path.GetDirectoryName(_manifestPath)
            ?? throw new InvalidOperationException("Не удалось определить папку конфигурации.");
        Directory.CreateDirectory(directory);

        var temporary = _manifestPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(manifest, JsonOptions));
        File.Move(temporary, _manifestPath, true);
    }

    private sealed class SearchResponse
    {
        [JsonPropertyName("hits")]
        public List<ModrinthSearchHit> Hits { get; set; } = new();

        [JsonPropertyName("offset")]
        public int Offset { get; set; }

        [JsonPropertyName("limit")]
        public int Limit { get; set; }

        [JsonPropertyName("total_hits")]
        public int TotalHits { get; set; }
    }

    private sealed class ModrinthSearchHit
    {
        [JsonPropertyName("project_id")]
        public string ProjectId { get; set; } = "";

        [JsonPropertyName("slug")]
        public string Slug { get; set; } = "";

        [JsonPropertyName("title")]
        public string Title { get; set; } = "";

        [JsonPropertyName("author")]
        public string Author { get; set; } = "";

        [JsonPropertyName("description")]
        public string Description { get; set; } = "";

        [JsonPropertyName("downloads")]
        public long Downloads { get; set; }

        [JsonPropertyName("icon_url")]
        public string? IconUrl { get; set; }

        [JsonPropertyName("categories")]
        public List<string>? Categories { get; set; }
    }

    private sealed class ModrinthVersion
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("project_id")]
        public string ProjectId { get; set; } = "";

        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("version_number")]
        public string VersionNumber { get; set; } = "";

        [JsonPropertyName("version_type")]
        public string VersionType { get; set; } = "";

        [JsonPropertyName("date_published")]
        public DateTimeOffset DatePublished { get; set; }

        [JsonPropertyName("loaders")]
        public List<string> Loaders { get; set; } = new();

        [JsonPropertyName("game_versions")]
        public List<string> GameVersions { get; set; } = new();

        [JsonPropertyName("files")]
        public List<ModrinthFile>? Files { get; set; }

        [JsonPropertyName("dependencies")]
        public List<ModrinthDependency>? Dependencies { get; set; }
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

    private sealed class ModrinthDependency
    {
        [JsonPropertyName("version_id")]
        public string? VersionId { get; set; }

        [JsonPropertyName("project_id")]
        public string? ProjectId { get; set; }

        [JsonPropertyName("file_name")]
        public string? FileName { get; set; }

        [JsonPropertyName("dependency_type")]
        public string DependencyType { get; set; } = "";
    }

    private sealed class ManifestData
    {
        public ManifestData() { }
        public List<InstalledModRecord> Mods { get; set; } = new();
    }

    private sealed class InstalledModRecord
    {
        public InstalledModRecord() { }
        public string ProjectId { get; set; } = "";
        public string Title { get; set; } = "";
        public string FileName { get; set; } = "";
        public string Version { get; set; } = "";
        public DateTimeOffset InstalledAt { get; set; }
    }
}

public sealed class ModrinthSearchPage
{
    public IReadOnlyList<ModrinthProject> Projects { get; init; } = Array.Empty<ModrinthProject>();
    public int Offset { get; init; }
    public int Limit { get; init; }
    public int TotalHits { get; init; }
}

public sealed class ModrinthProject
{
    public string ProjectId { get; init; } = "";
    public string Slug { get; init; } = "";
    public string Title { get; init; } = "";
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";
    public long Downloads { get; init; }
    public string? IconUrl { get; init; }
    public List<string> Categories { get; init; } = new();

    public string AuthorAndDownloads => $"Автор: {Author}  •  {Downloads:N0} загрузок";
}

public sealed class InstalledMod
{
    public string FileName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Version { get; init; } = "";
    public bool IsProtected { get; init; }
    public bool CanRemove => !IsProtected;
}

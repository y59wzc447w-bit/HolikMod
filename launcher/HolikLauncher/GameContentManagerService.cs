using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace HolikLauncher;

public sealed class GameContentManagerService
{
    private const int MaxEntries = 30000;
    private const long MaxExpandedBytes = 4L * 1024 * 1024 * 1024;
    private static readonly string[] PackFolders = { "mods", "config", "resourcepacks", "shaderpacks" };
    private readonly string _gameDirectory;
    private readonly string _savesDirectory;
    private readonly string _minecraftVersion;
    private readonly string _loaderType;

    public GameContentManagerService(string gameDirectory, string minecraftVersion, string loaderType)
    {
        _gameDirectory = Path.GetFullPath(gameDirectory);
        _savesDirectory = Path.Combine(_gameDirectory, "saves");
        _minecraftVersion = minecraftVersion;
        _loaderType = loaderType;
        Directory.CreateDirectory(_gameDirectory);
    }

    public IReadOnlyList<string> GetArchives(string folderName)
    {
        var folder = GetSafeFolder(folderName);
        Directory.CreateDirectory(folder);
        return Directory.EnumerateFiles(folder, "*.zip")
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Cast<string>()
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public string ImportPackArchive(string folderName, string sourcePath)
    {
        var folder = GetSafeFolder(folderName);
        if (!File.Exists(sourcePath) || !Path.GetExtension(sourcePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Выбери существующий ZIP-архив.");

        using (var zip = ZipFile.OpenRead(sourcePath))
        {
            ValidateArchive(zip);
            if (!zip.Entries.Any(entry => !string.IsNullOrWhiteSpace(entry.Name)))
                throw new InvalidDataException("В архиве нет файлов.");
        }

        Directory.CreateDirectory(folder);
        var target = UniqueFilePath(folder, Path.GetFileName(sourcePath));
        File.Copy(sourcePath, target, false);
        return Path.GetFileName(target);
    }

    public void RemovePackArchive(string folderName, string fileName)
    {
        var safeName = Path.GetFileName(fileName);
        if (!safeName.Equals(fileName, StringComparison.Ordinal) || !safeName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Недопустимое имя ZIP-файла.");
        var path = Path.Combine(GetSafeFolder(folderName), safeName);
        if (File.Exists(path))
            File.Delete(path);
    }

    public IReadOnlyList<GameWorldInfo> GetWorlds()
    {
        Directory.CreateDirectory(_savesDirectory);
        return Directory.EnumerateDirectories(_savesDirectory)
            .Where(path => File.Exists(Path.Combine(path, "level.dat")))
            .Select(path =>
            {
                var info = new DirectoryInfo(path);
                return new GameWorldInfo
                {
                    Name = info.Name,
                    UpdatedText = $"Изменён: {info.LastWriteTime:dd.MM.yyyy HH:mm}"
                };
            })
            .OrderBy(world => world.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void BackupWorld(string worldName, string destinationPath)
    {
        var source = GetWorldDirectory(worldName);
        if (!File.Exists(Path.Combine(source, "level.dat")))
            throw new DirectoryNotFoundException("В выбранной папке не найден level.dat.");

        var destination = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (File.Exists(destination))
            throw new IOException("Файл резервной копии уже существует.");

        var temporary = destination + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
                    .Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                    .ToList();
                if (files.Count > MaxEntries)
                    throw new InvalidDataException("В мире слишком много файлов для резервной копии.");

                foreach (var path in files)
                {
                    var relative = Path.GetRelativePath(source, path).Replace('\\', '/');
                    var entry = zip.CreateEntry($"{Path.GetFileName(source)}/{relative}", CompressionLevel.Optimal);
                    using var input = File.OpenRead(path);
                    using var output = entry.Open();
                    input.CopyTo(output);
                }
            }
            File.Move(temporary, destination, false);
        }
        catch
        {
            TryDeleteFile(temporary);
            throw;
        }
    }

    public string ImportWorld(string archivePath)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        ValidateArchive(zip);

        var paths = zip.Entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Name))
            .Select(entry => NormalizeEntryPath(entry.FullName)).ToList();
        var levelPath = paths.FirstOrDefault(path => path.Equals("level.dat", StringComparison.OrdinalIgnoreCase))
                        ?? paths.FirstOrDefault(path => path.EndsWith("/level.dat", StringComparison.OrdinalIgnoreCase));
        if (levelPath is null)
            throw new InvalidDataException("В архиве не найден level.dat. Выбери ZIP сохранённого мира.");

        var prefix = levelPath.Equals("level.dat", StringComparison.OrdinalIgnoreCase)
            ? ""
            : levelPath[..^"level.dat".Length];

        var name = MakeSafeFolderName(Path.GetFileNameWithoutExtension(archivePath));
        var target = UniqueDirectory(_savesDirectory, name);
        Directory.CreateDirectory(target);
        try
        {
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Name))
                    continue;

                var normalized = NormalizeEntryPath(entry.FullName);
                if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var relative = normalized[prefix.Length..];
                if (string.IsNullOrWhiteSpace(relative))
                    continue;

                var destination = SafeDestination(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var input = entry.Open();
                using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
            }

            if (!File.Exists(Path.Combine(target, "level.dat")))
                throw new InvalidDataException("Не удалось восстановить level.dat из архива.");
        }
        catch
        {
            TryDeleteDirectory(target);
            throw;
        }

        return Path.GetFileName(target);
    }

    public string MoveWorldToBackup(string worldName)
    {
        var source = GetWorldDirectory(worldName);
        var backupRoot = Path.Combine(_gameDirectory, "backups", "deleted-worlds");
        Directory.CreateDirectory(backupRoot);
        var target = UniqueDirectory(backupRoot, $"{Path.GetFileName(source)}-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.Move(source, target);
        return target;
    }

    public int ExportPack(string destinationPath)
    {
        var destination = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (File.Exists(destination))
            throw new IOException("Файл экспорта уже существует.");

        var temporary = destination + ".tmp";
        var count = 0;
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                var manifest = new
                {
                    format = "holikpack",
                    formatVersion = 1,
                    minecraftVersion = _minecraftVersion,
                    loader = _loaderType,
                    exportedAt = DateTimeOffset.UtcNow
                };
                using (var manifestStream = zip.CreateEntry("holikpack.json").Open())
                    JsonSerializer.Serialize(manifestStream, manifest);

                foreach (var folderName in PackFolders)
                {
                    var folder = Path.Combine(_gameDirectory, folderName);
                    if (!Directory.Exists(folder))
                        continue;

                    foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                    {
                        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                            continue;
                        if (++count > MaxEntries)
                            throw new InvalidDataException("В сборке слишком много файлов для экспорта.");

                        var relative = Path.GetRelativePath(_gameDirectory, path).Replace('\\', '/');
                        var entry = zip.CreateEntry(relative, CompressionLevel.Optimal);
                        using var input = File.OpenRead(path);
                        using var output = entry.Open();
                        input.CopyTo(output);
                    }
                }
            }
            File.Move(temporary, destination, false);
            return count;
        }
        catch
        {
            TryDeleteFile(temporary);
            throw;
        }
    }

    public (int Imported, int Skipped) ImportPack(string archivePath, bool overwriteExisting)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        ValidateArchive(zip);
        var manifest = zip.GetEntry("holikpack.json")
            ?? throw new InvalidDataException("Не найден holikpack.json. Это не сборка HolikLauncher.");

        using (var input = manifest.Open())
        using (var document = JsonDocument.Parse(input))
        {
            var root = document.RootElement;
            if (!root.TryGetProperty("format", out var format)
                || format.GetString() != "holikpack"
                || !root.TryGetProperty("formatVersion", out var version)
                || version.GetInt32() != 1)
                throw new InvalidDataException("Версия формата .holikpack не поддерживается.");
        }

        var imported = 0;
        var skipped = 0;
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Name))
                continue;

            var relative = NormalizeEntryPath(entry.FullName);
            var firstSlash = relative.IndexOf('/');
            if (firstSlash <= 0)
                continue;
            if (!PackFolders.Contains(relative[..firstSlash], StringComparer.OrdinalIgnoreCase))
                continue;

            var destination = SafeDestination(_gameDirectory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (File.Exists(destination) && !overwriteExisting)
            {
                skipped++;
                continue;
            }

            using var input = entry.Open();
            using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            imported++;
        }

        return (imported, skipped);
    }

    public void OpenFolder(string folderName)
    {
        var directory = string.IsNullOrWhiteSpace(folderName) ? _gameDirectory : GetSafeFolder(folderName);
        Directory.CreateDirectory(directory);
        Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
    }

    private string GetSafeFolder(string folderName)
    {
        if (folderName is not ("mods" or "config" or "resourcepacks" or "shaderpacks" or "saves"))
            throw new ArgumentException("Недопустимая папка игры.", nameof(folderName));
        var path = Path.GetFullPath(Path.Combine(_gameDirectory, folderName));
        var prefix = _gameDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Путь вышел за пределы папки игры.");
        return path;
    }

    private string GetWorldDirectory(string name)
    {
        var safeName = Path.GetFileName(name);
        if (!safeName.Equals(name, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException("Недопустимое имя мира.");
        var path = Path.GetFullPath(Path.Combine(_savesDirectory, safeName));
        var prefix = _savesDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Путь мира вышел за пределы saves.");
        return path;
    }

    private static void ValidateArchive(ZipArchive zip)
    {
        if (zip.Entries.Count == 0 || zip.Entries.Count > MaxEntries)
            throw new InvalidDataException("Архив пустой или содержит слишком много файлов.");
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            total = checked(total + entry.Length);
            if (total > MaxExpandedBytes)
                throw new InvalidDataException("Размер архива после распаковки превышает 4 ГБ.");
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException("Символические ссылки в архивах не поддерживаются.");
            if (!string.IsNullOrWhiteSpace(entry.Name))
                _ = NormalizeEntryPath(entry.FullName);
        }
    }

    private static string NormalizeEntryPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal) || normalized.Contains(':'))
            throw new InvalidDataException("Архив содержит абсолютный путь.");
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment is "." or ".."
                                    || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException("Архив содержит небезопасный путь.");
        return string.Join("/", segments);
    }

    private static string SafeDestination(string root, string relative)
    {
        var normalized = NormalizeEntryPath(relative);
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var destination = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Попытка распаковки за пределами папки игры.");
        return destination;
    }

    private static string MakeSafeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var value = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(value)) value = "ImportedWorld";
        return value.Length > 48 ? value[..48] : value;
    }

    private static string UniqueFilePath(string folder, string fileName)
    {
        var safe = Path.GetFileName(fileName);
        var candidate = Path.Combine(folder, safe);
        if (!File.Exists(candidate)) return candidate;
        var stem = Path.GetFileNameWithoutExtension(safe);
        var extension = Path.GetExtension(safe);
        for (var i = 2; i < 10000; i++)
        {
            candidate = Path.Combine(folder, $"{stem} ({i}){extension}");
            if (!File.Exists(candidate)) return candidate;
        }
        throw new IOException("Не удалось подобрать свободное имя архива.");
    }

    private static string UniqueDirectory(string parent, string name)
    {
        Directory.CreateDirectory(parent);
        var path = Path.Combine(parent, name);
        if (!Directory.Exists(path)) return path;
        for (var i = 2; i < 10000; i++)
        {
            path = Path.Combine(parent, $"{name} ({i})");
            if (!Directory.Exists(path)) return path;
        }
        throw new IOException("Не удалось подобрать свободное имя папки.");
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}

public sealed class GameWorldInfo
{
    public string Name { get; init; } = "";
    public string UpdatedText { get; init; } = "";
}

using System.IO;
using System.Net.Http;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace HolikLauncher;

public sealed class LauncherUpdateService : IDisposable
{
    private const string ReleasesApi =
        "https://api.github.com/repos/y59wzc447w-bit/HolikMod/releases?per_page=100";
    private const string TagPrefix = "holiklauncher-v";
    private readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    public string CurrentVersion { get; }

    public LauncherUpdateService()
    {
        CurrentVersion = GetCurrentVersion();
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"HolikLauncher/{CurrentVersion}");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public async Task<LauncherUpdateInfo?> CheckForUpdateAsync(
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.GetAsync(ReleasesApi, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(
            stream,
            cancellationToken: cancellationToken);

        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GitHub вернул некорректный список релизов.");

        if (!Version.TryParse(CurrentVersion, out var currentVersion))
            currentVersion = new Version(0, 1, 0);

        LauncherUpdateInfo? newest = null;
        Version? newestVersion = null;

        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (IsTrue(release, "draft") || IsTrue(release, "prerelease"))
                continue;

            var tagName = GetString(release, "tag_name");
            if (string.IsNullOrWhiteSpace(tagName)
                || !tagName.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            var versionText = tagName[TagPrefix.Length..];
            if (!Version.TryParse(versionText, out var releaseVersion)
                || releaseVersion <= currentVersion
                || (newestVersion is not null && releaseVersion <= newestVersion))
                continue;

            if (!release.TryGetProperty("assets", out var assets)
                || assets.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var asset in assets.EnumerateArray())
            {
                if (!string.Equals(
                        GetString(asset, "name"),
                        "HolikLauncher.exe",
                        StringComparison.OrdinalIgnoreCase))
                    continue;

                var downloadUrl = GetString(asset, "browser_download_url");
                var digest = GetString(asset, "digest");

                if (string.IsNullOrWhiteSpace(downloadUrl)
                    || string.IsNullOrWhiteSpace(digest)
                    || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"В релизе {tagName} отсутствует SHA-256 файла лаунчера.");
                }

                var expectedHash = digest["sha256:".Length..].Trim();
                if (expectedHash.Length != 64 || expectedHash.Any(c => !Uri.IsHexDigit(c)))
                    throw new InvalidDataException("GitHub вернул некорректную контрольную сумму.");

                var uri = new Uri(downloadUrl);
                var expectedPathPrefix =
                    $"/y59wzc447w-bit/HolikMod/releases/download/{tagName}/";

                if (uri.Scheme != Uri.UriSchemeHttps
                    || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                    || !uri.AbsolutePath.StartsWith(expectedPathPrefix, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Отклонена неожиданная ссылка обновления.");
                }

                newestVersion = releaseVersion;
                newest = new LauncherUpdateInfo(
                    versionText,
                    tagName,
                    uri,
                    expectedHash.ToLowerInvariant());
                break;
            }
        }

        return newest;
    }

    public async Task DownloadAndRestartAsync(
        LauncherUpdateInfo update,
        CancellationToken cancellationToken = default)
    {
        var processPath = Environment.ProcessPath;
        var entryAssemblyPath = Assembly.GetEntryAssembly()?.Location;
        var isPublishedSingleFile = !string.IsNullOrWhiteSpace(processPath)
                                    && File.Exists(processPath)
                                    && Path.GetFileName(processPath).Equals(
                                        "HolikLauncher.exe",
                                        StringComparison.OrdinalIgnoreCase)
                                    && string.IsNullOrWhiteSpace(entryAssemblyPath);

        // A bundled release can safely replace itself. When running from Visual Studio,
        // Rider, dotnet run, or a framework-dependent build, install the update separately
        // instead of ever touching dotnet.exe or the IDE's output files.
        var targetPath = isPublishedSingleFile
            ? processPath!
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs",
                "HolikLauncher",
                "HolikLauncher.exe");

        var targetDirectory = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException("Не удалось определить папку установки лаунчера.");
        Directory.CreateDirectory(targetDirectory);

        var updateDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HolikLauncher",
            "updates");
        Directory.CreateDirectory(updateDirectory);

        var updatePath = Path.Combine(updateDirectory, $"HolikLauncher-{update.Version}.exe");
        var scriptPath = Path.Combine(updateDirectory, "apply-update.ps1");

        using (var response = await _httpClient.GetAsync(
                   update.DownloadUri,
                   HttpCompletionOption.ResponseHeadersRead,
                   cancellationToken))
        {
            response.EnsureSuccessStatusCode();

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var destination = new FileStream(
                updatePath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true);
            await source.CopyToAsync(destination, cancellationToken);
            await destination.FlushAsync(cancellationToken);
        }

        var fileInfo = new FileInfo(updatePath);
        if (!fileInfo.Exists || fileInfo.Length < 1024 * 1024)
            throw new InvalidDataException("Скачанный файл слишком маленький и не похож на лаунчер.");

        await using (var downloadedFile = new FileStream(
                         updatePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                         bufferSize: 81920, useAsync: true))
        {
            var header = new byte[2];
            var bytesRead = await downloadedFile.ReadAsync(header, cancellationToken);
            if (bytesRead != 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                throw new InvalidDataException("Скачанный файл не является Windows EXE.");

            downloadedFile.Position = 0;
            var actualHash = Convert.ToHexString(
                await SHA256.HashDataAsync(downloadedFile, cancellationToken))
                .ToLowerInvariant();

            if (!actualHash.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256 не совпал. Обновление отменено.");
        }

        const string updaterScript = """
param(
    [int]$ParentPid,
    [string]$TargetPath,
    [string]$UpdatePath
)

$ErrorActionPreference = 'Stop'
$deadline = (Get-Date).AddMinutes(3)

while ((Get-Process -Id $ParentPid -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 400
}

if (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue) {
    exit 2
}

$backupPath = "$TargetPath.holik-backup"
$targetExisted = Test-Path -LiteralPath $TargetPath

try {
    if (Test-Path -LiteralPath $backupPath) {
        Remove-Item -LiteralPath $backupPath -Force
    }

    if ($targetExisted) {
        Copy-Item -LiteralPath $TargetPath -Destination $backupPath -Force
    }

    Copy-Item -LiteralPath $UpdatePath -Destination $TargetPath -Force

    Start-Process -FilePath $TargetPath -WorkingDirectory (Split-Path -Parent $TargetPath)

    if (Test-Path -LiteralPath $backupPath) {
        Remove-Item -LiteralPath $backupPath -Force
    }
    Remove-Item -LiteralPath $UpdatePath -Force
}
catch {
    if (Test-Path -LiteralPath $backupPath) {
        try {
            Copy-Item -LiteralPath $backupPath -Destination $TargetPath -Force
        }
        catch {
        }
    }
    elseif (-not $targetExisted -and (Test-Path -LiteralPath $TargetPath)) {
        try {
            Remove-Item -LiteralPath $TargetPath -Force
        }
        catch {
        }
    }

    if (Test-Path -LiteralPath $TargetPath) {
        try {
            Start-Process -FilePath $TargetPath -WorkingDirectory (Split-Path -Parent $TargetPath)
        }
        catch {
        }
    }

    exit 1
}
""";

        await File.WriteAllTextAsync(scriptPath, updaterScript, cancellationToken);

        var powershellPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");

        if (!File.Exists(powershellPath))
            powershellPath = "powershell.exe";

        var startInfo = new ProcessStartInfo
        {
            FileName = powershellPath,
            WorkingDirectory = updateDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("-ParentPid");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
        startInfo.ArgumentList.Add("-TargetPath");
        startInfo.ArgumentList.Add(targetPath);
        startInfo.ArgumentList.Add("-UpdatePath");
        startInfo.ArgumentList.Add(updatePath);

        var updater = Process.Start(startInfo);
        if (updater is null)
            throw new InvalidOperationException("Не удалось запустить помощник обновления.");
    }

    private static string GetCurrentVersion()
    {
        var version = Assembly.GetEntryAssembly()?.GetName().Version
                      ?? new Version(0, 1, 0);
        return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }

    private static bool IsTrue(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value)
               && value.ValueKind == JsonValueKind.True;
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    public void Dispose() => _httpClient.Dispose();
}

public sealed record LauncherUpdateInfo(
    string Version,
    string TagName,
    Uri DownloadUri,
    string Sha256);

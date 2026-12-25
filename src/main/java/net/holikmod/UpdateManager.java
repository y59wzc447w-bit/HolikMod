package net.holikmod;

import com.google.gson.JsonArray;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import net.fabricmc.loader.api.FabricLoader;
import net.fabricmc.loader.api.ModContainer;
import net.minecraft.client.Minecraft;
import net.minecraft.network.chat.Component;

import java.io.IOException;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.nio.file.StandardOpenOption;
import java.security.MessageDigest;
import java.time.Duration;
import java.util.HexFormat;
import java.util.List;
import java.util.Locale;
import java.util.Optional;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicReference;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Checks the official HolikMod GitHub Releases page and installs updates
 * after Minecraft exits, so the active mod JAR is never replaced while loaded.
 */
public final class UpdateManager {
    private static final System.Logger LOGGER = System.getLogger("HolikMod/Updater");
    private static final String RELEASE_API =
            "https://api.github.com/repos/y59wzc447w-bit/HolikMod/releases/latest";
    private static final String USER_AGENT = "HolikMod-Updater";
    private static final long MAX_DOWNLOAD_BYTES = 50L * 1024L * 1024L;
    private static final Pattern VERSION_PATTERN = Pattern.compile(
            "(?i)^v?(\\d+)\\.(\\d+)\\.(\\d+)(?:[-+.]build[.-]?(\\d+))?.*$"
    );

    private static final HttpClient HTTP = HttpClient.newBuilder()
            .connectTimeout(Duration.ofSeconds(12))
            .followRedirects(HttpClient.Redirect.NORMAL)
            .build();

    private static final AtomicBoolean CHECK_STARTED = new AtomicBoolean(false);
    private static final AtomicReference<String> PENDING_MESSAGE = new AtomicReference<>();

    private UpdateManager() {
    }

    public static void checkForUpdates() {
        if (!CHECK_STARTED.compareAndSet(false, true)) {
            return;
        }

        CompletableFuture.runAsync(() -> {
            try {
                checkAndInstall();
            } catch (Exception exception) {
                LOGGER.log(System.Logger.Level.WARNING,
                        "Не удалось проверить обновления HolikMod: " + exception.getMessage());
            }
        });
    }

    /**
     * Called on the client thread. Waits until a player is present before
     * sending the update notification, so startup timing cannot hide it.
     */
    public static void flushNotification(Minecraft minecraft) {
        if (minecraft.player == null) {
            return;
        }

        String message = PENDING_MESSAGE.getAndSet(null);
        if (message != null) {
            minecraft.player.displayClientMessage(Component.literal(message), false);
        }
    }

    private static void checkAndInstall() throws Exception {
        ModContainer container = FabricLoader.getInstance()
                .getModContainer("holikmod")
                .orElseThrow(() -> new IllegalStateException("HolikMod metadata not found"));

        String currentVersion = container.getMetadata().getVersion().getFriendlyString();

        HttpRequest request = HttpRequest.newBuilder(URI.create(RELEASE_API))
                .timeout(Duration.ofSeconds(20))
                .header("Accept", "application/vnd.github+json")
                .header("User-Agent", USER_AGENT)
                .GET()
                .build();

        HttpResponse<String> response = HTTP.send(request,
                HttpResponse.BodyHandlers.ofString(StandardCharsets.UTF_8));
        if (response.statusCode() != 200) {
            throw new IOException("GitHub API returned HTTP " + response.statusCode());
        }

        JsonObject release = JsonParser.parseString(response.body()).getAsJsonObject();
        if (release.has("draft") && release.get("draft").getAsBoolean()) {
            return;
        }
        if (release.has("prerelease") && release.get("prerelease").getAsBoolean()) {
            return;
        }

        String latestTag = requiredString(release, "tag_name");
        if (compareVersions(latestTag, currentVersion) <= 0) {
            LOGGER.log(System.Logger.Level.INFO,
                    "HolikMod актуален: " + currentVersion);
            return;
        }

        JsonArray assets = release.getAsJsonArray("assets");
        if (assets == null) {
            throw new IOException("GitHub Release does not contain assets");
        }

        JsonObject selectedAsset = null;
        for (JsonElement element : assets) {
            if (!element.isJsonObject()) {
                continue;
            }

            JsonObject asset = element.getAsJsonObject();
            String name = optionalString(asset, "name");
            if (name != null
                    && name.startsWith("HolikMod")
                    && name.toLowerCase(Locale.ROOT).endsWith(".jar")
                    && !name.toLowerCase(Locale.ROOT).contains("sources")) {
                selectedAsset = asset;
                break;
            }
        }

        if (selectedAsset == null) {
            throw new IOException("No HolikMod JAR found in latest release " + latestTag);
        }

        String downloadUrl = requiredString(selectedAsset, "browser_download_url");
        URI downloadUri = URI.create(downloadUrl);
        if (!"https".equalsIgnoreCase(downloadUri.getScheme())
                || !"github.com".equalsIgnoreCase(downloadUri.getHost())
                || !downloadUri.getPath().startsWith(
                        "/y59wzc447w-bit/HolikMod/releases/download/")) {
            throw new IOException("Rejected unexpected release download URL");
        }

        Path installedJar = findInstalledJar(container);
        Path modDirectory = installedJar.getParent();
        Path updateDirectory = modDirectory.resolve(".holikmod-update");
        Files.createDirectories(updateDirectory);

        String assetName = Path.of(requiredString(selectedAsset, "name")).getFileName().toString();
        Path stagedJar = updateDirectory.resolve(assetName + ".download");
        Path finalStagedJar = updateDirectory.resolve(assetName);

        HttpRequest downloadRequest = HttpRequest.newBuilder(downloadUri)
                .timeout(Duration.ofSeconds(90))
                .header("User-Agent", USER_AGENT)
                .GET()
                .build();

        HttpResponse<byte[]> downloadResponse = HTTP.send(downloadRequest,
                HttpResponse.BodyHandlers.ofByteArray());
        if (downloadResponse.statusCode() != 200) {
            throw new IOException("JAR download returned HTTP " + downloadResponse.statusCode());
        }

        byte[] jarBytes = downloadResponse.body();
        if (jarBytes.length == 0 || jarBytes.length > MAX_DOWNLOAD_BYTES) {
            throw new IOException("Downloaded JAR has an invalid size: " + jarBytes.length);
        }

        String digest = optionalString(selectedAsset, "digest");
        if (digest != null && digest.startsWith("sha256:")) {
            String actualDigest = sha256(jarBytes);
            String expectedDigest = digest.substring("sha256:".length());
            if (!actualDigest.equalsIgnoreCase(expectedDigest)) {
                throw new IOException("SHA-256 checksum mismatch; update was not installed");
            }
        } else {
            LOGGER.log(System.Logger.Level.WARNING,
                    "GitHub did not provide an asset SHA-256 digest; relying on HTTPS only");
        }

        Files.write(stagedJar, jarBytes,
                StandardOpenOption.CREATE, StandardOpenOption.TRUNCATE_EXISTING);
        try {
            Files.move(stagedJar, finalStagedJar, StandardCopyOption.REPLACE_EXISTING,
                    StandardCopyOption.ATOMIC_MOVE);
        } catch (IOException atomicMoveUnavailable) {
            Files.move(stagedJar, finalStagedJar, StandardCopyOption.REPLACE_EXISTING);
        }

        launchInstaller(updateDirectory, installedJar, finalStagedJar);
        LOGGER.log(System.Logger.Level.INFO,
                "HolikMod update " + latestTag + " downloaded and scheduled.");
        PENDING_MESSAGE.set("§aHolikMod: найдено обновление " + latestTag
                + ". Оно установится автоматически после закрытия Minecraft. Запусти игру снова!");
    }

    private static Path findInstalledJar(ModContainer container) throws IOException {
        List<Path> paths;
        try {
            paths = container.getOrigin().getPaths();
        } catch (UnsupportedOperationException exception) {
            throw new IOException("This mod was not loaded from a normal JAR path", exception);
        }

        Optional<Path> jar = paths.stream()
                .filter(Files::isRegularFile)
                .filter(path -> path.getFileName().toString().toLowerCase(Locale.ROOT).endsWith(".jar"))
                .map(path -> path.toAbsolutePath().normalize())
                .findFirst();

        return jar.orElseThrow(() -> new IOException(
                "Could not locate HolikMod JAR. Automatic replacement is unavailable."));
    }

    private static void launchInstaller(Path updateDirectory, Path installedJar,
                                        Path stagedJar) throws IOException {
        long currentPid = ProcessHandle.current().pid();
        Path backupJar = updateDirectory.resolve("HolikMod.previous.jar");

        if (isWindows()) {
            Path script = updateDirectory.resolve("install-update.ps1");
            String scriptText = """
                    param(
                        [Parameter(Mandatory=$true)][long]$ParentPid,
                        [Parameter(Mandatory=$true)][string]$StagedPath,
                        [Parameter(Mandatory=$true)][string]$TargetPath,
                        [Parameter(Mandatory=$true)][string]$BackupPath
                    )
                    $ErrorActionPreference = 'Stop'
                    while (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue) {
                        Start-Sleep -Seconds 1
                    }
                    try {
                        if (Test-Path -LiteralPath $BackupPath) {
                            Remove-Item -LiteralPath $BackupPath -Force
                        }
                        if (Test-Path -LiteralPath $TargetPath) {
                            Move-Item -LiteralPath $TargetPath -Destination $BackupPath -Force
                        }
                        Move-Item -LiteralPath $StagedPath -Destination $TargetPath -Force
                        if (Test-Path -LiteralPath $BackupPath) {
                            Remove-Item -LiteralPath $BackupPath -Force
                        }
                    } catch {
                        if ((Test-Path -LiteralPath $BackupPath) -and
                            -not (Test-Path -LiteralPath $TargetPath)) {
                            Move-Item -LiteralPath $BackupPath -Destination $TargetPath -Force
                        }
                        exit 1
                    }
                    """;
            Files.writeString(script, scriptText, StandardCharsets.UTF_8,
                    StandardOpenOption.CREATE, StandardOpenOption.TRUNCATE_EXISTING);

            new ProcessBuilder(
                    "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass",
                    "-File", script.toString(),
                    "-ParentPid", Long.toString(currentPid),
                    "-StagedPath", stagedJar.toAbsolutePath().toString(),
                    "-TargetPath", installedJar.toAbsolutePath().toString(),
                    "-BackupPath", backupJar.toAbsolutePath().toString()
            ).redirectOutput(ProcessBuilder.Redirect.DISCARD)
                    .redirectError(ProcessBuilder.Redirect.DISCARD)
                    .start();
        } else {
            Path script = updateDirectory.resolve("install-update.sh");
            String scriptText = """
                    #!/bin/sh
                    set -eu
                    PARENT_PID="$1"
                    STAGED="$2"
                    TARGET="$3"
                    BACKUP="$4"

                    while kill -0 "$PARENT_PID" 2>/dev/null; do
                      sleep 1
                    done

                    rm -f "$BACKUP"
                    if [ -f "$TARGET" ]; then
                      mv "$TARGET" "$BACKUP"
                    fi

                    if mv "$STAGED" "$TARGET"; then
                      rm -f "$BACKUP"
                    else
                      if [ -f "$BACKUP" ] && [ ! -f "$TARGET" ]; then
                        mv "$BACKUP" "$TARGET"
                      fi
                      exit 1
                    fi
                    """;
            Files.writeString(script, scriptText, StandardCharsets.UTF_8,
                    StandardOpenOption.CREATE, StandardOpenOption.TRUNCATE_EXISTING);
            script.toFile().setExecutable(true, true);

            new ProcessBuilder(
                    "sh", script.toString(),
                    Long.toString(currentPid),
                    stagedJar.toAbsolutePath().toString(),
                    installedJar.toAbsolutePath().toString(),
                    backupJar.toAbsolutePath().toString()
            ).redirectOutput(ProcessBuilder.Redirect.DISCARD)
                    .redirectError(ProcessBuilder.Redirect.DISCARD)
                    .start();
        }
    }

    private static int compareVersions(String first, String second) {
        int[] left = parseVersion(first);
        int[] right = parseVersion(second);
        if (left == null || right == null) {
            return first.equalsIgnoreCase(second) ? 0 : -1;
        }

        for (int i = 0; i < left.length; i++) {
            int comparison = Integer.compare(left[i], right[i]);
            if (comparison != 0) {
                return comparison;
            }
        }
        return 0;
    }

    private static int[] parseVersion(String version) {
        Matcher matcher = VERSION_PATTERN.matcher(version);
        if (!matcher.matches()) {
            return null;
        }

        try {
            return new int[] {
                    Integer.parseInt(matcher.group(1)),
                    Integer.parseInt(matcher.group(2)),
                    Integer.parseInt(matcher.group(3)),
                    matcher.group(4) == null ? 0 : Integer.parseInt(matcher.group(4))
            };
        } catch (NumberFormatException exception) {
            return null;
        }
    }

    private static String sha256(byte[] bytes) throws Exception {
        byte[] hash = MessageDigest.getInstance("SHA-256").digest(bytes);
        return HexFormat.of().formatHex(hash);
    }

    private static String requiredString(JsonObject object, String key) throws IOException {
        String value = optionalString(object, key);
        if (value == null || value.isBlank()) {
            throw new IOException("Missing required GitHub release field: " + key);
        }
        return value;
    }

    private static String optionalString(JsonObject object, String key) {
        JsonElement element = object.get(key);
        return element == null || element.isJsonNull() ? null : element.getAsString();
    }

    private static boolean isWindows() {
        return System.getProperty("os.name", "").toLowerCase(Locale.ROOT).contains("win");
    }
}

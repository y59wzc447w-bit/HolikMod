package net.holikmod;

import net.minecraft.client.Minecraft;

import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.Properties;

/**
 * Persistent client-side settings for every HolikMod HUD feature.
 */
public final class HudConfig {
    private static boolean loaded;

    private static boolean playerHp = true;
    private static boolean goldenHearts = true;
    private static boolean enemyArmor = true;
    private static boolean enemyEffects = true;
    private static boolean keystrokes = true;
    private static boolean tntHud = true;
    private static boolean eventMarker = true;

    private static int playerRange = 48;
    private static int tntRange = 100;

    private HudConfig() {
    }

    public static void load() {
        if (loaded) {
            return;
        }
        loaded = true;

        Path file = configPath();
        if (!Files.isRegularFile(file)) {
            return;
        }

        Properties properties = new Properties();
        try (InputStream input = Files.newInputStream(file)) {
            properties.load(input);
            playerHp = readBoolean(properties, "playerHp", playerHp);
            goldenHearts = readBoolean(properties, "goldenHearts", goldenHearts);
            enemyArmor = readBoolean(properties, "enemyArmor", enemyArmor);
            enemyEffects = readBoolean(properties, "enemyEffects", enemyEffects);
            keystrokes = readBoolean(properties, "keystrokes", keystrokes);
            tntHud = readBoolean(properties, "tntHud", tntHud);
            eventMarker = readBoolean(properties, "eventMarker", eventMarker);
            playerRange = clamp(readInt(properties, "playerRange", playerRange), 8, 128);
            tntRange = clamp(readInt(properties, "tntRange", tntRange), 16, 256);
        } catch (IOException exception) {
            System.err.println("[HolikMod] Could not load HUD settings: " + exception.getMessage());
        }
    }

    public static void save() {
        if (!loaded) {
            return;
        }

        Properties properties = new Properties();
        properties.setProperty("playerHp", Boolean.toString(playerHp));
        properties.setProperty("goldenHearts", Boolean.toString(goldenHearts));
        properties.setProperty("enemyArmor", Boolean.toString(enemyArmor));
        properties.setProperty("enemyEffects", Boolean.toString(enemyEffects));
        properties.setProperty("keystrokes", Boolean.toString(keystrokes));
        properties.setProperty("tntHud", Boolean.toString(tntHud));
        properties.setProperty("eventMarker", Boolean.toString(eventMarker));
        properties.setProperty("playerRange", Integer.toString(playerRange));
        properties.setProperty("tntRange", Integer.toString(tntRange));

        Path file = configPath();
        try {
            Files.createDirectories(file.getParent());
            try (OutputStream output = Files.newOutputStream(file)) {
                properties.store(output, "HolikMod HUD settings");
            }
        } catch (IOException exception) {
            System.err.println("[HolikMod] Could not save HUD settings: " + exception.getMessage());
        }
    }

    private static Path configPath() {
        return Minecraft.getInstance().gameDirectory.toPath()
                .resolve("config")
                .resolve("holikmod.properties");
    }

    private static boolean readBoolean(Properties properties, String key, boolean fallback) {
        String value = properties.getProperty(key);
        return value == null ? fallback : Boolean.parseBoolean(value);
    }

    private static int readInt(Properties properties, String key, int fallback) {
        try {
            return Integer.parseInt(properties.getProperty(key, Integer.toString(fallback)).trim());
        } catch (NumberFormatException ignored) {
            return fallback;
        }
    }

    private static int clamp(int value, int min, int max) {
        return Math.max(min, Math.min(max, value));
    }

    public static boolean showPlayerHp() { return playerHp; }
    public static boolean showGoldenHearts() { return goldenHearts; }
    public static boolean showEnemyArmor() { return enemyArmor; }
    public static boolean showEnemyEffects() { return enemyEffects; }
    public static boolean showKeystrokes() { return keystrokes; }
    public static boolean showTntHud() { return tntHud; }
    public static boolean showEventMarker() { return eventMarker; }
    public static int playerRange() { return playerRange; }
    public static int tntRange() { return tntRange; }

    public static boolean hasAnyPlayerOverlayEnabled() {
        return playerHp || goldenHearts || enemyArmor || enemyEffects;
    }

    public static void togglePlayerHp() { playerHp = !playerHp; save(); }
    public static void toggleGoldenHearts() { goldenHearts = !goldenHearts; save(); }
    public static void toggleEnemyArmor() { enemyArmor = !enemyArmor; save(); }
    public static void toggleEnemyEffects() { enemyEffects = !enemyEffects; save(); }
    public static void toggleKeystrokes() { keystrokes = !keystrokes; save(); }
    public static void toggleTntHud() { tntHud = !tntHud; save(); }
    public static void toggleEventMarker() { eventMarker = !eventMarker; save(); }

    public static void changePlayerRange(int delta) {
        playerRange = clamp(playerRange + delta, 8, 128);
        save();
    }

    public static void changeTntRange(int delta) {
        tntRange = clamp(tntRange + delta, 16, 256);
        save();
    }

    public static void resetDefaults() {
        playerHp = true;
        goldenHearts = true;
        enemyArmor = true;
        enemyEffects = true;
        keystrokes = true;
        tntHud = true;
        eventMarker = true;
        playerRange = 48;
        tntRange = 100;
        save();
    }
}

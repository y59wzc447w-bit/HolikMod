package net.holikmod;

import net.minecraft.client.Minecraft;
import net.minecraft.client.DeltaTracker;
import net.minecraft.client.gui.Font;
import net.minecraft.client.gui.GuiGraphics;
import net.minecraft.client.player.LocalPlayer;

import java.util.Locale;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Detects event announcements containing coordinates and displays a waypoint
 * HUD with event name, direction, coordinates and live distance in blocks.
 *
 * The detector only creates a marker when both an event keyword and usable
 * coordinates are present in a server message. It does not guess locations.
 */
public final class EventMarker {
    private static final long MARKER_LIFETIME_MS = 45L * 60L * 1000L;

    private static final Pattern X_PATTERN = Pattern.compile(
            "(?iu)(?<![\\p{L}\\p{N}])[xх]\\s*[:=]\\s*(-?\\d{1,7})"
    );
    private static final Pattern Y_PATTERN = Pattern.compile(
            "(?iu)(?<![\\p{L}\\p{N}])[yу]\\s*[:=]\\s*(-?\\d{1,4})"
    );
    private static final Pattern Z_PATTERN = Pattern.compile(
            "(?iu)(?<![\\p{L}\\p{N}])[zз]\\s*[:=]\\s*(-?\\d{1,7})"
    );
    private static final Pattern COORDINATES_XYZ_PATTERN = Pattern.compile(
            "(?iu)(?:координат(?:ы|ах)?|коорд\\.?|coords?|location|pos(?:ition)?)" +
            "\\s*[:=]?\\s*[\\[(]?\\s*(-?\\d{1,7})\\s*[,; ]+\\s*" +
            "(-?\\d{1,4})\\s*[,; ]+\\s*(-?\\d{1,7})"
    );
    private static final Pattern COORDINATES_XZ_PATTERN = Pattern.compile(
            "(?iu)(?:координат(?:ы|ах)?|коорд\\.?|coords?|location|pos(?:ition)?)" +
            "\\s*[:=]?\\s*[\\[(]?\\s*(-?\\d{1,7})\\s*[,; ]+\\s*(-?\\d{1,7})"
    );
    private static final Pattern QUOTED_EVENT_NAME = Pattern.compile(
            "(?iu)(?:ивент|event|событи[ея])\\s*(?:[:—-]\\s*)?[«\"']([^»\"']{2,48})[»\"']"
    );
    private static final Pattern COORDINATE_WORD = Pattern.compile(
            "(?iu)(?:координат(?:ы|ах)?|коорд\\.?|coords?|location|pos(?:ition)?|[xх]\\s*[:=])"
    );

    private static final String[] KNOWN_EVENT_NAMES = {
            "особая камера испытаний",
            "мистический сундук",
            "ящик пандоры",
            "король горы",
            "золотой боб",
            "аирдроп",
            "airdrop",
            "метеорит",
            "koth",
            "босс",
            "boss",
            "рейд",
            "капсула"
    };

    private static final String[] EVENT_KEYWORDS = {
            "ивент", "event", "событи", "особая камера испытаний",
            "мистический сундук", "ящик пандоры", "король горы",
            "золотой боб", "аирдроп", "airdrop", "метеорит",
            "koth", "босс", "boss", "рейд", "капсула"
    };

    private static final long EVENT_COMMAND_RESPONSE_WINDOW_MS = 12_000L;

    private static volatile Marker activeMarker;
    private static volatile PendingEvent pendingEvent;
    private static Object trackedConnection;
    private static long commandResponseUntilMillis;

    private EventMarker() {
    }

    /**
     * Called when the player manually sends /event. The command itself is
     * still sent to the server unchanged; we only watch its response.
     */
    public static void onCommandSent(String command) {
        if (command == null || command.isBlank()) {
            return;
        }

        String firstWord = command.trim().split("\\s+", 2)[0];
        if (!firstWord.equalsIgnoreCase("event")) {
            return;
        }

        long expiresAt = System.currentTimeMillis() + EVENT_COMMAND_RESPONSE_WINDOW_MS;
        commandResponseUntilMillis = expiresAt;
        pendingEvent = new PendingEvent("Ивент", expiresAt);
    }

    /**
     * Called for both system messages and player chat messages.
     */
    public static void handleMessage(String rawMessage) {
        if (rawMessage == null || rawMessage.isBlank()) {
            return;
        }

        String message = rawMessage.replaceAll("(?i)§[0-9A-FK-OR]", "").trim();
        String lowerMessage = message.toLowerCase(Locale.ROOT);
        long now = System.currentTimeMillis();

        if (containsEventKeyword(message) && isEventEndMessage(lowerMessage)) {
            activeMarker = null;
            pendingEvent = null;
            return;
        }

        Minecraft minecraft = Minecraft.getInstance();
        LocalPlayer player = minecraft.player;
        if (player == null || minecraft.level == null) {
            return;
        }

        Coordinates coordinates = findCoordinates(message, player.getBlockY());
        if (containsEventKeyword(message)) {
            String eventName = findEventName(message);
            if (coordinates != null) {
                activeMarker = new Marker(
                        eventName,
                        coordinates.x(),
                        coordinates.y(),
                        coordinates.z(),
                        now + MARKER_LIFETIME_MS
                );
                pendingEvent = null;
            } else {
                // Some servers announce the event and its coordinates in separate messages.
                pendingEvent = new PendingEvent(eventName, now + 120_000L);
            }
            return;
        }

        PendingEvent pending = pendingEvent;
        if (coordinates != null && pending != null && now < pending.expiresAtMillis()) {
            activeMarker = new Marker(
                    pending.name(),
                    coordinates.x(),
                    coordinates.y(),
                    coordinates.z(),
                    now + MARKER_LIFETIME_MS
            );
            pendingEvent = null;
            return;
        }

        // /event responses are not always prefixed with the word "ивент".
        // During the short response window, accept a coordinate line from the command.
        if (coordinates != null && now <= commandResponseUntilMillis) {
            activeMarker = new Marker(
                    "Событие",
                    coordinates.x(),
                    coordinates.y(),
                    coordinates.z(),
                    now + MARKER_LIFETIME_MS
            );
            commandResponseUntilMillis = 0L;
        }
    }

    private static boolean isEventEndMessage(String lowerMessage) {
        return lowerMessage.matches("(?s).*(?:завершился|закончился|окончился|завершен|завершён|исчез|закрыт).*");
    }

    public static void tick(Minecraft minecraft) {
        if (minecraft.level == null || minecraft.player == null
                || minecraft.getConnection() == null || minecraft.getCurrentServer() == null) {
            trackedConnection = null;
            commandResponseUntilMillis = 0L;
            activeMarker = null;
            pendingEvent = null;
            return;
        }

        long now = System.currentTimeMillis();
        Object connection = minecraft.getConnection();
        if (connection != trackedConnection) {
            trackedConnection = connection;
            activeMarker = null;
            pendingEvent = null;
            commandResponseUntilMillis = 0L;
        }

        if (now > commandResponseUntilMillis) {
            commandResponseUntilMillis = 0L;
        }

        Marker marker = activeMarker;
        if (marker != null && now >= marker.expiresAtMillis()) {
            activeMarker = null;
        }
        PendingEvent pending = pendingEvent;
        if (pending != null && now >= pending.expiresAtMillis()) {
            pendingEvent = null;
        }
    }

    public static void renderHud(GuiGraphics graphics, DeltaTracker deltaTracker) {
        if (!HudConfig.showEventMarker()) {
            return;
        }

        Marker marker = activeMarker;
        Minecraft minecraft = Minecraft.getInstance();
        LocalPlayer player = minecraft.player;

        if (marker == null || player == null || minecraft.level == null) {
            return;
        }

        double dx = marker.x() + 0.5D - player.getX();
        double dy = marker.y() + 0.5D - player.getY();
        double dz = marker.z() + 0.5D - player.getZ();

        int distance = (int) Math.round(Math.sqrt(dx * dx + dy * dy + dz * dz));
        String direction = getDirectionArrow(dx, dz, player.getYRot());

        Font font = minecraft.font;
        int screenWidth = graphics.guiWidth();
        int maxTextWidth = Math.max(
                font.width("ИВЕНТ: " + marker.name()),
                Math.max(
                        font.width(direction + "  " + distance + " блоков"),
                        font.width("X: " + marker.x() + "  Y: " + marker.y() + "  Z: " + marker.z())
                )
        );

        int panelWidth = Math.min(Math.max(168, maxTextWidth + 18), screenWidth - 16);
        int panelHeight = 48;
        int x = 8;
        int y = 8;

        graphics.fill(x, y, x + panelWidth, y + panelHeight, 0xB910151D);
        graphics.fill(x, y, x + 3, y + panelHeight, 0xFF36D399);

        String nameLine = trimToWidth(font, "ИВЕНТ: " + marker.name(), panelWidth - 14);
        String distanceLine = direction + "  " + distance + " блоков";
        String coordinatesLine = "X: " + marker.x() + "  Y: " + marker.y() + "  Z: " + marker.z();

        graphics.drawString(font, nameLine, x + 9, y + 6, 0xFFFFFFFF, true);
        graphics.drawString(font, distanceLine, x + 9, y + 19, 0xFF65E6A8, true);
        graphics.drawString(font, coordinatesLine, x + 9, y + 33, 0xFFB7C2D0, true);
    }

    private static Coordinates findCoordinates(String message, int fallbackY) {
        Integer x = findFirstInt(X_PATTERN, message);
        Integer y = findFirstInt(Y_PATTERN, message);
        Integer z = findFirstInt(Z_PATTERN, message);

        if (x != null && z != null) {
            int resolvedY = y == null ? fallbackY : y;
            return validCoordinates(x, resolvedY, z)
                    ? new Coordinates(x, resolvedY, z) : null;
        }

        Matcher xyzMatcher = COORDINATES_XYZ_PATTERN.matcher(message);
        if (xyzMatcher.find()) {
            try {
                int parsedX = Integer.parseInt(xyzMatcher.group(1));
                int parsedY = Integer.parseInt(xyzMatcher.group(2));
                int parsedZ = Integer.parseInt(xyzMatcher.group(3));
                return validCoordinates(parsedX, parsedY, parsedZ)
                        ? new Coordinates(parsedX, parsedY, parsedZ) : null;
            } catch (NumberFormatException ignored) {
                return null;
            }
        }

        Matcher xzMatcher = COORDINATES_XZ_PATTERN.matcher(message);
        if (xzMatcher.find()) {
            try {
                int parsedX = Integer.parseInt(xzMatcher.group(1));
                int parsedZ = Integer.parseInt(xzMatcher.group(2));
                return validCoordinates(parsedX, fallbackY, parsedZ)
                        ? new Coordinates(parsedX, fallbackY, parsedZ) : null;
            } catch (NumberFormatException ignored) {
                return null;
            }
        }

        return null;
    }

    private static Integer findFirstInt(Pattern pattern, String text) {
        Matcher matcher = pattern.matcher(text);
        if (!matcher.find()) {
            return null;
        }

        try {
            return Integer.parseInt(matcher.group(1));
        } catch (NumberFormatException ignored) {
            return null;
        }
    }

    private static boolean validCoordinates(int x, int y, int z) {
        return Math.abs((long) x) <= 30_000_000L
                && y >= -2048 && y <= 2048
                && Math.abs((long) z) <= 30_000_000L;
    }

    private static boolean containsEventKeyword(String message) {
        String lower = message.toLowerCase(Locale.ROOT);
        for (String keyword : EVENT_KEYWORDS) {
            if (lower.contains(keyword)) {
                return true;
            }
        }
        return false;
    }

    private static String findEventName(String message) {
        Matcher quoted = QUOTED_EVENT_NAME.matcher(message);
        if (quoted.find()) {
            return cleanName(quoted.group(1));
        }

        String lower = message.toLowerCase(Locale.ROOT);
        for (String eventName : KNOWN_EVENT_NAMES) {
            int index = lower.indexOf(eventName);
            if (index >= 0) {
                String found = message.substring(index, index + eventName.length());
                return cleanName(found);
            }
        }

        int eventIndex = lower.indexOf("ивент");
        if (eventIndex < 0) {
            eventIndex = lower.indexOf("event");
        }
        if (eventIndex < 0) {
            eventIndex = lower.indexOf("событ");
        }

        if (eventIndex >= 0) {
            int start = eventIndex + (lower.startsWith("событ", eventIndex) ? 5
                    : lower.startsWith("event", eventIndex) ? 5 : 5);
            String candidate = message.substring(start);
            Matcher coordinateWord = COORDINATE_WORD.matcher(candidate);
            if (coordinateWord.find()) {
                candidate = candidate.substring(0, coordinateWord.start());
            }
            candidate = candidate.replaceFirst(
                    "(?iu)^\\s*(?:начался|началось|стартовал|запущен|появился|обнаружен|активирован)\\s*[:—-]?\\s*",
                    ""
            );
            candidate = cleanName(candidate);
            if (!candidate.isBlank()) {
                return trimPlain(candidate, 42);
            }
        }

        return "Событие";
    }

    private static String cleanName(String name) {
        return name.replaceAll("[\\r\\n]", " ")
                .replaceAll("(?iu)\\s+(?:начался|началось|стартовал|запущен|появился|обнаружен|активирован)\\b.*$", "")
                .replaceAll("[!.,:;\\s]+$", "")
                .replaceAll("^[!.,:;\\s]+", "")
                .trim();
    }

    private static String trimPlain(String text, int maxLength) {
        if (text.length() <= maxLength) {
            return text;
        }
        return text.substring(0, Math.max(1, maxLength - 1)).trim() + "…";
    }

    private static String trimToWidth(Font font, String text, int maxWidth) {
        if (font.width(text) <= maxWidth) {
            return text;
        }

        String suffix = "…";
        String result = text;
        while (!result.isEmpty() && font.width(result + suffix) > maxWidth) {
            result = result.substring(0, result.length() - 1);
        }
        return result.isEmpty() ? suffix : result + suffix;
    }

    private static String getDirectionArrow(double dx, double dz, float playerYaw) {
        double targetYaw = Math.toDegrees(Math.atan2(-dx, dz));
        double relativeYaw = targetYaw - playerYaw;
        relativeYaw = (relativeYaw % 360.0 + 360.0) % 360.0;
        int sector = ((int) Math.round(relativeYaw / 45.0)) & 7;
        return new String[] {"↑", "↗", "→", "↘", "↓", "↙", "←", "↖"}[sector];
    }

    private record Coordinates(int x, int y, int z) {
    }

    private record Marker(String name, int x, int y, int z, long expiresAtMillis) {
    }

    private record PendingEvent(String name, long expiresAtMillis) {
    }
}

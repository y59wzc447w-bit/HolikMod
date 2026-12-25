package net.holikmod;

import net.minecraft.client.DeltaTracker;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.Font;
import net.minecraft.client.gui.GuiGraphics;
import net.minecraft.client.player.LocalPlayer;
import net.minecraft.world.entity.item.PrimedTnt;
import net.minecraft.world.phys.AABB;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;

/**
 * Displays live fuse timers for primed TNT entities within 100 blocks.
 * Only entities that the server has sent to this client can be detected.
 */
public final class TntHud {
    private static final int MAX_VISIBLE_ROWS = 4;

    private static volatile List<TntInfo> nearbyTnt = List.of();

    private TntHud() {
    }

    public static void tick(Minecraft minecraft) {
        LocalPlayer player = minecraft.player;
        if (player == null || minecraft.level == null || !HudConfig.showTntHud()) {
            nearbyTnt = List.of();
            return;
        }

        double maxDistance = HudConfig.tntRange();
        double maxDistanceSquared = maxDistance * maxDistance;
        AABB searchBox = player.getBoundingBox().inflate(maxDistance);
        List<PrimedTnt> entities = minecraft.level.getEntitiesOfClass(
                PrimedTnt.class,
                searchBox,
                PrimedTnt::isAlive
        );

        List<TntInfo> visible = new ArrayList<>();
        for (PrimedTnt tnt : entities) {
            double distanceSquared = player.distanceToSqr(tnt);
            if (distanceSquared > maxDistanceSquared) {
                continue;
            }

            String name = tnt.getCustomName() == null
                    ? "TNT"
                    : tnt.getCustomName().getString().trim();
            if (name.isBlank()) {
                name = "TNT";
            }

            visible.add(new TntInfo(
                    name,
                    Math.max(0, tnt.getFuse()),
                    distanceSquared
            ));
        }

        visible.sort(Comparator.comparingDouble(TntInfo::distanceSquared));
        nearbyTnt = List.copyOf(visible);
    }

    public static void renderHud(GuiGraphics graphics, DeltaTracker deltaTracker) {
        if (!HudConfig.showTntHud()) {
            return;
        }

        List<TntInfo> tntList = nearbyTnt;
        if (tntList.isEmpty()) {
            return;
        }

        Minecraft minecraft = Minecraft.getInstance();
        Font font = minecraft.font;

        int rows = Math.min(MAX_VISIBLE_ROWS, tntList.size());
        String title = "ДИНАМИТ РЯДОМ: " + tntList.size();

        List<String> lines = new ArrayList<>();
        int measuredWidth = font.width(title);
        for (int i = 0; i < rows; i++) {
            TntInfo info = tntList.get(i);
            double seconds = info.fuseTicks() / 20.0D;
            int distance = (int) Math.round(Math.sqrt(info.distanceSquared()));
            String line = String.format(
                    Locale.ROOT,
                    "%d) %s  ·  %.1fс  ·  %d блоков",
                    i + 1,
                    info.name(),
                    seconds,
                    distance
            );
            lines.add(line);
            measuredWidth = Math.max(measuredWidth, font.width(line));
        }

        int panelWidth = Math.min(
                Math.max(196, measuredWidth + 18),
                Math.max(176, Math.min(320, graphics.guiWidth() - 16))
        );
        int panelHeight = 19 + rows * 13 + 5;
        int x = Math.max(8, graphics.guiWidth() - panelWidth - 8);
        int y = 8;

        graphics.fill(x, y, x + panelWidth, y + panelHeight, 0xC0181010);
        graphics.fill(x, y, x + 3, y + panelHeight, 0xFFFF654A);
        graphics.drawString(font, title, x + 9, y + 6, 0xFFFF8B66, true);

        for (int i = 0; i < rows; i++) {
            TntInfo info = tntList.get(i);
            int color = info.fuseTicks() <= 20 ? 0xFFFF5555
                    : info.fuseTicks() <= 40 ? 0xFFFFB347
                    : 0xFFFFFFFF;
            String line = trimToWidth(font, lines.get(i), panelWidth - 18);
            graphics.drawString(font, line, x + 9, y + 20 + i * 13, color, true);
        }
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

    private record TntInfo(String name, int fuseTicks, double distanceSquared) {
    }
}

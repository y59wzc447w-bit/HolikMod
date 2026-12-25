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
    private static final double MAX_DISTANCE = 100.0D;
    private static final double MAX_DISTANCE_SQUARED = MAX_DISTANCE * MAX_DISTANCE;
    private static final int MAX_VISIBLE_ROWS = 4;

    private static volatile List<TntInfo> nearbyTnt = List.of();

    private TntHud() {
    }

    public static void tick(Minecraft minecraft) {
        LocalPlayer player = minecraft.player;
        if (player == null || minecraft.level == null) {
            nearbyTnt = List.of();
            return;
        }

        AABB searchBox = player.getBoundingBox().inflate(MAX_DISTANCE);
        List<PrimedTnt> entities = minecraft.level.getEntitiesOfClass(
                PrimedTnt.class,
                searchBox,
                PrimedTnt::isAlive
        );

        List<TntInfo> visible = new ArrayList<>();
        for (PrimedTnt tnt : entities) {
            double distanceSquared = player.distanceToSqr(tnt);
            if (distanceSquared > MAX_DISTANCE_SQUARED) {
                continue;
            }

            visible.add(new TntInfo(
                    Math.max(0, tnt.getFuse()),
                    distanceSquared
            ));
        }

        visible.sort(Comparator.comparingDouble(TntInfo::distanceSquared));
        nearbyTnt = List.copyOf(visible);
    }

    public static void renderHud(GuiGraphics graphics, DeltaTracker deltaTracker) {
        List<TntInfo> tntList = nearbyTnt;
        if (tntList.isEmpty()) {
            return;
        }

        Minecraft minecraft = Minecraft.getInstance();
        Font font = minecraft.font;

        int rows = Math.min(MAX_VISIBLE_ROWS, tntList.size());
        String title = "ДИНАМИТ РЯДОМ: " + tntList.size();
        int panelWidth = 196;
        int panelHeight = 19 + rows * 13 + 5;
        int x = Math.max(8, graphics.guiWidth() - panelWidth - 8);
        int y = 8;

        graphics.fill(x, y, x + panelWidth, y + panelHeight, 0xC0181010);
        graphics.fill(x, y, x + 3, y + panelHeight, 0xFFFF654A);
        graphics.drawString(font, title, x + 9, y + 6, 0xFFFF8B66, true);

        for (int i = 0; i < rows; i++) {
            TntInfo info = tntList.get(i);
            double seconds = info.fuseTicks() / 20.0D;
            int distance = (int) Math.round(Math.sqrt(info.distanceSquared()));
            String line = String.format(
                    Locale.ROOT,
                    "%d) %.1fс  ·  %d блоков",
                    i + 1,
                    seconds,
                    distance
            );

            int color = info.fuseTicks() <= 20 ? 0xFFFF5555
                    : info.fuseTicks() <= 40 ? 0xFFFFB347
                    : 0xFFFFFFFF;
            graphics.drawString(font, line, x + 9, y + 20 + i * 13, color, true);
        }
    }

    private record TntInfo(int fuseTicks, double distanceSquared) {
    }
}

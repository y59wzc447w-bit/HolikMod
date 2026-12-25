package net.holikmod;

import net.minecraft.client.DeltaTracker;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.Font;
import net.minecraft.client.gui.GuiGraphics;
import org.lwjgl.glfw.GLFW;

import java.util.ArrayDeque;
import java.util.Deque;

/**
 * Keystrokes and accurate click-per-second HUD.
 * Mouse clicks are recorded from MouseHandler's actual press callback.
 */
public final class KeystrokesHud {
    private static final long CPS_WINDOW_MS = 1_000L;
    private static final int PANEL_WIDTH = 148;
    private static final int PANEL_HEIGHT = 82;

    private static final Deque<Long> leftClicks = new ArrayDeque<>();
    private static final Deque<Long> rightClicks = new ArrayDeque<>();

    private static volatile boolean up;
    private static volatile boolean left;
    private static volatile boolean down;
    private static volatile boolean right;
    private static volatile boolean jump;
    private static volatile boolean sprint;
    private static volatile int leftCps;
    private static volatile int rightCps;
    private static volatile boolean inGame;

    private KeystrokesHud() {
    }

    public static void onMouseButton(int button, int action) {
        if (action != GLFW.GLFW_PRESS) {
            return;
        }

        long now = System.currentTimeMillis();
        if (button == GLFW.GLFW_MOUSE_BUTTON_LEFT) {
            leftClicks.addLast(now);
        } else if (button == GLFW.GLFW_MOUSE_BUTTON_RIGHT) {
            rightClicks.addLast(now);
        }
    }

    public static void tick(Minecraft minecraft) {
        if (minecraft.player == null || minecraft.level == null) {
            inGame = false;
            up = left = down = right = jump = sprint = false;
            leftClicks.clear();
            rightClicks.clear();
            leftCps = rightCps = 0;
            return;
        }

        inGame = true;
        up = minecraft.options.keyUp.isDown();
        left = minecraft.options.keyLeft.isDown();
        down = minecraft.options.keyDown.isDown();
        right = minecraft.options.keyRight.isDown();
        jump = minecraft.options.keyJump.isDown();
        sprint = minecraft.options.keySprint.isDown();

        long now = System.currentTimeMillis();
        trimOldClicks(leftClicks, now);
        trimOldClicks(rightClicks, now);
        leftCps = leftClicks.size();
        rightCps = rightClicks.size();
    }

    private static void trimOldClicks(Deque<Long> clicks, long now) {
        while (!clicks.isEmpty() && now - clicks.peekFirst() > CPS_WINDOW_MS) {
            clicks.removeFirst();
        }
    }

    public static void renderHud(GuiGraphics graphics, DeltaTracker deltaTracker) {
        if (!HudConfig.showKeystrokes() || !inGame) {
            return;
        }

        Minecraft minecraft = Minecraft.getInstance();
        Font font = minecraft.font;

        int x = 8;
        int y = graphics.guiHeight() - PANEL_HEIGHT - 8;
        graphics.fill(x, y, x + PANEL_WIDTH, y + PANEL_HEIGHT, 0xB910141C);
        graphics.fill(x, y, x + PANEL_WIDTH, y + 1, 0xFF69798C);
        graphics.drawString(font, "KEYSTROKES", x + 7, y + 5, 0xFFEAF0F7, true);

        drawKey(graphics, font, "W", x + 22, y + 19, up);
        drawKey(graphics, font, "A", x + 2, y + 38, left);
        drawKey(graphics, font, "S", x + 22, y + 38, down);
        drawKey(graphics, font, "D", x + 42, y + 38, right);
        drawKey(graphics, font, "SPC", x + 2, y + 57, jump, 60);

        drawMouseBox(graphics, font, "ЛКМ", leftCps, x + 70, y + 19);
        drawMouseBox(graphics, font, "ПКМ", rightCps, x + 70, y + 43);

        String sprintText = sprint ? "SPRINT: ON" : "SPRINT: OFF";
        graphics.drawString(
                font,
                sprintText,
                x + 70,
                y + 68,
                sprint ? 0xFF65E6A8 : 0xFF9099A5,
                true
        );
    }

    private static void drawKey(
            GuiGraphics graphics,
            Font font,
            String label,
            int x,
            int y,
            boolean pressed
    ) {
        drawKey(graphics, font, label, x, y, pressed, 18);
    }

    private static void drawKey(
            GuiGraphics graphics,
            Font font,
            String label,
            int x,
            int y,
            boolean pressed,
            int width
    ) {
        int background = pressed ? 0xFF315C50 : 0xFF252E39;
        int border = pressed ? 0xFF65E6A8 : 0xFF596575;
        graphics.fill(x, y, x + width, y + 17, background);
        graphics.fill(x, y, x + width, y + 1, border);
        graphics.fill(x, y + 16, x + width, y + 17, border);
        graphics.drawString(
                font,
                label,
                x + (width - font.width(label)) / 2,
                y + 4,
                0xFFFFFFFF,
                true
        );
    }

    private static void drawMouseBox(
            GuiGraphics graphics,
            Font font,
            String label,
            int cps,
            int x,
            int y
    ) {
        graphics.fill(x, y, x + 70, y + 21, 0xFF252E39);
        graphics.fill(x, y, x + 70, y + 1, 0xFF596575);
        graphics.drawString(font, label, x + 5, y + 6, 0xFFEAF0F7, true);
        String cpsLabel = cps + " CPS";
        graphics.drawString(
                font,
                cpsLabel,
                x + 66 - font.width(cpsLabel),
                y + 6,
                cps > 0 ? 0xFF65E6A8 : 0xFFB4BDC8,
                true
        );
    }
}

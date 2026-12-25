package net.holikmod;

import net.minecraft.client.gui.GuiGraphics;
import net.minecraft.client.gui.components.Button;
import net.minecraft.client.gui.screens.Screen;
import net.minecraft.network.chat.Component;

import java.util.function.BooleanSupplier;

/**
 * In-game control panel for HolikMod's HUD modules.
 * Open with Right Shift; every change is saved immediately.
 */
public final class HudSettingsScreen extends Screen {
    private static final int PANEL_HEIGHT = 278;
    private int panelX;
    private int panelY;
    private int panelWidth;

    public HudSettingsScreen(Screen parent) {
        super(Component.literal("HolikMod HUD"));
    }

    @Override
    protected void init() {
        panelWidth = Math.min(430, this.width - 24);
        panelX = (this.width - panelWidth) / 2;
        panelY = (this.height - PANEL_HEIGHT) / 2;

        int leftX = panelX + 16;
        int columnGap = 12;
        int columnWidth = (panelWidth - 44) / 2;
        int rightX = leftX + columnWidth + columnGap;
        int buttonHeight = 22;
        int firstRow = panelY + 54;
        int rowGap = 27;

        addToggle(leftX, firstRow, columnWidth, buttonHeight,
                "HP игроков", HudConfig::showPlayerHp, HudConfig::togglePlayerHp);
        addToggle(leftX, firstRow + rowGap, columnWidth, buttonHeight,
                "Золотые сердца", HudConfig::showGoldenHearts, HudConfig::toggleGoldenHearts);
        addToggle(leftX, firstRow + rowGap * 2, columnWidth, buttonHeight,
                "Броня противника", HudConfig::showEnemyArmor, HudConfig::toggleEnemyArmor);
        addToggle(leftX, firstRow + rowGap * 3, columnWidth, buttonHeight,
                "Эффекты противника", HudConfig::showEnemyEffects, HudConfig::toggleEnemyEffects);
        addToggle(leftX, firstRow + rowGap * 4, columnWidth, buttonHeight,
                "Keystrokes + CPS", HudConfig::showKeystrokes, HudConfig::toggleKeystrokes);

        addToggle(rightX, firstRow, columnWidth, buttonHeight,
                "Таймер динамита", HudConfig::showTntHud, HudConfig::toggleTntHud);
        addToggle(rightX, firstRow + rowGap, columnWidth, buttonHeight,
                "Метка /event", HudConfig::showEventMarker, HudConfig::toggleEventMarker);

        int playerRangeY = firstRow + rowGap * 2 + 5;
        int tntRangeY = playerRangeY + 56;
        addRenderableWidget(Button.builder(Component.literal("−"), button ->
                        HudConfig.changePlayerRange(-8))
                .bounds(rightX, playerRangeY + 18, 38, buttonHeight).build());
        addRenderableWidget(Button.builder(Component.literal("+"), button ->
                        HudConfig.changePlayerRange(8))
                .bounds(rightX + columnWidth - 38, playerRangeY + 18, 38, buttonHeight).build());

        addRenderableWidget(Button.builder(Component.literal("−"), button ->
                        HudConfig.changeTntRange(-16))
                .bounds(rightX, tntRangeY + 18, 38, buttonHeight).build());
        addRenderableWidget(Button.builder(Component.literal("+"), button ->
                        HudConfig.changeTntRange(16))
                .bounds(rightX + columnWidth - 38, tntRangeY + 18, 38, buttonHeight).build());

        addRenderableWidget(Button.builder(Component.literal("Сбросить"), button -> {
                    HudConfig.resetDefaults();
                    this.rebuildWidgets();
                })
                .bounds(leftX, panelY + 238, columnWidth, 22).build());
        addRenderableWidget(Button.builder(Component.literal("Готово"), button -> this.onClose())
                .bounds(rightX, panelY + 238, columnWidth, 22).build());
    }

    private void addToggle(
            int x,
            int y,
            int width,
            int height,
            String label,
            BooleanSupplier enabled,
            Runnable toggle
    ) {
        addRenderableWidget(Button.builder(toggleText(label, enabled.getAsBoolean()), button -> {
                    toggle.run();
                    button.setMessage(toggleText(label, enabled.getAsBoolean()));
                })
                .bounds(x, y, width, height).build());
    }

    private static Component toggleText(String label, boolean enabled) {
        return Component.literal(label + ": " + (enabled ? "ВКЛ" : "ВЫКЛ"));
    }

    @Override
    public void render(GuiGraphics graphics, int mouseX, int mouseY, float delta) {
        renderBackground(graphics, mouseX, mouseY, delta);

        graphics.fill(panelX, panelY, panelX + panelWidth, panelY + PANEL_HEIGHT, 0xE8121923);
        graphics.fill(panelX, panelY, panelX + panelWidth, panelY + 2, 0xFF42C99A);
        graphics.fill(panelX, panelY + PANEL_HEIGHT - 2, panelX + panelWidth,
                panelY + PANEL_HEIGHT, 0xFF364453);

        graphics.drawCenteredString(font, "HOLIKMOD  •  HUD", width / 2, panelY + 12, 0xFFFFFFFF);
        graphics.drawCenteredString(font, "Right Shift — HUD  •  F8 — браузер", width / 2,
                panelY + 30, 0xFF9EADBD);

        int rightX = panelX + 16 + (panelWidth - 44) / 2 + 12;
        int columnWidth = (panelWidth - 44) / 2;
        int playerRangeY = panelY + 54 + 27 * 2 + 5;
        int tntRangeY = playerRangeY + 56;

        graphics.drawString(font, "Дистанция игроков: " + HudConfig.playerRange() + " блоков",
                rightX, playerRangeY, 0xFFEAF0F7);
        graphics.drawString(font, "Радиус динамита: " + HudConfig.tntRange() + " блоков",
                rightX, tntRangeY, 0xFFEAF0F7);

        super.render(graphics, mouseX, mouseY, delta);
    }

    @Override
    public void onClose() {
        HudConfig.save();
        if (minecraft != null) {
            minecraft.setScreen(null);
        }
    }

    @Override
    public boolean isPauseScreen() {
        return false;
    }
}

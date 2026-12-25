package net.holikmod;

import io.github.trethore.graphene.api.runtime.GrapheneRuntimeState;
import io.github.trethore.graphene.fabric.api.widget.GrapheneWebViewWidget;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.GuiGraphics;
import net.minecraft.client.gui.components.Button;
import net.minecraft.client.gui.components.EditBox;
import net.minecraft.client.gui.screens.Screen;
import net.minecraft.client.input.KeyEvent;
import net.minecraft.network.chat.Component;
import org.lwjgl.glfw.GLFW;

import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;

/**
 * Chromium-based web browser displayed directly inside Minecraft.
 * The browser engine is provided by the bundled Graphene library.
 */
public final class HolikBrowserScreen extends Screen {
    private static final String HOME_URL = "https://www.google.com";
    private static final int MARGIN = 8;
    private static final int TOOLBAR_Y = 10;
    private static final int BUTTON_SIZE = 24;
    private static final int BROWSER_TOP = 40;

    private final Screen parent;
    private GrapheneWebViewWidget browser;
    private EditBox addressBar;
    private String addressValue = HOME_URL;

    public HolikBrowserScreen(Screen parent) {
        super(Component.literal("HolikMod Browser"));
        this.parent = parent;
    }

    @Override
    protected void init() {
        int x = MARGIN;
        addRenderableWidget(Button.builder(Component.literal("←"), button -> {
                    if (browser != null) browser.goBack();
                })
                .bounds(x, TOOLBAR_Y, BUTTON_SIZE, 20).build());
        x += BUTTON_SIZE + 3;

        addRenderableWidget(Button.builder(Component.literal("→"), button -> {
                    if (browser != null) browser.goForward();
                })
                .bounds(x, TOOLBAR_Y, BUTTON_SIZE, 20).build());
        x += BUTTON_SIZE + 3;

        addRenderableWidget(Button.builder(Component.literal("↻"), button -> {
                    if (browser != null) browser.reload();
                })
                .bounds(x, TOOLBAR_Y, BUTTON_SIZE, 20).build());
        x += BUTTON_SIZE + 6;

        int goWidth = 42;
        int addressWidth = Math.max(48, width - x - goWidth - MARGIN - 4);
        addressBar = new EditBox(font, x, TOOLBAR_Y, addressWidth, 20,
                Component.literal("Search or enter address"));
        addressBar.setMaxLength(2048);
        addressBar.setValue(addressValue);
        addressBar.setResponder(value -> addressValue = value);
        addRenderableWidget(addressBar);

        addRenderableWidget(Button.builder(Component.literal("GO"), button -> navigateFromAddress())
                .bounds(x + addressWidth + 4, TOOLBAR_Y, goWidth, 20).build());

        if (browser != null) {
            browser.setPosition(MARGIN, BROWSER_TOP);
            browser.setSize(Math.max(1, width - MARGIN * 2),
                    Math.max(1, height - BROWSER_TOP - MARGIN));
            addRenderableWidget(browser);
        } else {
            ensureBrowser();
        }
    }

    private void ensureBrowser() {
        if (browser != null || minecraft == null) {
            return;
        }

        if (HolikModClient.grapheneContext().runtime().state() != GrapheneRuntimeState.RUNNING) {
            return;
        }

        browser = new GrapheneWebViewWidget(
                HolikModClient.grapheneContext(),
                this,
                MARGIN,
                BROWSER_TOP,
                Math.max(1, width - MARGIN * 2),
                Math.max(1, height - BROWSER_TOP - MARGIN),
                Component.empty(),
                normalizeAddress(addressValue)
        );
        addRenderableWidget(browser);
    }

    private void navigateFromAddress() {
        String url = normalizeAddress(addressBar.getValue());
        addressValue = url;
        addressBar.setValue(url);
        if (browser != null) {
            browser.navigate(url);
        }
    }

    private static String normalizeAddress(String input) {
        String value = input == null ? "" : input.trim();
        if (value.isEmpty()) {
            return HOME_URL;
        }

        if (value.matches("(?i)^https?://.*")) {
            return value;
        }

        if (value.contains("://")) {
            return searchUrl(value);
        }

        if (!value.contains(" ") && value.contains(".")) {
            return "https://" + value;
        }

        return searchUrl(value);
    }

    private static String searchUrl(String query) {
        return "https://www.google.com/search?q="
                + URLEncoder.encode(query, StandardCharsets.UTF_8);
    }

    @Override
    public boolean keyPressed(KeyEvent event) {
        if (event.key() == GLFW.GLFW_KEY_ESCAPE) {
            onClose();
            return true;
        }

        if ((event.key() == GLFW.GLFW_KEY_ENTER || event.key() == GLFW.GLFW_KEY_KP_ENTER)
                && addressBar != null && addressBar.isFocused()) {
            navigateFromAddress();
            return true;
        }

        return super.keyPressed(event);
    }

    @Override
    public void render(GuiGraphics graphics, int mouseX, int mouseY, float delta) {
        ensureBrowser();
        renderBackground(graphics, mouseX, mouseY, delta);
        graphics.fill(MARGIN, BROWSER_TOP, width - MARGIN, height - MARGIN, 0xFF10151D);

        if (browser == null) {
            String state = HolikModClient.grapheneContext().runtime().state().name();
            String message = "Запуск встроенного браузера Chromium… (" + state + ")";
            graphics.drawCenteredString(font, message, width / 2, height / 2 - 4, 0xFFEAF0F7);
            graphics.drawCenteredString(font, "При первом запуске движок может загружаться дольше.",
                    width / 2, height / 2 + 12, 0xFF9EADBD);
        } else if (addressBar != null && !addressBar.isFocused()) {
            String currentUrl = browser.currentUrl();
            if (currentUrl != null && !currentUrl.isBlank()
                    && !currentUrl.equals(addressBar.getValue())) {
                addressBar.setValue(currentUrl);
                addressValue = currentUrl;
            }
        }

        super.render(graphics, mouseX, mouseY, delta);
    }

    @Override
    public void onClose() {
        if (minecraft != null) {
            minecraft.setScreen(parent);
        } else {
            super.onClose();
        }
    }

    @Override
    public boolean isPauseScreen() {
        return false;
    }
}

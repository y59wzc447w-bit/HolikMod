package net.holikmod;

import com.mojang.blaze3d.vertex.PoseStack;
import net.fabricmc.api.ClientModInitializer;
import net.fabricmc.fabric.api.client.event.lifecycle.v1.ClientTickEvents;
import net.fabricmc.fabric.api.client.message.v1.ClientReceiveMessageEvents;
import net.fabricmc.fabric.api.client.message.v1.ClientSendMessageEvents;
import net.fabricmc.fabric.api.client.rendering.v1.hud.HudElementRegistry;
import net.fabricmc.fabric.api.client.rendering.v1.world.WorldRenderContext;
import net.fabricmc.fabric.api.client.rendering.v1.world.WorldRenderEvents;
import net.minecraft.client.Camera;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.Font;
import net.minecraft.client.multiplayer.ClientLevel;
import net.minecraft.resources.Identifier;
import net.minecraft.client.renderer.LightTexture;
import net.minecraft.client.renderer.MultiBufferSource;
import net.minecraft.world.entity.player.Player;
import net.minecraft.world.phys.Vec3;
import net.minecraft.world.scores.DisplaySlot;
import net.minecraft.world.scores.Objective;
import net.minecraft.world.scores.ReadOnlyScoreInfo;
import net.minecraft.world.scores.Scoreboard;
import net.minecraft.world.scores.criteria.ObjectiveCriteria;
import org.joml.Matrix4f;

/**
 * Client-only HP overlay for multiplayer PvP servers.
 *
 * Other players' live health is not generally sent to a vanilla client.
 * This mod deliberately reads a HEALTH scoreboard objective supplied by
 * the server instead of guessing or using the local Player#getHealth value.
 */
public final class HolikModClient implements ClientModInitializer {
    private static final double MAX_RENDER_DISTANCE_SQUARED = 48.0 * 48.0;
    private static final int BAR_SEGMENTS = 10;
    private static final float TEXT_SCALE = 0.025F;

    @Override
    public void onInitializeClient() {
        WorldRenderEvents.END_MAIN.register(HolikModClient::renderPlayerHealth);
        HudElementRegistry.addLast(
                Identifier.fromNamespaceAndPath("holikmod", "event_marker"),
                EventMarker::renderHud
        );
        HudElementRegistry.addLast(
                Identifier.fromNamespaceAndPath("holikmod", "tnt_hud"),
                TntHud::renderHud
        );

        ClientReceiveMessageEvents.GAME.register(
                (message, overlay) -> EventMarker.handleMessage(message.getString())
        );
        ClientReceiveMessageEvents.CHAT.register(
                (message, signedMessage, sender, params, receptionTimestamp) ->
                        EventMarker.handleMessage(message.getString())
        );
        ClientSendMessageEvents.COMMAND.register(EventMarker::onCommandSent);

        ClientTickEvents.END_CLIENT_TICK.register(client -> {
            UpdateManager.flushNotification(client);
            EventMarker.tick(client);
            TntHud.tick(client);
        });
        UpdateManager.checkForUpdates();
    }

    private static void renderPlayerHealth(WorldRenderContext context) {
        Minecraft minecraft = Minecraft.getInstance();
        ClientLevel level = minecraft.level;
        Player localPlayer = minecraft.player;

        if (level == null || localPlayer == null || minecraft.gameRenderer == null) {
            return;
        }

        Scoreboard scoreboard = level.getScoreboard();
        Camera camera = minecraft.gameRenderer.getMainCamera();
        Vec3 cameraPosition = camera.position();
        Font font = minecraft.font;
        PoseStack matrices = context.matrices();
        MultiBufferSource buffers = context.consumers();

        for (Player target : level.players()) {
            if (target == localPlayer || !target.isAlive() || target.isSpectator()) {
                continue;
            }
            if (target.isInvisibleTo(localPlayer)) {
                continue;
            }
            if (target.distanceToSqr(localPlayer) > MAX_RENDER_DISTANCE_SQUARED) {
                continue;
            }

            Integer health = findServerHealth(scoreboard, target);
            float absorption = Math.max(0.0F, target.getAbsorptionAmount());
            if ((health == null || health < 0) && absorption <= 0.0F) {
                continue;
            }

            renderOne(matrices, buffers, font, camera, cameraPosition,
                    target, health, absorption);
        }
    }

    /**
     * Finds an actual score received from the server. Prefer the below-name
     * slot, then check any other HEALTH objective sent to this client.
     */
    private static Integer findServerHealth(Scoreboard scoreboard, Player target) {
        Objective belowName = scoreboard.getDisplayObjective(DisplaySlot.BELOW_NAME);
        if (isHealthObjective(belowName)) {
            Integer score = readScore(scoreboard, target, belowName);
            if (score != null) {
                return score;
            }
        }

        for (Objective objective : scoreboard.getObjectives()) {
            if (objective == belowName || !isHealthObjective(objective)) {
                continue;
            }

            Integer score = readScore(scoreboard, target, objective);
            if (score != null) {
                return score;
            }
        }

        return null;
    }

    private static boolean isHealthObjective(Objective objective) {
        return objective != null && objective.getCriteria() == ObjectiveCriteria.HEALTH;
    }

    private static Integer readScore(Scoreboard scoreboard, Player target, Objective objective) {
        ReadOnlyScoreInfo scoreInfo = scoreboard.getPlayerScoreInfo(target, objective);
        return scoreInfo == null ? null : scoreInfo.value();
    }

    private static void renderOne(
            PoseStack matrices,
            MultiBufferSource buffers,
            Font font,
            Camera camera,
            Vec3 cameraPosition,
            Player target,
            Integer health,
            float absorption
    ) {
        Vec3 relativePosition = target.position()
                .add(0.0, target.getBbHeight() + 0.42, 0.0)
                .subtract(cameraPosition);

        boolean hasHealth = health != null && health >= 0;
        float ratio = hasHealth
                ? Math.max(0.0F, Math.min(1.0F, health / 20.0F))
                : 0.0F;
        int healthColor = ratio > 0.60F ? 0xFF55FF55
                : ratio > 0.30F ? 0xFFFFFF55
                : 0xFFFF5555;

        String label = hasHealth ? "HP: " + health : "";
        String fullBar = "||||||||||";
        int filledSegments = Math.max(0, Math.min(BAR_SEGMENTS,
                Math.round(ratio * BAR_SEGMENTS)));
        String filledBar = "|".repeat(filledSegments);
        String emptyBar = "|".repeat(BAR_SEGMENTS - filledSegments);

        String absorptionLabel = "";
        if (absorption > 0.0F) {
            int heartCount = Math.max(1, Math.min(10, (int) Math.ceil(absorption / 2.0F)));
            String hearts = "♥".repeat(heartCount);
            String amount = Math.abs(absorption - Math.round(absorption)) < 0.05F
                    ? Integer.toString(Math.round(absorption))
                    : String.format(java.util.Locale.ROOT, "%.1f", absorption);
            absorptionLabel = hearts + " +" + amount;
        }

        matrices.pushPose();
        try {
            matrices.translate(relativePosition.x, relativePosition.y, relativePosition.z);
            matrices.mulPose(camera.rotation());
            matrices.scale(-TEXT_SCALE, -TEXT_SCALE, TEXT_SCALE);

            Matrix4f pose = matrices.last().pose();
            float lineY = 0.0F;

            if (!absorptionLabel.isEmpty()) {
                float absorptionX = -font.width(absorptionLabel) / 2.0F;
                font.drawInBatch(
                        absorptionLabel,
                        absorptionX,
                        lineY,
                        0xFFFFD54A,
                        true,
                        pose,
                        buffers,
                        Font.DisplayMode.NORMAL,
                        0x99000000,
                        LightTexture.FULL_BRIGHT
                );
                lineY += font.lineHeight;
            }

            if (hasHealth) {
                float labelX = -font.width(label) / 2.0F;
                float barX = -font.width(fullBar) / 2.0F;

                font.drawInBatch(
                        label,
                        labelX,
                        lineY,
                        healthColor,
                        true,
                        pose,
                        buffers,
                        Font.DisplayMode.NORMAL,
                        0x99000000,
                        LightTexture.FULL_BRIGHT
                );
                lineY += font.lineHeight;

                if (!filledBar.isEmpty()) {
                    font.drawInBatch(
                            filledBar,
                            barX,
                            lineY,
                            healthColor,
                            true,
                            pose,
                            buffers,
                            Font.DisplayMode.NORMAL,
                            0x99000000,
                            LightTexture.FULL_BRIGHT
                    );
                }

                if (!emptyBar.isEmpty()) {
                    font.drawInBatch(
                            emptyBar,
                            barX + font.width(filledBar),
                            lineY,
                            0xFF777777,
                            true,
                            pose,
                            buffers,
                            Font.DisplayMode.NORMAL,
                            0x99000000,
                            LightTexture.FULL_BRIGHT
                    );
                }
            }
        } finally {
            matrices.popPose();
        }
    }
}

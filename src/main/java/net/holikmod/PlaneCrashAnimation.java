package net.holikmod;

import com.mojang.blaze3d.vertex.PoseStack;
import com.mojang.blaze3d.vertex.VertexConsumer;
import com.mojang.math.Axis;
import net.fabricmc.api.ClientModInitializer;
import net.fabricmc.fabric.api.client.event.lifecycle.v1.ClientTickEvents;
import net.fabricmc.fabric.api.client.rendering.v1.world.WorldRenderEvents;
import net.minecraft.client.Minecraft;
import net.minecraft.client.multiplayer.ClientLevel;
import net.minecraft.client.renderer.MultiBufferSource;
import net.minecraft.client.renderer.rendertype.RenderTypes;
import net.minecraft.client.resources.sounds.SimpleSoundInstance;
import net.minecraft.core.particles.ParticleTypes;
import net.minecraft.sounds.SoundEvents;
import net.minecraft.world.entity.player.Player;
import net.minecraft.world.phys.Vec3;

import org.joml.Matrix4f;

import java.util.HashMap;
import java.util.HashSet;
import java.util.Iterator;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

public class PlaneCrashAnimation implements ClientModInitializer {
    private static final Map<UUID, CrashInstance> ACTIVE_CRASHES = new HashMap<>();
    private static final Set<UUID> TRIGGERED_PLAYERS = new HashSet<>();
    private static final Map<UUID, Long> LAST_SEEN_PLAYER_TICKS = new HashMap<>();
    private static final long DURATION_MS = 1200L;
    private static final long PLAYER_TRACK_TIMEOUT_TICKS = 1200L;

    private ClientLevel trackedLevel;

    private static class CrashInstance {
        final Vec3 targetPos;
        final long startTime;
        boolean exploded = false;

        CrashInstance(Vec3 targetPos, long startTime) {
            this.targetPos = targetPos;
            this.startTime = startTime;
        }
    }

    @Override
    public void onInitializeClient() {
        ClientTickEvents.END_CLIENT_TICK.register(this::onClientTick);
        WorldRenderEvents.AFTER_ENTITIES.register(context -> {
            Minecraft mc = Minecraft.getInstance();
            if (mc.level == null || mc.player == null || mc.gameRenderer == null) {
                return;
            }

            Vec3 cameraPos = mc.gameRenderer.getMainCamera().position();
            renderPlanes(context.matrices(), cameraPos, context.consumers());
        });
    }

    private void onClientTick(Minecraft mc) {
        ClientLevel level = mc.level;
        if (level == null || mc.player == null) {
            ACTIVE_CRASHES.clear();
            TRIGGERED_PLAYERS.clear();
            LAST_SEEN_PLAYER_TICKS.clear();
            trackedLevel = null;
            return;
        }

        // A new ClientLevel means the player changed server/world. Do not
        // carry death state or old plane effects into the new session.
        if (trackedLevel != level) {
            ACTIVE_CRASHES.clear();
            TRIGGERED_PLAYERS.clear();
            LAST_SEEN_PLAYER_TICKS.clear();
            trackedLevel = level;
        }

        // Only remote players trigger this cosmetic effect. Mobs, pets and
        // other LivingEntity types are deliberately ignored.
        for (Player player : level.players()) {
            if (player == mc.player) {
                continue;
            }

            UUID playerId = player.getUUID();
            LAST_SEEN_PLAYER_TICKS.put(playerId, level.getGameTime());
            boolean dead = player.isDeadOrDying() || player.getHealth() <= 0.0f;
            if (dead) {
                if (TRIGGERED_PLAYERS.add(playerId)) {
                    ACTIVE_CRASHES.put(playerId,
                            new CrashInstance(player.position(), System.currentTimeMillis()));
                    mc.getSoundManager().play(SimpleSoundInstance.forUI(
                            SoundEvents.FIREWORK_ROCKET_LAUNCH, 0.5f, 1.5f));
                }
            } else {
                // A living player has respawned; allow the next death to
                // trigger another animation, without relying on reusable entity IDs.
                TRIGGERED_PLAYERS.remove(playerId);
            }
        }

        // Forget players that have left this client world for a while.
        // A short grace period avoids treating a temporary entity removal
        // during a death/respawn transition as a brand-new player.
        long currentGameTick = level.getGameTime();
        Iterator<Map.Entry<UUID, Long>> seenIt = LAST_SEEN_PLAYER_TICKS.entrySet().iterator();
        while (seenIt.hasNext()) {
            Map.Entry<UUID, Long> entry = seenIt.next();
            if (currentGameTick - entry.getValue() > PLAYER_TRACK_TIMEOUT_TICKS) {
                TRIGGERED_PLAYERS.remove(entry.getKey());
                seenIt.remove();
            }
        }

        long now = System.currentTimeMillis();
        Iterator<Map.Entry<UUID, CrashInstance>> it = ACTIVE_CRASHES.entrySet().iterator();
        while (it.hasNext()) {
            CrashInstance crash = it.next().getValue();
            float t = (now - crash.startTime) / (float) DURATION_MS;

            if (t < 1.0f) {
                Vec3 pos = getPlanePosition(crash.targetPos, t);
                level.addParticle(ParticleTypes.CAMPFIRE_COSY_SMOKE, pos.x, pos.y, pos.z, 0.0, 0.02, 0.0);
                level.addParticle(ParticleTypes.FLAME, pos.x, pos.y, pos.z, 0.0, 0.0, 0.0);
            } else {
                if (!crash.exploded) {
                    crash.exploded = true;
                    mc.getSoundManager().play(SimpleSoundInstance.forUI(SoundEvents.GENERIC_EXPLODE.value(), 0.8f, 2.0f));
                    level.addParticle(ParticleTypes.EXPLOSION_EMITTER, crash.targetPos.x, crash.targetPos.y + 0.5, crash.targetPos.z, 0.0, 0.0, 0.0);
                    for (int i = 0; i < 20; i++) {
                        double vx = (level.random.nextDouble() - 0.5) * 0.4;
                        double vy = level.random.nextDouble() * 0.4;
                        double vz = (level.random.nextDouble() - 0.5) * 0.4;
                        level.addParticle(ParticleTypes.FLAME, crash.targetPos.x, crash.targetPos.y + 0.5, crash.targetPos.z, vx, vy, vz);
                        level.addParticle(ParticleTypes.LARGE_SMOKE, crash.targetPos.x, crash.targetPos.y + 0.5, crash.targetPos.z, vx, vy, vz);
                    }
                }
                if (t >= 1.3f) {
                    it.remove();
                }
            }
        }
    }

    private static Vec3 getPlanePosition(Vec3 target, float t) {
        float clamped = Math.min(1.0f, Math.max(0.0f, t));
        double startX = target.x - 10.0;
        double startY = target.y + 16.0;
        double startZ = target.z - 10.0;
        return new Vec3(
            startX + (target.x - startX) * clamped,
            startY + (target.y - startY) * clamped,
            startZ + (target.z - startZ) * clamped
        );
    }

    private void renderPlanes(PoseStack poseStack, Vec3 cameraPos, MultiBufferSource consumers) {
        if (poseStack == null || consumers == null || ACTIVE_CRASHES.isEmpty()) return;

        long now = System.currentTimeMillis();
        VertexConsumer buffer = consumers.getBuffer(RenderTypes.debugFilledBox());

        for (CrashInstance crash : ACTIVE_CRASHES.values()) {
            float t = (now - crash.startTime) / (float) DURATION_MS;
            if (t >= 1.0f) continue;

            Vec3 pos = getPlanePosition(crash.targetPos, t);
            poseStack.pushPose();
            poseStack.translate(pos.x - cameraPos.x, pos.y - cameraPos.y, pos.z - cameraPos.z);
            poseStack.mulPose(Axis.YP.rotationDegrees(45.0f));
            poseStack.mulPose(Axis.XP.rotationDegrees(48.0f));

            // Фюзеляж (тёмно-серый)
            drawBox(poseStack, buffer, -0.35f, -0.35f, -1.8f, 0.35f, 0.35f, 1.8f, 0.25f, 0.28f, 0.30f, 1.0f);
            // Нос самолёта (красный)
            drawBox(poseStack, buffer, -0.25f, -0.25f, 1.8f, 0.25f, 0.25f, 2.3f, 0.85f, 0.15f, 0.15f, 1.0f);
            // Крылья (серые)
            drawBox(poseStack, buffer, -2.6f, -0.08f, -0.4f, 2.6f, 0.08f, 0.5f, 0.45f, 0.48f, 0.52f, 1.0f);
            // Хвостовой стабилизатор
            drawBox(poseStack, buffer, -0.9f, 0.0f, -1.8f, 0.9f, 0.1f, -1.3f, 0.45f, 0.48f, 0.52f, 1.0f);
            // Вертикальный киль (красный)
            drawBox(poseStack, buffer, -0.08f, 0.35f, -1.8f, 0.08f, 1.1f, -1.3f, 0.85f, 0.15f, 0.15f, 1.0f);

            poseStack.popPose();
        }
    }

    private static void drawBox(PoseStack poseStack, VertexConsumer buffer, float minX, float minY, float minZ, float maxX, float maxY, float maxZ, float r, float g, float b, float a) {
        Matrix4f m = poseStack.last().pose();
        buffer.addVertex(m, minX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, minY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, minY, maxZ).setColor(r, g, b, a);

        buffer.addVertex(m, minX, maxY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, maxY, minZ).setColor(r, g, b, a);

        buffer.addVertex(m, minX, minY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, minY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, maxY, maxZ).setColor(r, g, b, a);

        buffer.addVertex(m, maxX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, maxY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, minZ).setColor(r, g, b, a);

        buffer.addVertex(m, minX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, minY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, maxY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, maxY, minZ).setColor(r, g, b, a);

        buffer.addVertex(m, maxX, minY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, maxZ).setColor(r, g, b, a);
    }
}

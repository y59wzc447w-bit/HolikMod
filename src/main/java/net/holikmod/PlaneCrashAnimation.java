package net.holikmod;

import com.mojang.blaze3d.vertex.PoseStack;
import com.mojang.blaze3d.vertex.VertexConsumer;
import com.mojang.math.Axis;
import net.fabricmc.api.ClientModInitializer;
import net.fabricmc.fabric.api.client.event.lifecycle.v1.ClientTickEvents;
import net.fabricmc.fabric.api.client.rendering.v1.WorldRenderEvents;
import net.minecraft.client.Minecraft;
import net.minecraft.client.multiplayer.ClientLevel;
import net.minecraft.client.renderer.RenderType;
import net.minecraft.client.resources.sounds.SimpleSoundInstance;
import net.minecraft.core.particles.ParticleTypes;
import net.minecraft.sounds.SoundEvents;
import net.minecraft.world.entity.Entity;
import net.minecraft.world.entity.LivingEntity;
import net.minecraft.world.phys.Vec3;
import org.joml.Matrix4f;

import java.util.HashMap;
import java.util.Iterator;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.atomic.AtomicReference;

public class PlaneCrashAnimation implements ClientModInitializer {
    private static final Map<Integer, CrashInstance> ACTIVE_CRASHES = new HashMap<>();
    private static final long DURATION_MS = 1200L;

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
        WorldRenderEvents.AFTER_ENTITIES.register(this::renderPlanes);
    }

    private void onClientTick(Minecraft mc) {
        ClientLevel level = mc.level;
        if (level == null || mc.player == null) {
            ACTIVE_CRASHES.clear();
            return;
        }

        // Check for deaths of LivingEntities (excluding the player)
        for (Entity entity : level.entitiesForRendering()) {
            if (entity instanceof LivingEntity living && entity != mc.player) {
                int id = living.getId();
                // If the entity is dead/dying and we haven't recorded this death yet
                if ((living.isDeadOrDying() || living.getHealth() <= 0.0f) && !ACTIVE_CRASHES.containsKey(id)) {
                    ACTIVE_CRASHES.put(id, new CrashInstance(living.position(), System.currentTimeMillis()));
                    // Play sound at the start of the crash
                    mc.getSoundManager().play(SimpleSoundInstance.forUi(SoundEvents.FIREWORK_ROCKET_LAUNCH, 0.5f, 1.5f));
                }
            }
        }

        long now = System.currentTimeMillis();
        Iterator<Map.Entry<Integer, CrashInstance>> it = ACTIVE_CRASHES.entrySet().iterator();
        while (it.hasNext()) {
            Map.Entry<Integer, CrashInstance> entry = it.next();
            CrashInstance crash = entry.getValue();
            float t = (now - crash.startTime) / (float) DURATION_MS;

            if (t < 1.0f) {
                // Plane is flying: add particles and render later in AFTER_ENTITIES
                Vec3 pos = getPlanePosition(crash.targetPos, t);
                level.addParticle(ParticleTypes.CAMPFIRE_COSY_SMOKE, pos.x, pos.y, pos.z, 0.0, 0.02, 0.0);
                level.addParticle(ParticleTypes.FLAME, pos.x, pos.y, pos.z, 0.0, 0.0, 0.0);
            } else {
                if (!crash.exploded) {
                    crash.exploded = true;
                    // Play explosion sound
                    mc.getSoundManager().play(SimpleSoundInstance.forUi(SoundEvents.GENERIC_EXPLODE, 0.8f, 2.0f));
                    // Spawn explosion particles at the target position
                    level.addParticle(ParticleTypes.EXPLOSION_EMITTER, crash.targetPos.x, crash.targetPos.y + 0.5, crash.targetPos.z, 0.0, 0.0, 0.0);
                    for (int i = 0; i < 20; i++) {
                        double vx = (level.random.nextDouble() - 0.5) * 0.4;
                        double vy = level.random.nextDouble() * 0.4;
                        double vz = (level.random.nextDouble() - 0.5) * 0.4;
                        level.addParticle(ParticleTypes.FLAME, crash.targetPos.x, crash.targetPos.y + 0.5, crash.targetPos.z, vx, vy, vz);
                        level.addParticle(ParticleTypes.LARGE_SMOKE, crash.targetPos.x, crash.targetPos.y + 0.5, crash.targetPos.z, vx, vy, vz);
                    }
                    // Remove the crash instance after explosion
                    it.remove();
                } else if (t >= 1.3f) {
                    // Fully cleaned up after some time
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

    private void renderPlanes(PoseStack poseStack, net.minecraft.client.renderer.MultiBufferSource consumers) {
        if (ACTIVE_CRASHES.isEmpty()) return;

        long now = System.currentTimeMillis();
        VertexConsumer buffer = consumers.getBuffer(RenderType.debugFilledBox());

        for (CrashInstance crash : ACTIVE_CRASHES.values()) {
            float t = (now - crash.startTime) / (float) DURATION_MS;
            if (t >= 1.0f) continue; // Plane has already crashed/exploded

            Vec3 pos = getPlanePosition(crash.targetPos, t);
            poseStack.pushPose();
            // Translate to the plane's position relative to camera
            poseStack.translate(pos.x - 0.0, pos.y - 0.0, pos.z - 0.0);
            // Apply some rotation so the plane faces the viewer somewhat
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
        // Низ (bottom)
        buffer.addVertex(m, minX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, minY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, minY, maxZ).setColor(r, g, b, a);
        // Верх (top)
        buffer.addVertex(m, minX, maxY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, maxY, minZ).setColor(r, g, b, a);
        // Перед (front)
        buffer.addVertex(m, minX, minY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, minY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, maxY, maxZ).setColor(r, g, b, a);
        // Зад (back)
        buffer.addVertex(m, maxX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, maxY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, minZ).setColor(r, g, b, a);
        // Лево (left)
        buffer.addVertex(m, minX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, minY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, maxY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, minX, maxY, minZ).setColor(r, g, b, a);
        // Право (right)
        buffer.addVertex(m, maxX, minY, maxZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, minY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, minZ).setColor(r, g, b, a);
        buffer.addVertex(m, maxX, maxY, maxZ).setColor(r, g, b, a);
    }
}
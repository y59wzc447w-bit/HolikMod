package net.holikmod;

import net.fabricmc.api.ClientModInitializer;
import net.minecraft.client.MinecraftClient;
import net.minecraft.client.render.WorldRenderEvents;
import net.minecraft.entity.LivingEntity;
import net.minecraft.particle.ParticleTypes;
import org.joml.Matrix4f;
import org.joml.Quaternionf;

public class PlaneCrashAnimation {
    
    private static final float CRASH_DURATION = 1.0f;
    private static final float ROTATION_SPEED = 3.142f / 2.0f; // 90 degrees
    
    public static void init(ClientModInitializer modInitializer) {
        modInitializer.registerRenderEvent(WorldRenderEvents.AFTER_ENTITIES, event -> {
            MinecraftClient mc = MinecraftClient.getInstance();
            if (mc == null || mc.world == null) return;
            
            for (var entity : event.getEntityBuffer()) {
                if (!(entity instanceof LivingEntity living)) continue;
                if (living.isPlayer() && living.getController().player == mc.player) continue;
                
                checkAndAnimateCrash(living, mc);
            }
        });
    }
    
    private static void checkAndAnimateCrash(LivingEntity entity, MinecraftClient mc) {
        if (entity.isDead() && !entity.isRemoved()) {
            float t = entity.getPlaneCrashTimer();
            if (t >= 1.0f) {
                entity.remove(true, false);
                playExplosionSound(entity);
                spawnCrashParticles(entity, mc.world);
                entity.setPlaneCrashTimer(0.0f);
            } else if (entity.getPlaneCrashTimer() < t - 0.01f) {
                entity.setPlaneCrashTimer(t);
            }
        }
    }
    
    private static void playExplosionSound(LivingEntity entity) {
        var soundManager = mc.player.client.getSoundManager();
        if (soundManager != null && entity.isAlive()) {
            soundManager.play(
                "minecraft:entity.generic_explore", // Using explore as placeholder for generic explode
                0.8f,
                2.0f
            );
        }
    }
    
    private static void spawnCrashParticles(LivingEntity entity, net.minecraft.world.World world) {
        var pos = entity.getPos();
        for (int i = 0; i < 30; i++) {
            float offsetX = (float)(Math.random() * 2 - 1);
            float offsetZ = (float)(Math.random() * 2 - 1);
            world.addParticle(
                ParticleTypes.EXPLOSION_EMITTER,
                pos.x + offsetX,
                pos.y + 0.5f,
                pos.z + offsetZ
            );
        }
        for (int i = 0; i < 20; i++) {
            float offsetX = (float)(Math.random() * 2 - 1);
            float offsetZ = (float)(Math.random() * 2 - 1);
            world.addParticle(
                ParticleTypes.LARGE_SMOKE,
                pos.x + offsetX,
                pos.y + 0.5f,
                pos.z + offsetZ
            );
        }
    }
    
    private static void animateCrash(LivingEntity entity, MinecraftClient mc) {
        float t = entity.getPlaneCrashTimer();
        if (t <= 0.0f) return;
        
        var pos = entity.getPos();
        var originalY = pos.y;
        float newY = originalY - (originalY * t);
        
        entity.setPos(pos.x, newY, pos.z);
        
        Quaternionf rot = new Quaternionf();
        rot.setEuler(new float[]{0.0f, ROTATION_SPEED * t, 0.0f});
        
        Matrix4f matrix = mc.world.getRenderMatrix(entity);
        matrix.perspective(75.0f, (float)(mc.getWindow().getAspectRatio()), 0.1f, 1000.0f);
        matrix.multiply(rot);
    }
}

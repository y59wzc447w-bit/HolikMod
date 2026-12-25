package net.holikmod;

import net.fabricmc.api.ClientModInitializer;
import net.minecraft.client.MinecraftClient;
import net.minecraft.entity.LivingEntity;

public class PlaneCrashEntity {
    
    public static void init(ClientModInitializer modInitializer) {
        modInitializer.registerEntityEvent(LivingEntity.class, event -> {
            if (event.getEntity() instanceof LivingEntity entity && !entity.isPlayer()) {
                checkAndStartCrashAnimation(entity);
            }
        });
    }
    
    private static void checkAndStartCrashAnimation(LivingEntity entity) {
        if (entity.isDead() && entity.getPlaneCrashTimer() < 0.1f) {
            entity.setPlaneCrashTimer(0.0f);
        } else if (entity.getPlaneCrashTimer() < entity.getPlaneCrashTimer() - 0.016f) {
            entity.setPlaneCrashTimer(entity.getPlaneCrashTimer());
        }
    }
}

package net.holikmod;

import net.fabricmc.api.ClientModInitializer;
import net.minecraft.client.Minecraft;
import net.minecraft.entity.Entity;

public class PlaneCrashEntity {
    
    public static void init(ClientModInitializer modInitializer) {
        modInitializer.registerEntityEvent(Entity.class, event -> {
            if (event.getEntity() instanceof Entity entity && !entity.isPlayer()) {
                checkAndStartCrashAnimation(entity);
            }
        });
    }
    
    private static void checkAndStartCrashAnimation(Entity entity) {
        if (entity.isDead() && entity.getPlaneCrashTimer() < 0.1f) {
            entity.setPlaneCrashTimer(0.0f);
        } else if (entity.getPlaneCrashTimer() < entity.getPlaneCrashTimer() - 0.016f) {
            entity.setPlaneCrashTimer(entity.getPlaneCrashTimer());
        }
    }
}

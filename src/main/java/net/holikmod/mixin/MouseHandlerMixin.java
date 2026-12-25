package net.holikmod.mixin;

import net.holikmod.KeystrokesHud;
import net.minecraft.client.MouseHandler;
import net.minecraft.client.input.MouseButtonInfo;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

/**
 * Counts real mouse press events for the on-screen CPS indicator.
 */
@Mixin(MouseHandler.class)
public abstract class MouseHandlerMixin {
    @Inject(method = "onButton", at = @At("HEAD"))
    private void holikmod$onButton(
            long window,
            MouseButtonInfo buttonInfo,
            int action,
            CallbackInfo callbackInfo
    ) {
        KeystrokesHud.onMouseButton(buttonInfo.button(), action);
    }
}

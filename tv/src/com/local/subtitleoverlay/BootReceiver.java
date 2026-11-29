package com.local.subtitleoverlay;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

/** Restarts the overlay after the TV boots or the app is updated, if the user had it switched on. */
public class BootReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        String action = intent.getAction();
        if (!Intent.ACTION_BOOT_COMPLETED.equals(action)
                && !Intent.ACTION_MY_PACKAGE_REPLACED.equals(action)) return;
        if (OverlayService.prefs(context).getBoolean(OverlayService.KEY_ENABLED, false)) {
            OverlayService.start(context);
        }
    }
}

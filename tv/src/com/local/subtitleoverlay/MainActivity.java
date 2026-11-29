package com.local.subtitleoverlay;

import android.app.Activity;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.graphics.Color;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.provider.Settings;
import android.text.InputType;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;

/** Settings screen: PC address, start/stop. The overlay itself lives in OverlayService. */
public class MainActivity extends Activity {

    private EditText hostInput;
    private TextView statusView;

    private final StatusReceiver statusReceiver = new StatusReceiver(this);

    // Static on purpose: javac emits a nameless MethodParameters entry for the implicit
    // outer-instance parameter of non-static inner classes, which crashes d8 34.0.0.
    static final class StatusReceiver extends BroadcastReceiver {
        private final MainActivity activity;
        StatusReceiver(MainActivity activity) { this.activity = activity; }
        @Override public void onReceive(Context c, Intent i) { activity.refreshStatus(); }
    }

    /** Extra the PC app sends over adb ("am start ... --es host 192.168.1.3:8787"). */
    static final String EXTRA_HOST = "host";

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);

        // Set up from the PC: save its address, start the subtitles and step aside so the TV shows HDMI again.
        String fromPc = getIntent() != null ? getIntent().getStringExtra(EXTRA_HOST) : null;
        if (fromPc != null && !fromPc.trim().isEmpty()) {
            OverlayService.prefs(this).edit()
                    .putString(OverlayService.KEY_HOST, fromPc.trim())
                    .putBoolean(OverlayService.KEY_ENABLED, true)
                    .apply();
            if (Build.VERSION.SDK_INT < 23 || Settings.canDrawOverlays(this)) {
                stopService(new Intent(this, OverlayService.class));   // reconnect to the new address
                OverlayService.start(this);
                finish();
                return;
            }
        }

        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.VERTICAL);
        layout.setGravity(Gravity.CENTER);
        layout.setBackgroundColor(Color.parseColor("#0f172a"));
        int pad = dp(48);
        layout.setPadding(pad, pad, pad, pad);

        TextView title = text("PS5 Subtitle", 28);
        layout.addView(title);

        TextView hint = text("Địa chỉ máy tính chạy PS5 Sub Translator (IP:cổng)", 16);
        hint.setTextColor(Color.parseColor("#94a3b8"));
        hint.setPadding(0, dp(24), 0, dp(8));
        layout.addView(hint);

        hostInput = new EditText(this);
        hostInput.setSingleLine(true);
        hostInput.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        hostInput.setTextColor(Color.WHITE);
        hostInput.setTextSize(TypedValue.COMPLEX_UNIT_SP, 22);
        hostInput.setGravity(Gravity.CENTER);
        hostInput.setText(OverlayService.prefs(this).getString(OverlayService.KEY_HOST, OverlayService.DEFAULT_HOST));
        layout.addView(hostInput, new LinearLayout.LayoutParams(dp(420), ViewGroup.LayoutParams.WRAP_CONTENT));

        LinearLayout buttons = new LinearLayout(this);
        buttons.setOrientation(LinearLayout.HORIZONTAL);
        buttons.setGravity(Gravity.CENTER);
        buttons.setPadding(0, dp(20), 0, dp(20));

        Button start = new Button(this);
        start.setText("Bật phụ đề");
        start.setOnClickListener(v -> startOverlay());
        buttons.addView(start);

        Button stop = new Button(this);
        stop.setText("Tắt");
        stop.setOnClickListener(v -> {
            OverlayService.prefs(this).edit().putBoolean(OverlayService.KEY_ENABLED, false).apply();
            stopService(new Intent(this, OverlayService.class));
            refreshStatus();
        });
        buttons.addView(stop);
        layout.addView(buttons);

        statusView = text("", 16);
        statusView.setTextColor(Color.parseColor("#fbbf24"));
        layout.addView(statusView);

        TextView help = text("Sau khi bật: bấm Input trên remote, chọn cổng HDMI của PS5.\n"
                + "Phụ đề sẽ nổi trên hình game. App tự chạy lại khi bật TV.\n"
                + "Cỡ chữ, màu chữ, nền, độ cao và màu tên nhân vật chỉnh trong khung Phụ đề trên TV của app PC.", 15);
        help.setTextColor(Color.parseColor("#94a3b8"));
        help.setPadding(0, dp(24), 0, 0);
        layout.addView(help);

        setContentView(layout);
        start.requestFocus();
    }

    @Override
    protected void onResume() {
        super.onResume();
        IntentFilter f = new IntentFilter(OverlayService.ACTION_STATUS);
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(statusReceiver, f, Context.RECEIVER_NOT_EXPORTED);
        else registerReceiver(statusReceiver, f);
        refreshStatus();
    }

    @Override
    protected void onPause() {
        unregisterReceiver(statusReceiver);
        super.onPause();
    }

    private void startOverlay() {
        String host = hostInput.getText().toString().trim();
        if (host.isEmpty()) host = OverlayService.DEFAULT_HOST;
        OverlayService.prefs(this).edit()
                .putString(OverlayService.KEY_HOST, host)
                .putBoolean(OverlayService.KEY_ENABLED, true)
                .apply();

        if (Build.VERSION.SDK_INT >= 23 && !Settings.canDrawOverlays(this)) {
            statusView.setText("Cần cấp quyền \"Hiển thị trên ứng dụng khác\" cho app này.");
            try {
                startActivity(new Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION,
                        Uri.parse("package:" + getPackageName())));
            } catch (RuntimeException e) {
                statusView.setText("TV không mở được trang cấp quyền. Cấp quyền qua ADB:\n"
                        + "appops set " + getPackageName() + " SYSTEM_ALERT_WINDOW allow");
            }
            return;
        }
        // Restart so a changed address takes effect immediately.
        stopService(new Intent(this, OverlayService.class));
        OverlayService.start(this);
        statusView.setText("Đang bật…");
    }

    void refreshStatus() {
        statusView.setText("Trạng thái: " + OverlayService.lastStatus);
    }

    private TextView text(String s, int sp) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextColor(Color.WHITE);
        t.setTextSize(TypedValue.COMPLEX_UNIT_SP, sp);
        t.setGravity(Gravity.CENTER);
        return t;
    }

    private int dp(float v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }
}

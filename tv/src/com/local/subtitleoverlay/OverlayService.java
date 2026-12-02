package com.local.subtitleoverlay;

import android.app.Dialog;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.graphics.PixelFormat;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.provider.Settings;
import android.text.SpannableStringBuilder;
import android.text.Spanned;
import android.text.style.ForegroundColorSpan;
import android.text.style.StyleSpan;
import android.util.DisplayMetrics;
import android.util.TypedValue;
import android.view.ContextThemeWrapper;
import android.view.Gravity;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.graphics.Canvas;
import android.graphics.PorterDuff;
import android.view.View;
import android.view.Window;
import android.view.WindowManager;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;

import org.json.JSONArray;
import org.json.JSONObject;

/** Foreground service that keeps a WebSocket to the PC translator and draws subtitles over any input (HDMI). */
public class OverlayService extends Service {

    static final String PREFS = "overlay";
    static final String KEY_HOST = "host";
    static final String KEY_ENABLED = "enabled";
    static final String DEFAULT_HOST = "192.168.1.3:8787";
    static final String ACTION_STATUS = "com.local.subtitleoverlay.STATUS";
    static volatile String lastStatus = "Chưa chạy";

    // Appearance, chosen in the PC app and sent in its "style" message; kept here so the TV draws the same way
    // before the PC connects.
    static final String KEY_SCALE = "scalePercent";       // text size, % of the PC's fontSize
    static final String KEY_BG = "bgPercent";             // background darkness, %
    static final String KEY_POS = "posPercent";           // vertical centre, % of screen height
    static final String KEY_TEXT_COLOR = "textColor";     // "#RRGGBB"
    static final String KEY_WEIGHT_VALUE = "weightValue"; // 100 (thin) .. 700 (bold)
    static final String KEY_SPEAKER_COLOR = "speakerColor"; // "text" or "#RRGGBB"
    static final String KEY_FONT = "font";             // Android family ("serif"...) or "asset:<file>"
    static final String DEFAULT_FONT = "sans-serif";
    static final String KEY_EDGE = "edge";                // "outline", "outline-bold", "shadow" or "none"
    static final String KEY_SHARP = "sharp";              // 1: draw the subtitle at the panel's full resolution
    static final String DEFAULT_EDGE = "outline";
    static final String KEY_TRANSITION = "transition";    // line changes: "rollup", "fade" or "none"
    static final String TRANSITION_ROLLUP = "rollup";   // "slide" from 1.1 counts as roll-up too
    static final String TRANSITION_DEFAULT = "fade";
    static final String KEY_BOX_COLOR = "boxColor";       // screen translation boxes: "menu" (game's colours) or "dark"
    static final String BOX_COLOR_MENU = "menu";
    private static final float OUTLINE_SHARE = 0.10f;      // outline width, share of the text size
    private static final float BOLD_OUTLINE_SHARE = 0.17f;
    private static final String ASSET_FONT_PREFIX = "asset:";
    static final int DEFAULT_SCALE = 80;
    static final int DEFAULT_BG = 0;
    static final int DEFAULT_POS = 86;
    static final String DEFAULT_TEXT_COLOR = "#FFFFFF";
    static final int DEFAULT_WEIGHT_VALUE = 700;
    static final String SPEAKER_COLOR_TEXT = "text";
    static final String DEFAULT_SPEAKER_COLOR = "#FBBF24";
    private static final java.util.regex.Pattern SPEAKER_LABEL =
            java.util.regex.Pattern.compile("(?m)^([^:\\n]{1,30}):(?=\\s)");   // "Sebastian:" at a line start

    private static final String CHANNEL_ID = "overlay";
    private static final String[] SPEAKER_COLORS = {
            "#fbbf24", "#60a5fa", "#f472b6", "#34d399", "#a78bfa", "#fb923c", "#22d3ee", "#a3e635"};

    final Handler main = new Handler(Looper.getMainLooper());
    private WindowManager windowManager;
    private FrameLayout root;
    private LinearLayout card;
    private OutlineTextView speakerView;
    private OutlineTextView viView;
    private OutlineTextView enView;

    // Sharp mode: the TV draws apps at 1920x1080 and scales them up to the 3840x2160 panel, so overlay text is softer
    // than the game's own 4K subtitle. A SurfaceView with a full-resolution buffer is composed 1:1 to the panel; the
    // card is laid out as usual (but transparent) and drawn into that buffer at the panel's scale.
    private SurfaceView sharpView;
    private volatile boolean isSharpReady;
    private float sharpScale = 1f;
    private int cardLeft, cardTop;
    private final android.graphics.Rect lastSharpRect = new android.graphics.Rect();   // drawn area, panel pixels
    private TextView statusView;
    private FrameLayout boxLayer;

    // Cover over the game's own (English) subtitle, sent by the PC with each line: {mode, x, y, w, h} as fractions
    // of the screen. "blur" = frosted glass (real blur only where the TV supports cross-window blur), "solid" = dark.
    private static final int COVER_ALPHA_BLUR = 150;      // tint over a real blur
    private static final int COVER_ALPHA_NO_BLUR = 205;   // "blur" on a TV that cannot blur: darker so English hides
    private static final int COVER_ALPHA_SOLID = 240;
    private static final int BLUR_RADIUS_DP = 24;
    private static final int PLACE_GAP_DP = 4;
    // Screen translation boxes (menus, letters, item texts).
    private static final String BOX_TEXT_COLOR = "#F3EEE4";
    private static final int BOX_ALPHA = 228;
    private static final int BOX_MENU_ALPHA = 250;        // over the game's own colour: hides the English fully
    private static final double BOX_TEXT_MAX_SHARE = 1.15;  // largest Vietnamese size, share of the game's row height
    private static final double BOX_TEXT_MIN_SHARE = 0.55;  // smallest, when a long translation must fit the box
    private static final double CENTERED_TOLERANCE = 0.03;  // a block this close to the screen centre is centred
    private static final String BOX_KIND_PANEL = "panel";   // item description: paragraphs over a whole panel
    private static final String BOX_KIND_HINT = "hint";     // button hint along the bottom edge
    private static final double BOX_PANEL_MAX_SHARE = 1.0;  // a panel's text: the game's size...
    private static final double BOX_PANEL_MIN_SHARE = 0.7;  // ...and never much smaller, it has room to grow down
    private static final double BOX_HINT_MIN_SHARE = 0.4;   // a hint shrinks further to stay on one line
    private JSONObject cover;
    private View coverView;
    private Dialog blurDialog;   // its own window: only a Window can blur just the area behind its bounds
    private boolean blurWarned;
    private boolean blurVisible;   // Dialog.isShowing() stays true after hide()

    private volatile boolean running;
    private Thread worker;
    private MiniWebSocket socket;
    volatile long lastSeq;

    // Style pushed by the PC ("type":"style"): only the text size base and English line are used.
    private float fontSize = 26f;
    private boolean showEnglish = false;
    // "Size after the game's text": the game's subtitle row height (fraction of the screen) measured by the PC's OCR.
    private static final float DEFAULT_CAPITAL_SHARE = 0.7f;   // capital height / font size of a typical font
    private volatile boolean matchGameSize;
    private volatile double gameRowHeight;

    private boolean hasLiveSubtitle;

    // Line changes, after subtitle practice (Netflix timing guide, Ofcom, Google's live-caption stability study):
    // the eye stays on one spot and text never moves while it is read. "fade" (default): the next line replaces the
    // shown one in place, a short cross-fade (out faster than in), no motion. "rollup": the same, and the line being
    // read moves up into a smaller, dimmer "previous line" once the next line comes (a cleared line only dims where it
    // is). A line the game clears is held CHAIN_MS first: dialogue has short gaps, and a gap shorter than that is
    // closed ("chaining") instead of blinking empty. Text that grows (streamed, or a next speaker added) keeps its top
    // edge, so the words already read stay where they are; only the new part fades in.
    private static final int T_NONE = 0, T_IN = 1, T_SLIDE = 2, T_REFINE = 3, T_OUT = 4, T_GROW = 5;
    // A swap barely overlaps: the old line is mostly gone (out 100 ms) before the new one shows (in 160 ms from 60 ms),
    // so two lines are never seen at once in different places.
    private static final long IN_MS = 160, IN_DELAY_MS = 60, SWAP_OUT_MS = 100, REFINE_MS = 220, OUT_MS = 200,
            ROLL_MS = 320, GROW_MS = 150;
    private static final long CHAIN_MS = 700;        // a cleared line waits this long for the next one
    // Sharp mode hands the line between two layers that reach the screen on their own: the 4K SurfaceView and the
    // overlay window's GPU views. Clearing one in the same instant the other is drawn showed an empty frame or the old
    // line again (a blink, like two lines swapping). Both layers now hold the same picture this long at each hand-over,
    // and the animations wait for it.
    private static final long LAYER_SWAP_MS = 50;
    private long sharpHoldUntil;                     // uptime ms: until then the sharp layer keeps the line it shows
    private long lag;                                // start delay of the running line change's animations
    private final Runnable redrawSharpLater = this::redrawSharp;
    private static final int RISE_DP = 10;           // in roll-up, the line before the previous one rises as it leaves
    private final Runnable chainedClear = this::clearLine;
    private boolean keepTop;                         // the shown line grows: its top edge stays put
    private boolean leavingIsGrow;                   // leavingView holds the line under a growing card
    private static final int PREV_GAP_DP = 4;        // between the previous line and the current one
    private static final float PREV_SCALE = 0.72f;   // the previous line's size...
    private static final float PREV_ALPHA = 0.5f;    // ...and opacity
    private boolean animating;   // a line change is running: the GPU draws the card, the sharp layer stays clear
    private static final long PREV_HOLD_MS = 4000;   // a cleared line stays as the previous line this long
    private final Runnable dropHeldPrevious = () -> dropPrevious(scaled(OUT_MS));
    private android.widget.ImageView prevView;    // the previous line, small and dim above the current one
    private android.widget.ImageView leavingView; // a line on its way out (fading)
    private boolean hasPrev;
    private int prevTop, prevHeight;              // where the previous line's picture sits before its transform
    private android.graphics.Bitmap ghost;
    private int ghostLeft, ghostTop;
    private int pendingTransition = T_NONE;
    private long shownLine;
    private String shownVi = "";

    // Held in a field: SharedPreferences only keeps weak references to listeners.
    private final SharedPreferences.OnSharedPreferenceChangeListener prefListener = (p, key) -> {
        if (KEY_SCALE.equals(key) || KEY_BG.equals(key) || KEY_POS.equals(key) || KEY_TEXT_COLOR.equals(key)
                || KEY_WEIGHT_VALUE.equals(key) || KEY_SPEAKER_COLOR.equals(key) || KEY_FONT.equals(key)
                || KEY_EDGE.equals(key) || KEY_SHARP.equals(key)) {
            main.post(() -> {
                applyStyle();
                showPreview();
            });
        }
    };

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    @Override
    public void onCreate() {
        super.onCreate();
        startAsForeground();
        windowManager = (WindowManager) getSystemService(WINDOW_SERVICE);
        buildOverlay();
        prefs(this).registerOnSharedPreferenceChangeListener(prefListener);
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (!running) {
            running = true;
            worker = new Thread(this::connectLoop, "subtitle-ws");
            worker.start();
        }
        return START_STICKY;
    }

    @Override
    public void onDestroy() {
        running = false;
        prefs(this).unregisterOnSharedPreferenceChangeListener(prefListener);
        MiniWebSocket s = socket;
        if (s != null) s.close();
        if (worker != null) worker.interrupt();
        if (root != null && root.isAttachedToWindow()) {
            try { windowManager.removeView(root); } catch (RuntimeException ignored) { }
        }
        if (blurDialog != null) {
            try { blurDialog.dismiss(); } catch (RuntimeException ignored) { }
        }
        setStatus("Đã tắt");
        super.onDestroy();
    }

    // ---------------------------------------------------------------- networking

    private void connectLoop() {
        long backoff = 1000;
        while (running) {
            String hostPort = getSharedPreferences(PREFS, MODE_PRIVATE).getString(KEY_HOST, DEFAULT_HOST);
            String host = hostPort;
            int port = 8787;
            int colon = hostPort.lastIndexOf(':');
            if (colon > 0) {
                host = hostPort.substring(0, colon);
                try { port = Integer.parseInt(hostPort.substring(colon + 1).trim()); } catch (NumberFormatException ignored) { }
            }
            setStatus("Đang kết nối " + host + ":" + port + " …");
            MiniWebSocket ws = new MiniWebSocket();
            socket = ws;
            final String target = host + ":" + port;
            try {
                ws.run(host.trim(), port, "/ws/subtitles?mode=transparent", new FeedListener(this, target));
                backoff = 1000;
            } catch (Exception e) {
                setStatus("Mất kết nối " + target + ": " + e.getMessage());
            }
            if (!running) break;
            main.post(this::clearSubtitle);
            try { Thread.sleep(backoff); } catch (InterruptedException ie) { break; }
            backoff = Math.min(backoff * 2, 10000);
        }
    }

    // Static on purpose (see MainActivity.StatusReceiver): non-static inner classes crash d8 34.0.0.
    static final class FeedListener implements MiniWebSocket.Listener {
        private final OverlayService service;
        private final String target;

        FeedListener(OverlayService service, String target) {
            this.service = service;
            this.target = target;
        }

        @Override public void onOpen() {
            // A restarted PC app may start its sequence numbers again from 1.
            service.lastSeq = 0;
            service.setStatus("Đã kết nối máy tính " + target);
            service.main.post(() -> service.flashStatus("✓ Đã kết nối máy tính (" + target + ")"));
        }

        @Override public void onText(String text) {
            service.handleMessage(text);
        }
    }

    void handleMessage(String text) {
        final JSONObject msg;
        try {
            msg = new JSONObject(text);
        } catch (Exception e) {
            return;
        }
        String type = msg.optString("type", "");
        if ("style".equals(type)) {
            fontSize = (float) msg.optDouble("fontSize", fontSize);
            showEnglish = msg.optBoolean("showEnglish", showEnglish);
            boolean wasMatching = matchGameSize;
            matchGameSize = msg.optBoolean("matchGame", false);
            gameRowHeight = msg.optDouble("gameRow", 0);
            if (wasMatching != matchGameSize) main.post(this::showPreview);   // show the new size at once
            if (msg.has("scale")) saveStyle(msg);   // changed values redraw and show a sample (prefListener)
            main.post(this::applyStyle);
            return;
        }
        if ("clear".equals(type)) {
            main.post(this::clearSubtitle);
            return;
        }
        if ("place".equals(type)) {
            // The game's subtitle moved or grew while ours is shown: follow it so neither covers the other.
            final JSONObject moved = msg.optJSONObject("cover");
            main.post(() -> {
                if (!hasLiveSubtitle || moved == null || cover == null) return;
                boolean hadPanel = hasCoverPanel();
                cover = moved;
                if (hadPanel != hasCoverPanel()) applyStyle();
                else positionCard();
            });
            return;
        }
        long seq = msg.optLong("seq", 0);
        if (seq > 0 && seq < lastSeq) return;
        if (seq > 0) lastSeq = seq;
        if ("subtitle".equals(type)) {
            main.post(() -> showSubtitle(msg));
        }
    }

    // ---------------------------------------------------------------- overlay UI

    private void buildOverlay() {
        root = new FrameLayout(this);

        boxLayer = new FrameLayout(this);
        root.addView(boxLayer, new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT));

        coverView = new View(this);
        coverView.setVisibility(View.GONE);
        root.addView(coverView, new FrameLayout.LayoutParams(1, 1, Gravity.TOP | Gravity.START));

        card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setGravity(Gravity.CENTER_HORIZONTAL);
        int padH = dp(28), padV = dp(12);
        card.setPadding(padH, padV, padH, padV);

        speakerView = makeText(Typeface.BOLD);
        viView = makeText(Typeface.BOLD);
        enView = makeText(Typeface.NORMAL);
        enView.setTextColor(Color.parseColor("#cbd5e1"));
        speakerView.setVisibility(View.GONE);
        enView.setVisibility(View.GONE);
        card.addView(speakerView);
        card.addView(viView);
        card.addView(enView);
        card.setVisibility(View.GONE);

        FrameLayout.LayoutParams cardLp = new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT,
                Gravity.CENTER_HORIZONTAL | Gravity.TOP);
        root.addView(card, cardLp);
        // Pictures of earlier lines for the line changes (GPU views): the previous line kept above the current one, and
        // a line fading out.
        prevView = makeLineView();
        leavingView = makeLineView();
        createSharpLayer();
        // Text, size or position changed: draw the card again into the sharp layer once it is laid out.
        root.getViewTreeObserver().addOnGlobalLayoutListener(this::redrawSharp);

        statusView = makeText(Typeface.NORMAL);
        statusView.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14);
        GradientDrawable statusBg = new GradientDrawable();
        statusBg.setColor(Color.argb(200, 15, 23, 42));
        statusBg.setCornerRadius(dp(8));
        statusView.setBackground(statusBg);
        statusView.setPadding(dp(14), dp(8), dp(14), dp(8));
        statusView.setVisibility(View.GONE);
        FrameLayout.LayoutParams statusLp = new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT,
                Gravity.TOP | Gravity.END);
        statusLp.setMargins(0, dp(24), dp(24), 0);
        root.addView(statusView, statusLp);

        applyStyle();

        if (Build.VERSION.SDK_INT >= 23 && !Settings.canDrawOverlays(this)) {
            setStatus("Thiếu quyền \"Hiển thị trên ứng dụng khác\"");
            return;
        }
        int type = Build.VERSION.SDK_INT >= 26
                ? WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY
                : WindowManager.LayoutParams.TYPE_PHONE;
        WindowManager.LayoutParams lp = new WindowManager.LayoutParams(
                WindowManager.LayoutParams.MATCH_PARENT,
                WindowManager.LayoutParams.MATCH_PARENT,
                type,
                WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                        | WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE
                        | WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN
                        | WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
                PixelFormat.TRANSLUCENT);
        lp.gravity = Gravity.TOP | Gravity.START;
        createBlurWindow(type);   // first, so the subtitle window added next stays above it
        try {
            windowManager.addView(root, lp);
        } catch (RuntimeException e) {
            setStatus("Không tạo được lớp phủ: " + e.getMessage());
        }
    }

    /**
     * A small window that blurs what is behind its bounds (Android 12+, when the TV enables cross-window blur). It is
     * shown once and then only hidden / moved, so it keeps its place below the subtitle window.
     */
    private void createBlurWindow(int type) {
        if (Build.VERSION.SDK_INT < 31) return;
        try {
            Dialog d = new Dialog(new ContextThemeWrapper(this, android.R.style.Theme_DeviceDefault),
                    android.R.style.Theme_Translucent_NoTitleBar);
            d.setContentView(new View(this));
            Window w = d.getWindow();
            if (w == null) return;
            w.setType(type);
            w.addFlags(WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                    | WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE
                    | WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS);
            w.clearFlags(WindowManager.LayoutParams.FLAG_DIM_BEHIND);
            WindowManager.LayoutParams a = w.getAttributes();
            a.gravity = Gravity.TOP | Gravity.START;
            a.width = 1;
            a.height = 1;
            w.setAttributes(a);
            d.show();
            d.hide();
            blurDialog = d;
        } catch (RuntimeException e) {
            blurDialog = null;
        }
    }

    private boolean canBlur() {
        return blurDialog != null && Build.VERSION.SDK_INT >= 31 && windowManager.isCrossWindowBlurEnabled();
    }

    /** Draws the cover over the English subtitle and the Vietnamese card (cardTop/Width/Height in pixels). */
    /** True when the PC asked for a panel over the game's subtitle ("blur" / "solid"), not just a place beside it. */
    private boolean hasCoverPanel() {
        if (cover == null) return false;
        String mode = cover.optString("mode", "");
        return "blur".equals(mode) || "solid".equals(mode);
    }

    private void updateCover(int cardTop, int cardWidth, int cardHeight) {
        if (!hasCoverPanel() || card.getVisibility() != View.VISIBLE) {
            hideCover();
            return;
        }
        DisplayMetrics dm = getResources().getDisplayMetrics();
        int sw = dm.widthPixels, sh = dm.heightPixels;
        int left = Math.round((float) cover.optDouble("x", 0) * sw);
        int top = Math.round((float) cover.optDouble("y", 0) * sh);
        int right = left + Math.round((float) cover.optDouble("w", 0) * sw);
        int bottom = top + Math.round((float) cover.optDouble("h", 0) * sh);
        int cardLeft = (sw - cardWidth) / 2;
        int pad = dp(6);
        left = Math.max(0, Math.min(left, cardLeft - pad));
        right = Math.min(sw, Math.max(right, cardLeft + cardWidth + pad));
        top = Math.max(0, Math.min(top, cardTop - pad));
        bottom = Math.min(sh, Math.max(bottom, cardTop + cardHeight + pad));

        String mode = cover.optString("mode", "");
        boolean blur = "blur".equals(mode) && canBlur();
        if ("blur".equals(mode) && !blur && !blurWarned) {
            blurWarned = true;
            flashStatus("TV này không làm mờ được hình – dùng nền tối thay thế");
        }
        int alpha = "solid".equals(mode) ? COVER_ALPHA_SOLID : blur ? COVER_ALPHA_BLUR : COVER_ALPHA_NO_BLUR;
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(Color.argb(alpha, 10, 12, 18));
        bg.setCornerRadius(dp(14));

        if (blur && Build.VERSION.SDK_INT >= 31) {
            coverView.setVisibility(View.GONE);
            Window w = blurDialog.getWindow();
            w.setBackgroundDrawable(bg);
            w.setBackgroundBlurRadius(dp(BLUR_RADIUS_DP));
            WindowManager.LayoutParams a = w.getAttributes();
            a.x = left;
            a.y = top;
            a.width = right - left;
            a.height = bottom - top;
            w.setAttributes(a);
            if (!blurVisible) { blurDialog.show(); blurVisible = true; }
        } else {
            if (blurDialog != null && blurVisible) { blurDialog.hide(); blurVisible = false; }
            coverView.setBackground(bg);
            FrameLayout.LayoutParams lp = (FrameLayout.LayoutParams) coverView.getLayoutParams();
            lp.leftMargin = left;
            lp.topMargin = top;
            lp.width = right - left;
            lp.height = bottom - top;
            coverView.setLayoutParams(lp);
            coverView.setVisibility(View.VISIBLE);
        }
    }

    private void applyEdge(OutlineTextView view) {
        String edge = prefs(this).getString(KEY_EDGE, DEFAULT_EDGE);
        float size = view.getTextSize();
        if ("outline".equals(edge)) view.setEdge(OutlineTextView.EDGE_OUTLINE, size * OUTLINE_SHARE, 0, 0);
        else if ("outline-bold".equals(edge)) view.setEdge(OutlineTextView.EDGE_OUTLINE, size * BOLD_OUTLINE_SHARE, 0, 0);
        else if ("none".equals(edge)) view.setEdge(OutlineTextView.EDGE_NONE, 0, 0, 0);
        else view.setEdge(OutlineTextView.EDGE_SHADOW, 0, dp(3), dp(1));
    }

    /** A full-resolution SurfaceView over everything; only used when the panel is larger than the app's canvas. */
    private void createSharpLayer() {
        if (Build.VERSION.SDK_INT < 23) return;
        DisplayMetrics dm = getResources().getDisplayMetrics();
        android.view.Display.Mode mode = windowManager.getDefaultDisplay().getMode();
        sharpScale = (float) mode.getPhysicalWidth() / dm.widthPixels;
        if (sharpScale <= 1.01f) return;   // the app already draws at the panel's resolution
        sharpView = new SurfaceView(this);
        sharpView.setZOrderOnTop(true);
        SurfaceHolder holder = sharpView.getHolder();
        holder.setFormat(PixelFormat.TRANSLUCENT);
        holder.setFixedSize(mode.getPhysicalWidth(), mode.getPhysicalHeight());
        holder.addCallback(new SharpCallback(this));
        root.addView(sharpView, new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT));
    }

    // Static on purpose (see FeedListener): non-static inner classes crash d8 34.0.0.
    static final class SharpCallback implements SurfaceHolder.Callback {
        private final OverlayService service;
        SharpCallback(OverlayService service) { this.service = service; }
        @Override public void surfaceCreated(SurfaceHolder holder) { service.isSharpReady = true; service.redrawSharp(); }
        @Override public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) { service.redrawSharp(); }
        @Override public void surfaceDestroyed(SurfaceHolder holder) { service.isSharpReady = false; }
    }

    private boolean isSharp() {
        return sharpView != null && prefs(this).getInt(KEY_SHARP, 1) == 1;
    }

    /**
     * Draws the card into the sharp layer at the panel's scale (or clears it when nothing is shown). A software canvas:
     * the card belongs to the overlay window's hardware renderer and draws nothing into another window's hardware
     * canvas. Only the area of the previous and the new card is redrawn, so a 4K frame stays cheap.
     */
    void redrawSharp() {
        if (sharpView == null || !isSharpReady) return;
        // While a line change runs the GPU draws the card (see applyTransition): the sharp layer leaves it out.
        boolean show = isSharp() && !animating && card != null && card.getVisibility() == View.VISIBLE
                && card.getWidth() > 0;
        boolean showBoxes = isSharp() && boxLayer != null && boxLayer.getChildCount() > 0;
        android.graphics.Rect now = show
                ? new android.graphics.Rect(
                        (int) Math.floor(cardLeft * sharpScale), (int) Math.floor(cardTop * sharpScale),
                        (int) Math.ceil((cardLeft + card.getWidth()) * sharpScale),
                        (int) Math.ceil((cardTop + card.getHeight()) * sharpScale))
                : new android.graphics.Rect();
        if (showBoxes) {
            // Screen translation boxes can be anywhere: redraw the whole layer.
            now.union(0, 0, Math.round(root.getWidth() * sharpScale), Math.round(root.getHeight() * sharpScale));
        }
        long untilHandOver = sharpHoldUntil - android.os.SystemClock.uptimeMillis();
        if (!show && !showBoxes && untilHandOver > 0 && !lastSharpRect.isEmpty()) {
            // The GPU picture of this line is not on screen yet: keep the sharp one until it is.
            main.removeCallbacks(redrawSharpLater);
            main.postDelayed(redrawSharpLater, untilHandOver);
            return;
        }
        android.graphics.Rect dirty = new android.graphics.Rect(now);
        dirty.union(lastSharpRect);
        if (dirty.isEmpty()) return;
        SurfaceHolder holder = sharpView.getHolder();
        Canvas canvas;
        try {
            canvas = holder.lockCanvas(dirty);
        } catch (RuntimeException e) {
            canvas = null;
        }
        if (canvas == null) {
            sharpFailed();
            return;
        }
        try {
            canvas.drawColor(Color.TRANSPARENT, PorterDuff.Mode.CLEAR);
            if (showBoxes) {
                canvas.save();
                canvas.scale(sharpScale, sharpScale);
                boxLayer.draw(canvas);
                canvas.restore();
            }
            if (show) {
                canvas.save();
                canvas.scale(sharpScale, sharpScale);
                canvas.translate(cardLeft, cardTop);
                card.draw(canvas);
                canvas.restore();
            }
            lastSharpRect.set(now);
        } catch (RuntimeException e) {
            sharpFailed();
        } finally {
            holder.unlockCanvasAndPost(canvas);
        }
    }

    /** The sharp layer cannot draw on this TV: show the card the normal way again. */
    private void sharpFailed() {
        sharpView.setVisibility(View.GONE);
        sharpView = null;
        if (card != null) card.setAlpha(1f);
        if (boxLayer != null) boxLayer.setAlpha(1f);
        flashStatus("Không vẽ được chữ 4K trên TV này – dùng kiểu thường");
    }
    private void hideCover() {
        if (coverView != null) coverView.setVisibility(View.GONE);
        if (blurDialog != null && blurVisible) { blurDialog.hide(); blurVisible = false; }
    }

    private OutlineTextView makeText(int style) {
        OutlineTextView t = new OutlineTextView(this);
        t.setTextColor(Color.WHITE);
        t.setTypeface(Typeface.DEFAULT, style);
        t.setGravity(Gravity.CENTER);
        t.setShadowLayer(dp(2), 0, dp(1), Color.BLACK);
        t.setIncludeFontPadding(false);
        t.setLineSpacing(0, 1.1f);
        return t;
    }

    /** Height of a capital letter of the chosen font, as a share of its font size (about 0.6 - 0.75). */
    private float capitalShare() {
        android.graphics.Paint paint = new android.graphics.Paint();
        paint.setTypeface(subtitleTypeface());
        paint.setTextSize(100f);
        android.graphics.Rect bounds = new android.graphics.Rect();
        paint.getTextBounds("H", 0, 1, bounds);
        float share = bounds.height() / 100f;
        return share >= 0.5f && share <= 0.9f ? share : DEFAULT_CAPITAL_SHARE;
    }

    /** Text size in sp: a percent of the base size, or of the game's own text size when the PC asks to match it. */
    private float effectiveFontSize() {
        float percent = prefs(this).getInt(KEY_SCALE, DEFAULT_SCALE) / 100f;
        if (matchGameSize && gameRowHeight > 0) {
            // The PC's OCR row is about the game's capital-letter height: size the chosen font so its capitals are
            // just as tall (each font has its own capital share of the font size).
            DisplayMetrics dm = getResources().getDisplayMetrics();
            float px = (float) (gameRowHeight * dm.heightPixels / capitalShare()) * percent;
            return px / dm.scaledDensity;
        }
        return fontSize * percent;
    }

    private float effectiveBgOpacity() {
        int bg = prefs(this).getInt(KEY_BG, DEFAULT_BG);
        return (bg < 0 ? DEFAULT_BG : bg) / 100f;   // -1 ("follow the PC") was saved by older versions
    }

    private float effectiveAnchorY() {
        int pos = prefs(this).getInt(KEY_POS, DEFAULT_POS);
        return (pos < 0 ? DEFAULT_POS : pos) / 100f;
    }

    /** Stores the appearance sent by the PC; only changed values are written, so a reconnect shows no sample. */
    private void saveStyle(JSONObject msg) {
        SharedPreferences p = prefs(this);
        SharedPreferences.Editor e = p.edit();
        boolean changed = false;
        changed |= putInt(p, e, KEY_SCALE, msg.optInt("scale", DEFAULT_SCALE));
        changed |= putInt(p, e, KEY_BG, msg.optInt("background", DEFAULT_BG));
        changed |= putInt(p, e, KEY_POS, msg.optInt("position", DEFAULT_POS));
        changed |= putInt(p, e, KEY_WEIGHT_VALUE, msg.optInt("weight", DEFAULT_WEIGHT_VALUE));
        changed |= putString(p, e, KEY_TEXT_COLOR, msg.optString("textColor", DEFAULT_TEXT_COLOR));
        changed |= putString(p, e, KEY_SPEAKER_COLOR, msg.optString("speakerColor", DEFAULT_SPEAKER_COLOR));
        changed |= putString(p, e, KEY_FONT, msg.optString("font", DEFAULT_FONT));
        changed |= putString(p, e, KEY_EDGE, msg.optString("edge", DEFAULT_EDGE));
        changed |= putInt(p, e, KEY_SHARP, msg.optBoolean("sharp", true) ? 1 : 0);
        changed |= putString(p, e, KEY_BOX_COLOR, msg.optString("boxColor", BOX_COLOR_MENU));
        changed |= putString(p, e, KEY_TRANSITION, msg.optString("transition", TRANSITION_DEFAULT));
        if (changed) e.apply();
    }

    private static boolean putInt(SharedPreferences p, SharedPreferences.Editor e, String key, int value) {
        if (p.contains(key) && p.getInt(key, 0) == value) return false;
        e.putInt(key, value);
        return true;
    }

    private static boolean putString(SharedPreferences p, SharedPreferences.Editor e, String key, String value) {
        if (value.equals(p.getString(key, null))) return false;
        e.putString(key, value);
        return true;
    }

    private int weightValue() {
        int w = prefs(this).getInt(KEY_WEIGHT_VALUE, DEFAULT_WEIGHT_VALUE);
        return Math.max(100, Math.min(900, w));
    }

    private Typeface subtitleTypeface() {
        int w = weightValue();
        String font = prefs(this).getString(KEY_FONT, DEFAULT_FONT);
        if (font.startsWith(ASSET_FONT_PREFIX)) {
            Typeface packed = assetTypeface(font.substring(ASSET_FONT_PREFIX.length()), w);
            if (packed != null) return packed;
            font = DEFAULT_FONT;
        }
        Typeface base = Typeface.create(font, Typeface.NORMAL);
        if (Build.VERSION.SDK_INT >= 28) {
            return Typeface.create(base, w, false);
        }
        return Typeface.create(base, w >= 600 ? Typeface.BOLD : Typeface.NORMAL);
    }

    /**
     * A font packed in assets/fonts. "Name.ttf" is a variable font: its weight axis is set to the chosen weight.
     * "Name" alone is a family of static files Name-Light / -Regular / -Medium / -Bold.ttf: the nearest one is used.
     */
    private Typeface assetTypeface(String name, int weight) {
        try {
            if (!name.endsWith(".ttf")) {
                String style = weight <= 300 ? "Light" : weight < 500 ? "Regular" : weight < 600 ? "Medium" : "Bold";
                return Typeface.createFromAsset(getAssets(), "fonts/" + name + "-" + style + ".ttf");
            }
            String path = "fonts/" + name;
            if (Build.VERSION.SDK_INT >= 26) {
                return new Typeface.Builder(getAssets(), path)
                        .setFontVariationSettings("'wght' " + weight)
                        .setWeight(weight)
                        .build();
            }
            return Typeface.createFromAsset(getAssets(), path);
        } catch (RuntimeException e) {
            return null;
        }
    }
    private int textColor() {
        return parseCssColor(prefs(this).getString(KEY_TEXT_COLOR, DEFAULT_TEXT_COLOR), Color.WHITE);
    }

    /** Text with each line's "Name:" in the one speaker colour chosen on the PC ("text" leaves names as the text). */
    private CharSequence withSpeakerColors(String text) {
        String chosen = prefs(this).getString(KEY_SPEAKER_COLOR, DEFAULT_SPEAKER_COLOR);
        if (SPEAKER_COLOR_TEXT.equals(chosen)) return text;
        int color = parseCssColor(chosen, Color.parseColor(DEFAULT_SPEAKER_COLOR));   // older "auto"/"game" -> default
        SpannableStringBuilder sb = new SpannableStringBuilder(text);
        java.util.regex.Matcher m = SPEAKER_LABEL.matcher(text);
        while (m.find()) {
            sb.setSpan(new SpeakerColorSpan(color), m.start(), m.end(), Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
        }
        return sb;
    }
    private void applyStyle() {
        if (card == null) return;
        GradientDrawable bg = new GradientDrawable();
        // Over a cover the cover itself is the background.
        int alpha = hasCoverPanel() ? 0 : Math.max(0, Math.min(255, Math.round(effectiveBgOpacity() * 255)));
        bg.setColor(Color.argb(alpha, 10, 12, 18));
        bg.setCornerRadius(dp(12));
        card.setBackground(bg);
        float size = effectiveFontSize();
        viView.setTextSize(TypedValue.COMPLEX_UNIT_SP, size);
        speakerView.setTextSize(TypedValue.COMPLEX_UNIT_SP, size * 0.7f);
        enView.setTextSize(TypedValue.COMPLEX_UNIT_SP, size * 0.62f);

        viView.setTypeface(subtitleTypeface());
        viView.setTextColor(textColor());
        CharSequence shown = viView.getText();
        if (shown != null && shown.length() > 0) viView.setText(withSpeakerColors(shown.toString()));   // new speaker colour
        applyEdge(viView);
        applyEdge(speakerView);
        applyEdge(enView);
        card.setAlpha(isSharp() ? 0f : 1f);   // in sharp mode the sharp layer shows the card instead
        if (boxLayer != null) boxLayer.setAlpha(isSharp() ? 0f : 1f);
        // Narrow lines like in-game subtitles: long sentences wrap onto two lines.
        DisplayMetrics dm = getResources().getDisplayMetrics();
        viView.setMaxWidth(Math.round(dm.widthPixels * 0.62f) - dp(56));
        positionCard();
    }

    private void positionCard() {
        // anchorY is the vertical centre of a one-line subtitle as a fraction of screen height. The bottom edge is
        // fixed there (a one-line subtitle sits on the bottom line, a longer one grows upwards), so lines of different
        // lengths do not shift the text up and down; a line that grows keeps its top edge instead.
        card.post(() -> {
            boolean keepsTop = keepTop && card.getVisibility() == View.VISIBLE;
            keepTop = false;
            DisplayMetrics dm = getResources().getDisplayMetrics();
            int h = card.getHeight();
            int top;
            if (cover != null) {
                int gameTop = Math.round((float) cover.optDouble("y", 0) * dm.heightPixels);
                int gameBottom = gameTop + Math.round((float) cover.optDouble("h", 0) * dm.heightPixels);
                String mode = cover.optString("mode", "");
                int below = gameBottom + dp(PLACE_GAP_DP);
                int above = gameTop - h - dp(PLACE_GAP_DP);
                if ("above".equals(mode)) {
                    top = above >= dp(8) ? above : below;   // no room above: go below instead
                } else if ("below".equals(mode)) {
                    top = below + h <= dm.heightPixels - dp(8) ? below : above;
                } else {
                    top = Math.round((gameTop + gameBottom) / 2f - h / 2f);   // on the cover, where the English was
                }
            } else if (keepsTop) {
                top = cardTop;
            } else {
                top = Math.round(dm.heightPixels * effectiveAnchorY() + oneLineCardHeight() / 2f) - h;
            }
            top = Math.max(dp(8), Math.min(top, dm.heightPixels - h - dp(16)));
            FrameLayout.LayoutParams lp = (FrameLayout.LayoutParams) card.getLayoutParams();
            if (lp.topMargin != top) {
                lp.topMargin = top;
                card.setLayoutParams(lp);
            }
            updateCover(top, card.getWidth(), h);
            cardLeft = (root.getWidth() - card.getWidth()) / 2;
            cardTop = top;
            int kind = pendingTransition;
            pendingTransition = T_NONE;
            if (kind != T_NONE) {
                startTransition(kind);
            } else {
                if (hasPrev) prevView.animate().translationY(prevTargetY()).setStartDelay(0).setDuration(150).start();   // card moved
                redrawSharp();
            }
        });
    }

    /** Height of the card holding one line of Vietnamese and nothing else. */
    private int oneLineCardHeight() {
        return card.getPaddingTop() + card.getPaddingBottom() + viView.getLineHeight();
    }

    /** How the shown line changes into {@code vi} of game line {@code lineId} (see T_ constants). */
    private int transitionFor(String vi, long lineId) {
        boolean isShown = card.getVisibility() == View.VISIBLE && !shownVi.isEmpty();
        if (!isShown) return T_IN;
        if (vi.equals(shownVi)) return T_NONE;
        if (withoutEllipsis(vi).startsWith(withoutEllipsis(shownVi))) return T_GROW;   // the same text, growing
        if (lineId != 0 && lineId == shownLine) return T_REFINE;   // a draft or part replaced by the final text
        return T_SLIDE;
    }

    private static String withoutEllipsis(String text) {
        String t = text.trim();
        return t.endsWith("…") ? t.substring(0, t.length() - 1).trim() : t;
    }

    /** Keeps a picture of the card as it is now, to animate it away while the card shows the next text. */
    private void snapshotCard() {
        ghost = null;
        if (card.getVisibility() != View.VISIBLE || card.getWidth() <= 0 || card.getHeight() <= 0) return;
        try {
            ghost = android.graphics.Bitmap.createBitmap(card.getWidth(), card.getHeight(),
                    android.graphics.Bitmap.Config.ARGB_8888);
            card.draw(new Canvas(ghost));   // View.draw ignores the card's own alpha (0 in sharp mode)
            ghostLeft = cardLeft;
            ghostTop = cardTop;
        } catch (RuntimeException | OutOfMemoryError e) {
            ghost = null;
        }
    }

    private android.widget.ImageView makeLineView() {
        android.widget.ImageView view = new android.widget.ImageView(this);
        view.setVisibility(View.GONE);
        root.addView(view, new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.START));
        return view;
    }

    /** Shows {@code picture} in {@code view} at (left, top), untransformed. */
    private static void place(android.widget.ImageView view, android.graphics.Bitmap picture, int left, int top) {
        view.animate().cancel();
        view.setImageBitmap(picture);
        FrameLayout.LayoutParams lp = (FrameLayout.LayoutParams) view.getLayoutParams();
        lp.leftMargin = left;
        lp.topMargin = top;
        view.setLayoutParams(lp);
        view.setPivotX(picture.getWidth() / 2f);
        view.setPivotY(picture.getHeight());   // shrinks towards its bottom edge, so it stays just above the new line
        view.setTranslationY(0f);
        view.setScaleX(1f);
        view.setScaleY(1f);
        view.setAlpha(1f);
        view.setVisibility(View.VISIBLE);
    }

    /** Translation that puts the previous line's (scaled) bottom just above the current card. */
    private float prevTargetY() {
        return (cardTop - dp(PREV_GAP_DP)) - (prevTop + prevHeight);
    }

    /** Animation length: the TV's animator scale (0.6 on the test TV) would cut these short, so it is undone. */
    private long scaled(long ms) {
        float scale = Settings.Global.getFloat(getContentResolver(), Settings.Global.ANIMATOR_DURATION_SCALE, 1f);
        return scale > 0f ? Math.round(ms / scale) : ms;
    }

    /**
     * Runs one line change with GPU view animations (the sharp 4K layer is a software canvas, too slow to animate: it
     * takes the card back when the change is over).
     */
    private void startTransition(int kind) {
        String style = prefs(this).getString(KEY_TRANSITION, TRANSITION_DEFAULT);
        card.animate().cancel();
        if (leavingIsGrow) {
            // A growth was still running: the line under the card goes now, the card covers it.
            leavingIsGrow = false;
            leavingView.animate().cancel();
            leavingView.setVisibility(View.GONE);
            leavingView.setImageBitmap(null);
        }
        android.graphics.Bitmap old = kind == T_IN ? null : ghost;
        ghost = null;
        if ("none".equals(style)) {
            leavingView.setVisibility(View.GONE);
            dropPrevious(0);
            finishTransition();   // the new text simply replaces the old one
            return;
        }
        // Roll-up needs room above the line: not when the TV line sits just below the game's own subtitle.
        boolean rolls = (TRANSITION_ROLLUP.equals(style) || "slide".equals(style))
                && !(cover != null && "below".equals(cover.optString("mode", "")));
        android.view.animation.Interpolator ease = new android.view.animation.DecelerateInterpolator(1.6f);
        animating = true;
        handOverToGpu();
        lag = Math.max(0, sharpHoldUntil - android.os.SystemClock.uptimeMillis());
        main.removeCallbacks(dropHeldPrevious);
        if (kind == T_OUT) {
            long out = scaled(OUT_MS);
            if (rolls && old != null) {
                // No next line within CHAIN_MS: the line dims where it is and waits as the previous line; it moves
                // up only when the next line comes, so a line change is one motion.
                retireOldest(out);
                holdAsPrevious(old);
                prevView.animate().alpha(PREV_ALPHA).setStartDelay(lag).setDuration(out).setInterpolator(ease).start();
                main.postDelayed(dropHeldPrevious, PREV_HOLD_MS);   // no next line soon: the conversation is over
            } else {
                if (old != null) {
                    place(leavingView, old, ghostLeft, ghostTop);
                    fadeAway(leavingView, out, 0f);
                }
                dropPrevious(out);
            }
            card.postDelayed(this::finishTransition, lag + out);
            return;
        }
        if (kind == T_GROW) {
            // The words already read stay still (same top edge): the old picture stays under the card, fully drawn,
            // while the card with the longer text fades in over it, so only the new part and the grown box appear.
            if (old != null) {
                place(leavingView, old, ghostLeft, ghostTop);
                leavingIsGrow = true;
            }
            card.setAlpha(0f);
            card.setTranslationY(0f);
            card.animate().alpha(1f).setStartDelay(lag).setDuration(scaled(GROW_MS)).setInterpolator(ease)
                    .withEndAction(this::finishGrow).start();
            redrawSharp();
            return;
        }
        long roll = scaled(ROLL_MS);
        if (kind == T_SLIDE && rolls && old != null) {
            // The line being read moves up into the previous-line place, smaller and dimmer.
            retireOldest(roll);
            holdAsPrevious(old);
            movePreviousUp(roll, ease);
        } else if (old != null) {
            // In place: the old line fades out faster than the new one fades in, no motion.
            long out = scaled(kind == T_REFINE ? REFINE_MS : SWAP_OUT_MS);
            place(leavingView, old, ghostLeft, ghostTop);
            fadeAway(leavingView, out, 0f);
            if (kind != T_REFINE) dropPrevious(out);
        } else if (rolls && hasPrev) {
            movePreviousUp(roll, ease);   // the line held after a gap moves up above the next one
        } else {
            dropPrevious(scaled(SWAP_OUT_MS));
        }
        card.setAlpha(0f);
        card.setTranslationY(0f);
        card.animate().alpha(1f).setStartDelay(lag + (kind == T_REFINE ? 0 : scaled(IN_DELAY_MS))).setDuration(scaled(kind == T_REFINE ? REFINE_MS : IN_MS)).setInterpolator(ease)
                .withEndAction(this::finishTransition).start();
        redrawSharp();   // clears the card from the sharp layer while the GPU animates it
    }

    /**
     * Holds the picture still until the line change starts. The new text is laid out one frame before positionCard
     * places it and starts the change; in that frame the sharp layer (or the opaque card) drew the new text at the old
     * line's place, a one-frame flash of the next line before it faded in. Until then the card stays invisible and the
     * old line stays shown as a picture.
     */
    private void freezeForTransition() {
        animating = true;
        card.animate().cancel();
        card.setAlpha(0f);
        leavingIsGrow = false;   // a growth still running: the new picture of the whole card replaces its old one
        if (ghost != null) place(leavingView, ghost, ghostLeft, ghostTop);
        handOverToGpu();
        redrawSharp();   // clears the sharp line once the GPU picture is on screen
    }

    /** The line moves from the sharp layer to the GPU views: the sharp layer keeps it {@link #LAYER_SWAP_MS} more. */
    private void handOverToGpu() {
        long now = android.os.SystemClock.uptimeMillis();
        if (isSharp() && !lastSharpRect.isEmpty() && sharpHoldUntil <= now) sharpHoldUntil = now + LAYER_SWAP_MS;
    }

    /** Roll-up: the line before the previous one leaves, from where it is, rising a little. */
    private void retireOldest(long duration) {
        if (!hasPrev) return;
        android.graphics.drawable.Drawable picture = prevView.getDrawable();
        if (picture instanceof android.graphics.drawable.BitmapDrawable) {
            place(leavingView, ((android.graphics.drawable.BitmapDrawable) picture).getBitmap(), prevLeftMargin(), prevTop);
            copyTransform(prevView, leavingView);
            fadeAway(leavingView, duration, dp(RISE_DP));
        }
    }

    /** Roll-up: {@code old} becomes the previous line, still where it was drawn. */
    private void holdAsPrevious(android.graphics.Bitmap old) {
        place(prevView, old, ghostLeft, ghostTop);
        prevTop = ghostTop;
        prevHeight = old.getHeight();
        hasPrev = true;
    }

    /** Roll-up: the previous line moves to sit, smaller and dimmer, just above the current card. */
    private void movePreviousUp(long duration, android.view.animation.Interpolator ease) {
        prevView.animate().translationY(prevTargetY()).scaleX(PREV_SCALE).scaleY(PREV_SCALE).alpha(PREV_ALPHA)
                .setStartDelay(lag).setDuration(duration).setInterpolator(ease).start();
    }

    /** A growth is over: the card covers the old picture, which goes. */
    private void finishGrow() {
        if (leavingIsGrow) {
            leavingIsGrow = false;
            leavingView.setVisibility(View.GONE);
            leavingView.setImageBitmap(null);
        }
        finishTransition();
    }

    private int prevLeftMargin() {
        return ((FrameLayout.LayoutParams) prevView.getLayoutParams()).leftMargin;
    }

    private static void copyTransform(View from, View to) {
        to.setPivotX(from.getPivotX());
        to.setPivotY(from.getPivotY());
        to.setTranslationY(from.getTranslationY());
        to.setScaleX(from.getScaleX());
        to.setScaleY(from.getScaleY());
        to.setAlpha(from.getAlpha());
    }

    /** Fades a line picture out while it rises by {@code rise}, then hides it. */
    private void fadeAway(android.widget.ImageView view, long duration, float rise) {
        view.animate().alpha(0f).translationY(view.getTranslationY() - rise).setStartDelay(lag).setDuration(duration)
                .withEndAction(() -> { view.setVisibility(View.GONE); view.setImageBitmap(null); }).start();
    }

    /** Removes the previous line, fading it over {@code duration} ms (0 = at once). */
    private void dropPrevious(long duration) {
        if (!hasPrev) return;
        hasPrev = false;
        if (duration <= 0) {
            prevView.animate().cancel();
            prevView.setVisibility(View.GONE);
            prevView.setImageBitmap(null);
        } else {
            fadeAway(prevView, duration, 0f);
        }
    }

    /** The line change is over: the card stands in place, drawn by the sharp layer again in 4K mode. */
    void finishTransition() {
        animating = false;
        lag = 0;
        card.setTranslationY(0f);
        if (!isSharp()) {
            card.setAlpha(1f);
            return;
        }
        // The sharp layer draws the line first; the GPU card goes only once that is on screen (no empty frame).
        redrawSharp();
        card.postDelayed(() -> { if (!animating) card.setAlpha(0f); }, LAYER_SWAP_MS);
    }

    private void showSubtitle(JSONObject msg) {
        String vi = msg.optString("vi", "").trim();
        String en = msg.optString("en", "").trim();
        String speaker = msg.optString("speaker", "").trim();

        main.removeCallbacks(endPreview);
        if (vi.isEmpty()) {
            scheduleLineClear();   // the line and its cover leave together, after the chain window
        } else {
            main.removeCallbacks(chainedClear);   // the next line came in time: it replaces the held one
            hasLiveSubtitle = true;
            boolean hadPanel = hasCoverPanel();
            cover = msg.optJSONObject("cover");
            if (hadPanel != hasCoverPanel()) {
                applyStyle();   // card background off over a panel, back on beside the game's subtitle
            }
            long lineId = msg.optLong("line", 0);
            int kind = transitionFor(vi, lineId);
            if (pendingTransition != T_NONE) {
                // A change is laid out but not started yet (two texts within a frame, e.g. the last streamed part and
                // the final text): it keeps the picture of the line actually on screen, and a different line wins.
                if (kind == T_SLIDE && pendingTransition != T_IN) {
                    pendingTransition = T_SLIDE;
                    keepTop = false;
                }
            } else if (kind != T_NONE) {
                if (kind != T_IN) snapshotCard();   // before the card gets the new text
                keepTop = kind == T_GROW;
                freezeForTransition();
                pendingTransition = kind;   // started by positionCard once the new text is laid out
            }
            shownVi = vi;
            shownLine = lineId;
            if (!speaker.isEmpty()) {
                SpannableStringBuilder sb = new SpannableStringBuilder(speaker.replaceAll(":$", "").trim());
                sb.setSpan(new ForegroundColorSpan(Color.parseColor(colorFor(speaker))), 0, sb.length(),
                        Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                sb.setSpan(new StyleSpan(Typeface.BOLD), 0, sb.length(), Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                speakerView.setText(sb);
                speakerView.setVisibility(View.VISIBLE);
            } else {
                speakerView.setVisibility(View.GONE);
            }
            viView.setText(withSpeakerColors(vi));
            if (showEnglish && !en.isEmpty()) {
                enView.setText(en);
                enView.setVisibility(View.VISIBLE);
            } else {
                enView.setVisibility(View.GONE);
            }
            card.setVisibility(View.VISIBLE);
            positionCard();
        }

        boxLayer.removeAllViews();
        JSONArray boxes = msg.optJSONArray("boxes");
        if (boxes != null && boxes.length() > 0) {
            DisplayMetrics dm = getResources().getDisplayMetrics();
            boolean isMenuColor = BOX_COLOR_MENU.equals(prefs(this).getString(KEY_BOX_COLOR, BOX_COLOR_MENU));
            Typeface face = subtitleTypeface();   // the same font the player chose for subtitles
            for (int i = 0; i < boxes.length(); i++) {
                JSONObject b = boxes.optJSONObject(i);
                if (b == null) continue;
                OutlineTextView tv = makeText(Typeface.NORMAL);
                tv.setEdge(OutlineTextView.EDGE_NONE, 0, 0, 0);
                tv.setText(b.optString("vi", ""));
                tv.setTypeface(face);
                tv.setLineSpacing(0, 1.0f);
                tv.setIncludeFontPadding(false);
                tv.setPadding(dp(4), 0, dp(4), 0);
                GradientDrawable panel = new GradientDrawable();
                String menuBg = b.optString("bg", "");
                if (isMenuColor && menuBg.startsWith("#")) {
                    // Painted in the game's own background colour, with the game's kind of text colour, so the
                    // Vietnamese looks printed on the menu rather than pasted over it.
                    int bg = parseCssColor(menuBg, Color.rgb(16, 18, 24));
                    panel.setColor(Color.argb(BOX_MENU_ALPHA, Color.red(bg), Color.green(bg), Color.blue(bg)));
                    panel.setCornerRadius(dp(3));
                    tv.setTextColor(parseCssColor(b.optString("fg", BOX_TEXT_COLOR), Color.parseColor(BOX_TEXT_COLOR)));
                } else {
                    panel.setColor(Color.argb(BOX_ALPHA, 16, 18, 24));
                    panel.setCornerRadius(dp(6));
                    panel.setStroke(Math.max(1, dp(1) / 2), Color.argb(70, 255, 255, 255));
                    tv.setTextColor(Color.parseColor(BOX_TEXT_COLOR));
                }
                tv.setBackground(panel);
                double x = b.optDouble("x", 0), w = b.optDouble("w", 0), h = b.optDouble("h", 0);
                double row = b.optDouble("row", 0);
                // Like the game: paragraphs start at the left edge; a single centred line (a title) stays centred.
                String kind = b.optString("kind", "");
                boolean isPanel = BOX_KIND_PANEL.equals(kind);
                boolean isHint = BOX_KIND_HINT.equals(kind);
                boolean isCentredLine = !isPanel && Math.abs(x + w / 2 - 0.5) < CENTERED_TOLERANCE && (row <= 0 || h < row * 1.8);
                // A panel (item description) covers its whole area and is read from the top, like the game's text.
                tv.setGravity((isCentredLine ? Gravity.CENTER_HORIZONTAL : Gravity.START)
                        | (isPanel ? Gravity.TOP : Gravity.CENTER_VERTICAL));
                if (isPanel) {
                    tv.setPadding(dp(4), dp(2), dp(4), dp(2));
                    tv.setLineSpacing(0, 1.1f);
                }
                if (isHint) tv.setMaxLines(1);   // a button hint stays one line: smaller rather than wrapped
                int boxHeight = Math.max(1, Math.round((float) h * dm.heightPixels));
                if (Build.VERSION.SDK_INT >= 26) {
                    // Fill the English block: the largest size that fits, up to a bit above the game's row height
                    // (same-sized English gets the same Vietnamese), shrinking only when a translation is long.
                    double maxShare = isPanel ? BOX_PANEL_MAX_SHARE : BOX_TEXT_MAX_SHARE;
                    double minShare = isPanel ? BOX_PANEL_MIN_SHARE : isHint ? BOX_HINT_MIN_SHARE : BOX_TEXT_MIN_SHARE;
                    int max = row > 0 ? (int) Math.round(row * dm.heightPixels * maxShare) : dp(40);
                    int min = row > 0 ? (int) Math.round(row * dm.heightPixels * minShare) : dp(8);
                    max = Math.max(max, Math.max(1, min) + 1);
                    tv.setAutoSizeTextTypeUniformWithConfiguration(Math.max(1, min), max, 1, TypedValue.COMPLEX_UNIT_PX);
                } else if (row > 0) {
                    tv.setTextSize(TypedValue.COMPLEX_UNIT_PX, (float) (row * dm.heightPixels));
                }
                FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(
                        Math.max(1, Math.round((float) w * dm.widthPixels)), boxHeight);
                lp.leftMargin = Math.round((float) b.optDouble("x", 0) * dm.widthPixels);
                lp.topMargin = Math.round((float) b.optDouble("y", 0) * dm.heightPixels);
                boxLayer.addView(tv, lp);
            }
            // The boxes are laid out (and their text sized) on the next pass: draw the sharp layer after it.
            boxLayer.post(this::redrawSharp);
        }
    }

    /** Shows a sample line for a few seconds so size/background/position changes are visible at once. */
    private void showPreview() {
        if (hasLiveSubtitle || card == null) return;
        speakerView.setVisibility(View.GONE);
        enView.setVisibility(View.GONE);
        viView.setText(withSpeakerColors("Nhân vật: Phụ đề mẫu – cỡ " + prefs(this).getInt(KEY_SCALE, DEFAULT_SCALE) + "%"));
        card.setVisibility(View.VISIBLE);
        positionCard();
        main.removeCallbacks(endPreview);
        main.postDelayed(endPreview, 5000);
    }

    private final Runnable endPreview = () -> {
        if (!hasLiveSubtitle && card != null) {
            card.setVisibility(View.GONE);
            hideCover();
            redrawSharp();
        }
    };

    private void clearSubtitle() {
        if (boxLayer != null) boxLayer.removeAllViews();
        scheduleLineClear();
        redrawSharp();
    }

    /**
     * Clears the line after {@link #CHAIN_MS}, unless the next line comes first and replaces it in place: a gap shorter
     * than that between two lines is closed instead of blinking empty.
     */
    private void scheduleLineClear() {
        main.removeCallbacks(chainedClear);
        if (card != null && card.getVisibility() == View.VISIBLE && !shownVi.isEmpty()) {
            main.postDelayed(chainedClear, CHAIN_MS);
        } else {
            clearLine();
        }
    }

    private void clearLine() {
        hasLiveSubtitle = false;
        hideCover();
        if (cover != null) {
            cover = null;   // a preview of the TV settings then shows at the normal position
            applyStyle();
        }
        if (card != null) fadeOutLine();
        redrawSharp();
    }

    /** Hides the line: it fades out where it is (roll-up: dims there as the previous line). */
    private void fadeOutLine() {
        boolean wasShown = card.getVisibility() == View.VISIBLE && !shownVi.isEmpty();
        if (wasShown) snapshotCard();
        card.setVisibility(View.GONE);
        shownVi = "";
        shownLine = 0;
        pendingTransition = T_NONE;
        if (wasShown && ghost != null) startTransition(T_OUT);
        else redrawSharp();
    }

    void flashStatus(String text) {
        statusView.setText(text);
        statusView.setVisibility(View.VISIBLE);
        main.removeCallbacks(hideStatus);
        main.postDelayed(hideStatus, 4000);
    }

    private final Runnable hideStatus = () -> statusView.setVisibility(View.GONE);

    private static String colorFor(String speaker) {
        String clean = speaker.trim().replaceAll(":$", "").trim().toLowerCase();
        int h = 0;
        for (int i = 0; i < clean.length(); i++) h = (h * 31 + clean.charAt(i)) | 0;
        return SPEAKER_COLORS[Math.abs(h % SPEAKER_COLORS.length)];
    }

    /** Parses "#rrggbb", "#aarrggbb" or "rgba(r,g,b,a)". */
    private static int parseCssColor(String s, int fallback) {
        if (s == null) return fallback;
        s = s.trim();
        try {
            if (s.startsWith("#")) return Color.parseColor(s);
            if (s.startsWith("rgb")) {
                String inner = s.substring(s.indexOf('(') + 1, s.lastIndexOf(')'));
                String[] p = inner.split(",");
                int r = Integer.parseInt(p[0].trim());
                int g = Integer.parseInt(p[1].trim());
                int b = Integer.parseInt(p[2].trim());
                int a = p.length > 3 ? Math.round(Float.parseFloat(p[3].trim()) * 255) : 255;
                return Color.argb(a, r, g, b);
            }
        } catch (RuntimeException ignored) { }
        return fallback;
    }

    private int dp(float v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }

    // ---------------------------------------------------------------- status + notification

    void setStatus(String s) {
        lastStatus = s;
        sendBroadcast(new Intent(ACTION_STATUS).setPackage(getPackageName()));
    }

    private void startAsForeground() {
        NotificationManager nm = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
        Notification.Builder nb;
        if (Build.VERSION.SDK_INT >= 26) {
            nm.createNotificationChannel(new NotificationChannel(CHANNEL_ID, "PS5 Subtitle",
                    NotificationManager.IMPORTANCE_LOW));
            nb = new Notification.Builder(this, CHANNEL_ID);
        } else {
            nb = new Notification.Builder(this);
        }
        Notification n = nb.setContentTitle("PS5 Subtitle đang chạy")
                .setContentText("Nhận phụ đề từ máy tính")
                .setSmallIcon(android.R.drawable.ic_menu_info_details)
                .setOngoing(true)
                .build();
        if (Build.VERSION.SDK_INT >= 34) {
            startForeground(1, n, android.content.pm.ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
        } else {
            startForeground(1, n);
        }
    }

    static void start(Context ctx) {
        Intent i = new Intent(ctx, OverlayService.class);
        if (Build.VERSION.SDK_INT >= 26) ctx.startForegroundService(i);
        else ctx.startService(i);
    }

    static SharedPreferences prefs(Context ctx) {
        return ctx.getSharedPreferences(PREFS, MODE_PRIVATE);
    }
}

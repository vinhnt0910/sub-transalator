package com.local.subtitleoverlay;

import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.text.TextPaint;
import android.widget.TextView;

/**
 * Subtitle text with a crisp edge like game subtitles: a solid outline drawn under the letters (stroke pass, then the
 * normal fill), instead of a soft blurred shadow that makes the edges look fuzzy. Can also keep the old shadow or no
 * edge at all.
 */
final class OutlineTextView extends TextView {

    static final int EDGE_NONE = 0;
    static final int EDGE_SHADOW = 1;
    static final int EDGE_OUTLINE = 2;

    /** True while the outline pass draws: coloured spans (speaker names) must not tint the outline. */
    static boolean isStrokePass;

    private int edge = EDGE_SHADOW;
    private float strokeWidth;
    private int outlineColor = Color.BLACK;
    private boolean isDrawingOutline;   // setTextColor() inside onDraw must not schedule another draw

    OutlineTextView(Context context) {
        super(context);
    }

    /** Sets the edge style; strokePx is the outline width in pixels (both sides of the letter edge). */
    void setEdge(int edge, float strokePx, float shadowRadius, float shadowDy) {
        this.edge = edge;
        this.strokeWidth = strokePx;
        if (edge == EDGE_SHADOW) {
            setShadowLayer(shadowRadius, 0, shadowDy, Color.argb(210, 0, 0, 0));
        } else {
            setShadowLayer(0, 0, 0, Color.TRANSPARENT);
        }
        invalidate();
    }

    @Override
    protected void onDraw(Canvas canvas) {
        if (edge != EDGE_OUTLINE || strokeWidth <= 0) {
            super.onDraw(canvas);
            return;
        }
        ColorStateList fill = getTextColors();
        TextPaint paint = getPaint();
        isDrawingOutline = true;
        isStrokePass = true;
        paint.setStyle(Paint.Style.STROKE);
        paint.setStrokeWidth(strokeWidth);
        paint.setStrokeJoin(Paint.Join.ROUND);
        setTextColor(outlineColor);
        super.onDraw(canvas);
        paint.setStyle(Paint.Style.FILL);
        paint.setStrokeWidth(0);
        setTextColor(fill);
        isStrokePass = false;
        isDrawingOutline = false;
        super.onDraw(canvas);
    }

    @Override
    public void invalidate() {
        if (!isDrawingOutline) super.invalidate();
    }
}

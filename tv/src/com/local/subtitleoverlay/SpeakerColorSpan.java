package com.local.subtitleoverlay;

import android.text.TextPaint;
import android.text.style.CharacterStyle;
import android.text.style.UpdateAppearance;

/** Colours a speaker name ("Fig:") but leaves the outline pass of {@link OutlineTextView} black. */
final class SpeakerColorSpan extends CharacterStyle implements UpdateAppearance {

    private final int color;

    SpeakerColorSpan(int color) {
        this.color = color;
    }

    @Override
    public void updateDrawState(TextPaint paint) {
        if (!OutlineTextView.isStrokePass) paint.setColor(color);
    }
}

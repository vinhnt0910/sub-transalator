"""Extracts spoken lines from a Wikiquote game page (raw wikitext) into scenes for pre-translation.

Usage: python -I wikiquote_extract.py <page.wiki> <out.json>

Output: a JSON list of scenes; each scene is a list of {"speaker", "text"} lines in order. Character
sections ("== Kratos ==") give one scene per quote; the "Dialogue" section gives one scene per exchange
(separated by <hr> or blank lines). Stage directions in [brackets] and wiki markup are removed.
"""
import json
import re
import sys

SKIP_SECTIONS = {"see also", "external links", "cast"}


def clean(text: str) -> str:
    text = re.sub(r"<ref[^>]*>.*?</ref>", "", text)
    text = re.sub(r"<[^>]+>", "", text)
    text = re.sub(r"\[\[(?:[^|\]]*\|)?([^\]]*)\]\]", r"\1", text)      # [[link|label]] -> label
    text = re.sub(r"\{\{[^}]*\}\}", "", text)
    text = text.replace("'''", "").replace("''", "")
    text = re.sub(r"\[[^\]]*\]", "", text)                              # stage directions
    text = text.replace("--", "—")
    return re.sub(r"\s+", " ", text).strip()


def main(source: str, target: str) -> None:
    with open(source, encoding="utf-8") as handle:
        lines = handle.read().splitlines()

    scenes, scene = [], []
    section = ""

    def flush():
        nonlocal scene
        if scene:
            scenes.append(scene)
        scene = []

    for raw in lines:
        heading = re.match(r"^==+\s*(.*?)\s*==+\s*$", raw)
        if heading:
            flush()
            if not raw.startswith("==="):
                section = heading.group(1)
            continue
        if section.lower() in SKIP_SECTIONS or not section:
            continue
        if raw.startswith("<hr") or not raw.strip():
            flush()
            continue

        spoken = re.match(r"^:+\s*'''(.+?)'''\s*:\s*(.*)$", raw)        # :'''Name''': text
        if spoken:
            speaker, text = clean(spoken.group(1)), clean(spoken.group(2))
            if text:
                scene.append({"speaker": speaker, "text": text})
            continue

        quote = re.match(r"^\*+\s*(.*)$", raw)                          # * quote (character sections)
        if quote and section.lower() not in ("dialogue", "others"):
            flush()
            text = clean(quote.group(1))
            if text:
                scene.append({"speaker": section, "text": text})
            flush()
        elif quote:
            flush()
            text = clean(quote.group(1))
            if text:
                scene.append({"speaker": "", "text": text})
            flush()

    flush()
    with open(target, "w", encoding="utf-8") as handle:
        json.dump(scenes, handle, ensure_ascii=False, indent=1)
    total = sum(len(s) for s in scenes)
    print(f"scenes={len(scenes)} lines={total}")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])

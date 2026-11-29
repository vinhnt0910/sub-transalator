"""Builds the app's neutral game-text file for Sekiro from the English and Vietnamese .msgbnd.dcx files.

Usage: python export_neutral.py <english msg\\engus folder> <vietnamese msg\\engus folder> <out.json>

Each text is paired by its table and id ("key" = "<table>:<id>"), so no timing is needed. Line breaks inside one
subtitle screen become spaces, as OCR reads a two-row subtitle as one line.
"""
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from read_msgbnd import bnd4_files, fmg_strings, undcx  # noqa: E402

# Tables worth importing: what appears as subtitles or on screen while playing.
TABLES = {
    "menu.msgbnd.dcx": ["会話.fmg", "ムービー字幕.fmg", "イベントテキスト.fmg", "ローディングテキスト.fmg", "ローディングタイトル.fmg"],
    "item.msgbnd.dcx": ["アイテム名.fmg", "武器名.fmg", "防具名.fmg", "NPC名.fmg", "地名.fmg", "アイテム説明.fmg", "武器説明.fmg"],
}
SHORT = {
    "会話.fmg": "talk", "ムービー字幕.fmg": "movie", "イベントテキスト.fmg": "event", "ローディングテキスト.fmg": "loading",
    "ローディングタイトル.fmg": "loadingtitle", "アイテム名.fmg": "item", "武器名.fmg": "weapon", "防具名.fmg": "armor",
    "NPC名.fmg": "npc", "地名.fmg": "place", "アイテム説明.fmg": "itemdesc", "武器説明.fmg": "weapondesc",
}


def read_tables(folder: str) -> dict:
    tables = {}
    for file_name, wanted in TABLES.items():
        path = os.path.join(folder, file_name)
        if not os.path.exists(path):
            print(f"missing {path}")
            continue
        for name, blob in bnd4_files(undcx(open(path, "rb").read())):
            short = name.replace("\\", "/").split("/")[-1]
            if short in wanted:
                tables[short] = fmg_strings(blob)
    return tables


def screens(tables: dict) -> list:
    out = []
    for table, strings in tables.items():
        for text_id, text in strings.items():
            clean = " ".join(text.replace("\r", "\n").split())
            if clean:
                out.append({"lineId": "", "text": clean, "key": f"{SHORT[table]}:{text_id}"})
    return out


def main():
    english = read_tables(sys.argv[1])
    vietnamese = read_tables(sys.argv[2])
    result = {"english": screens(english), "vietnamese": screens(vietnamese)}
    keys_en = {s["key"] for s in result["english"]}
    keys_vi = {s["key"] for s in result["vietnamese"]}
    print(f"english {len(keys_en)}, vietnamese {len(keys_vi)}, paired {len(keys_en & keys_vi)}")
    for table in SHORT.values():
        en = {k for k in keys_en if k.startswith(table + ":")}
        vi = {k for k in keys_vi if k.startswith(table + ":")}
        if en or vi:
            print(f"  {table}: en {len(en)}, vi {len(vi)}, paired {len(en & vi)}")
    json.dump(result, open(sys.argv[3], "w", encoding="utf-8"), ensure_ascii=False)


if __name__ == "__main__":
    main()

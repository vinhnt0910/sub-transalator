"""Builds glossary.json (English game term -> Vietnamese name) from the extracted dictionary.

Keeps short title-like entries (2-5 words, capitalised, no sentence punctuation) such as
"Blades of Chaos" -> "Song Đao Hỗn Nguyên". Usage: python -I make_glossary.py <en_vi.json> <glossary.json>
"""
import json
import re
import sys

pairs = json.load(open(sys.argv[1], encoding='utf-8'))
glossary = {}
for en, vi in pairs.items():
    words = en.split()
    if not 2 <= len(words) <= 5 or len(vi.split()) > 8:
        continue
    if not en[0].isupper() or re.search(r'[.!?,:;%\d"()]', en) or en.isupper():
        continue
    if sum(w[0].isupper() for w in words if w.isalpha() and len(w) > 3) < 1:
        continue
    glossary[en] = vi
json.dump(glossary, open(sys.argv[2], 'w', encoding='utf-8'), ensure_ascii=False, indent=0)
print(f'glossary terms: {len(glossary)}')
for term in ('Blades of Chaos', 'Leviathan Axe', 'Draupnir Spear', 'Realm Shift', 'Rage of Sparta'):
    print(' ', term, '=>', glossary.get(term))

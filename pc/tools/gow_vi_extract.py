"""Builds an English -> Vietnamese dictionary from the God of War Ragnarok Vietnamese fan patch.

The patch stores Vietnamese in the Greek slot (r_lang_el.wad) with every accented letter replaced by a
Latin Extended-A code point (the patched font draws those as Vietnamese letters). Entries are "*ID*\\ntext\\n";
English (r_lang_en.wad) uses the same ids. Usage: python -I gow_vi_extract.py <wad dir> <out.json> [--report]
"""
import json
import re
import sys

# Lower-case code: patched char -> Vietnamese letter. Order inside each vowel group: sắc, huyền, nặng, hỏi, ngã.
LOWER = {
    'ą': 'ạ', 'ć': 'ả', 'ĉ': 'ã',
    'ċ': 'ă', 'č': 'ắ', 'ď': 'ằ', 'ē': 'ặ', 'ĕ': 'ẳ', 'ė': 'ẵ',
    'ę': 'ấ', 'ě': 'ầ', 'ĝ': 'ậ', 'ğ': 'ẩ', 'ġ': 'ẫ',
    'ģ': 'ẹ', 'ĥ': 'ẻ', 'ħ': 'ẽ',
    'ĭ': 'ế', 'į': 'ề', 'ĳ': 'ệ', 'ĵ': 'ể', 'ķ': 'ễ',
    'ů': 'ị', 'ű': 'ỉ', 'ų': 'ĩ',
    'ĺ': 'ọ', 'ļ': 'ỏ',
    'ŋ': 'ố', 'ō': 'ồ', 'ŏ': 'ộ', 'ő': 'ổ', 'ŕ': 'ỗ',
    'ľ': 'ơ', 'ŀ': 'ớ', 'ł': 'ờ', 'ń': 'ợ', 'ņ': 'ở', 'ň': 'ỡ',
    'ŗ': 'ụ', 'ř': 'ủ', 'ś': 'ũ',
    'ŝ': 'ư', 'ş': 'ứ', 'ţ': 'ừ', 'ť': 'ự', 'ŧ': 'ử', 'ŭ': 'ữ',
    'ŵ': 'ý', 'ŷ': 'ỳ', 'ź': 'ỵ', 'ż': 'ỷ', 'ž': 'ỹ',
}
# Upper-case partner of each Latin Extended-A letter is the code point just before it.
MAPPING = dict(LOWER)
MAPPING.update({chr(ord(k) - 1): v.upper() for k, v in LOWER.items()})

ENTRY = re.compile(r'\*(\d+)\*\n([^\n]*)')
VIET_SYLLABLE = re.compile(r'^[a-zàáạảãâầấậẩẫăằắặẳẵèéẹẻẽêềếệểễìíịỉĩòóọỏõôồốộổỗơờớợởỡùúụủũưừứựửữỳýỵỷỹđ]+$')
TAG = re.compile(r'<[^>]*>|\[[^\]]*\]|\{[^}]*\}')


def decode(text):
    return ''.join(MAPPING.get(c, c) for c in text)


def load(path):
    return dict(ENTRY.findall(open(path, 'rb').read().decode('utf-8', 'replace')))


def clean(text):
    text = text.replace('\\n', ' ').replace('­', '')   # literal "\n" line breaks, soft hyphens
    return re.sub(r'\s+', ' ', TAG.sub('', text)).strip()


def main():
    wad_dir, out_path = sys.argv[1], sys.argv[2]
    english = load(f'{wad_dir}/r_lang_en.wad')
    vietnamese = {k: decode(v) for k, v in load(f'{wad_dir}/r_lang_el.wad').items()}

    pairs, skipped = {}, {'untranslated': 0, 'empty_or_markup': 0, 'duplicate_english': 0}
    for key, en in english.items():
        vi = vietnamese.get(key)
        en_c, vi_c = clean(en), clean(vi or '')
        if not en_c or not vi_c or '*TEMP*' in en or sum(ch.isalpha() for ch in en_c) < 2:
            skipped['empty_or_markup'] += 1
            continue
        if en_c == vi_c:
            skipped['untranslated'] += 1
            continue
        if en_c in pairs:
            skipped['duplicate_english'] += 1
            continue
        pairs[en_c] = vi_c

    # Quality check: share of words that are valid Vietnamese syllables (names like Thrúd are expected misses).
    words = [w.lower() for vi in pairs.values() for w in re.findall(r'\w+', vi) if not w.isdigit()]
    valid = sum(1 for w in words if VIET_SYLLABLE.match(w))
    leftover = sorted({c for vi in pairs.values() for c in vi if c in MAPPING})
    print(f'english={len(english)} vietnamese={len(vietnamese)} pairs={len(pairs)} skipped={skipped}')
    print(f'valid Vietnamese syllables: {valid}/{len(words)} = {valid / max(1, len(words)):.1%}; leftover codes: {leftover}')
    json.dump(pairs, open(out_path, 'w', encoding='utf-8'), ensure_ascii=False, indent=0)

    if '--report' in sys.argv:
        for key in ('20957', '20958', '20959'):
            print(key, '|', english.get(key), '=>', vietnamese.get(key))
        for en_c in list(pairs)[1000:1012]:
            print('-', en_c, '=>', pairs[en_c])


if __name__ == '__main__':
    main()

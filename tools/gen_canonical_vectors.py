"""Independent Python reference for the hb-canonical-1 profile (OD-05 cross-language digest vectors).

Writes Fixtures/game/canonical-json.v1.json. The C# implementation must reproduce every canonical
string and SHA-256 digest. Regenerate only when the profile changes (then bump the file version).
"""
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def esc(s: str) -> str:
    out = ['"']
    short = {'"': '\\"', '\\': '\\\\', '\b': '\\b', '\f': '\\f', '\n': '\\n', '\r': '\\r', '\t': '\\t'}
    for ch in s:
        if ch in short:
            out.append(short[ch])
        elif ord(ch) < 0x20:
            out.append('\\u%04x' % ord(ch))
        else:
            out.append(ch)
    out.append('"')
    return ''.join(out)


def canon(v) -> str:
    if v is None:
        return 'null'
    if v is True:
        return 'true'
    if v is False:
        return 'false'
    if isinstance(v, int):
        assert -2**63 <= v < 2**63
        return str(v)
    if isinstance(v, str):
        return esc(v)
    if isinstance(v, list):
        return '[' + ','.join(canon(x) for x in v) + ']'
    if isinstance(v, dict):
        keys = sorted(v, key=lambda k: k.encode('utf-16-be'))  # ordinal UTF-16 code units
        return '{' + ','.join(esc(k) + ':' + canon(v[k]) for k in keys) + '}'
    raise TypeError(type(v))


VALID = [
    ('empty-object', '{}'),
    ('command-envelope', '{ "typeId": "game.construction.build_wall", "payloadVersion": 1,\n "commandId": "00000000-0000-4000-8000-000000000020", "expectedRevision": "12", "payload": {"thicknessMm": 200, "start": [0, 0], "end": [4000, 0]} }'),
    ('key-order-utf16', '{"b":1,"a":2,"A":3,"é":4,"😀":5,"｡":6,"aa":7,"":8}'),
    ('escapes', '{"s":"quote\\" backslash\\\\ slash\\/ nl\\n tab\\t ctl\\u0001 del\\u007f bmp\\u00e9 emoji\\ud83c\\udfe0"}'),
    ('nested-arrays', '[[],[[]],{"x":[1,-2,0,9223372036854775807,-9223372036854775808]},true,false,null]'),
    ('unicode-raw', '{"name":"Дом мечты","kk":"Үй","zh":"房子"}'),
]

INVALID = [
    ('duplicate-key', '{"a":1,"a":2}', 'DUPLICATE_KEY'),
    ('float', '{"a":1.5}', 'NON_INTEGER_NUMBER'),
    ('exponent', '{"a":1e3}', 'NON_INTEGER_NUMBER'),
    ('negative-zero', '-0', 'NEGATIVE_ZERO'),
    ('leading-zero', '[01]', 'LEADING_ZERO'),
    ('overflow', '9223372036854775808', 'INTEGER_OUT_OF_RANGE'),
    ('lone-surrogate', '"\\ud800"', 'LONE_SURROGATE'),
    ('trailing', '{} x', 'TRAILING_DATA'),
    ('raw-control', '"a\u0001b"', 'CONTROL_CHARACTER'),
    ('deep', '[' * 70 + ']' * 70, 'DEPTH_LIMIT'),
]


def main():
    cases = []
    for cid, text in VALID:
        value = json.loads(text)
        c = canon(value)
        cases.append({'id': cid, 'input': text, 'canonical': c,
                      'sha256': hashlib.sha256(c.encode('utf-8')).hexdigest()})
    out = {'fixtureVersion': 1, 'profile': 'hb-canonical-1', 'valid': cases,
           'invalid': [{'id': i, 'input': t, 'error': e} for i, t, e in INVALID]}
    path = ROOT / 'Fixtures/game/canonical-json.v1.json'
    path.write_text(json.dumps(out, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(f'{len(cases)} valid + {len(INVALID)} invalid vectors -> {path.relative_to(ROOT)}')


if __name__ == '__main__':
    main()

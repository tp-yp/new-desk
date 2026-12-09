"""
Checks a built translation pack against the original models: writes how SentencePiece itself cuts sample
sentences (NewDesk's own cutting must match it; the C# smoke test compares) and prints the original
model's translations to compare with NewDesk's. Usage: python check_pack.py <pieces-json-out>
"""
import json
import sys

from transformers import MarianMTModel, MarianTokenizer

from make_pack import DIRECTIONS

SAMPLES = {
    "he-en": ["שלום, מה שלומך היום?", "הספר נמצא על השולחן בבית הכנסת.",
              "אני הולך ללמוד גמרא עם החברותא שלי בערב.", "מחיר: 25 ש\"ח (כולל מע\"מ) – 3/12/2026", "בְּרֵאשִׁית בָּרָא"],
    "en-he": ["Hello, how are you today?", "The quick brown fox jumps over the lazy dog.",
              "Please save the file before closing the window, otherwise your changes will be lost.",
              "Price: $25 (incl. VAT) — 03/12/2026", "Ünïcödé “quotes” and   spaces"],
}

pieces = {}
for direction, model in DIRECTIONS.items():
    tok = MarianTokenizer.from_pretrained(model)
    mt = MarianMTModel.from_pretrained(model)
    pieces[direction] = {s: tok.spm_source.encode(s, out_type=str) for s in SAMPLES[direction]}
    for s in SAMPLES[direction]:
        batch = tok([s], return_tensors="pt")
        greedy = tok.decode(mt.generate(**batch, num_beams=1, do_sample=False)[0], skip_special_tokens=True)
        beam = tok.decode(mt.generate(**batch)[0], skip_special_tokens=True)
        print(f"[{direction}] {s}\n  original greedy: {greedy}\n  original beam:   {beam}")
with open(sys.argv[1], "w", encoding="utf-8") as f:
    json.dump(pieces, f, ensure_ascii=False, indent=1)

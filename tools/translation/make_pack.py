"""
Builds NewDesk's offline translation pack (Hebrew <-> English) from the open Opus-MT models.

For each direction: exports the Marian model to ONNX (encoder + one decoder with a cache), shrinks the weights
to 8-bit, and writes the word pieces and the vocabulary as plain text, so NewDesk needs no Python and no
SentencePiece library. Usage: python make_pack.py <out-folder> [model-id-or-folder ...]
"""
import json
import os
import shutil
import sys
import tempfile

import sentencepiece.sentencepiece_model_pb2 as spm_pb2
from onnxruntime.quantization import QuantType, quantize_dynamic
from optimum.exporters.onnx import main_export
from transformers import AutoConfig

DIRECTIONS = {
    "he-en": "tiedeman/opus-mt-he-en",  # Helsinki-NLP has no base he-en; same author (Tiedemann), Apache-2.0
    "en-he": "Helsinki-NLP/opus-mt-en-he",
}

PIECE_TYPES = {1: "normal", 2: "unknown", 3: "control", 4: "user", 5: "unused", 6: "byte"}


def find(folder, name):
    for root, _, files in os.walk(folder):
        if name in files:
            return os.path.join(root, name)
    raise FileNotFoundError(name)


def write_pieces(spm_path, out_path):
    proto = spm_pb2.ModelProto()
    with open(spm_path, "rb") as f:
        proto.ParseFromString(f.read())
    if proto.trainer_spec.model_type != 1:  # 1 = UNIGRAM
        raise SystemExit(f"{spm_path}: only unigram SentencePiece models are supported")
    with open(out_path, "w", encoding="utf-8", newline="\n") as f:
        for p in proto.pieces:
            f.write(f"{p.piece}\t{p.score!r}\t{PIECE_TYPES.get(p.type, 'normal')}\n")
    return proto.normalizer_spec.name


def make(direction, model, out_root):
    out = os.path.join(out_root, direction)
    os.makedirs(out, exist_ok=True)
    work = tempfile.mkdtemp()
    try:
        main_export(model_name_or_path=model, output=work, task="text2text-generation-with-past")
        quantize_dynamic(find(work, "encoder_model.onnx"), os.path.join(out, "encoder.onnx"),
                         weight_type=QuantType.QInt8)
        quantize_dynamic(find(work, "decoder_model_merged.onnx"), os.path.join(out, "decoder.onnx"),
                         weight_type=QuantType.QInt8, extra_options={"EnableSubgraph": True})

        # Tokenizer files sit next to the exported model (optimum saves the tokenizer too).
        normalizer = write_pieces(find(work, "source.spm"), os.path.join(out, "source.tsv"))
        with open(find(work, "vocab.json"), encoding="utf-8") as f:
            vocab = json.load(f)
        by_id = sorted(vocab.items(), key=lambda kv: kv[1])
        if [i for _, i in by_id] != list(range(len(by_id))):
            raise SystemExit("vocabulary ids are not contiguous")
        with open(os.path.join(out, "vocab.txt"), "w", encoding="utf-8", newline="\n") as f:
            for token, _ in by_id:
                f.write(token.replace("\n", " ") + "\n")

        cfg = AutoConfig.from_pretrained(model)
        info = {
            "direction": direction,
            "model": model if not os.path.isdir(model) else os.path.basename(model.rstrip("/")),
            "decoder_start_token_id": cfg.decoder_start_token_id,
            "eos_token_id": cfg.eos_token_id,
            "pad_token_id": cfg.pad_token_id,
            "unk_token_id": vocab.get("<unk>", 1),
            "max_length": min(int(getattr(cfg, "max_length", 512) or 512), 512),
            "layers": cfg.decoder_layers,
            "heads": cfg.decoder_attention_heads,
            "head_size": cfg.d_model // cfg.decoder_attention_heads,
            "normalizer": normalizer,
        }
        with open(os.path.join(out, "pack.json"), "w", encoding="utf-8") as f:
            json.dump(info, f, indent=2)
        print(direction, info)
    finally:
        shutil.rmtree(work, ignore_errors=True)


def main():
    out_root = sys.argv[1]
    models = sys.argv[2:]
    directions = dict(zip(DIRECTIONS, models)) if models else DIRECTIONS
    for direction, model in directions.items():
        make(direction, model, out_root)
    with open(os.path.join(out_root, "translation.json"), "w", encoding="utf-8") as f:
        json.dump({"format": 1, "directions": list(directions)}, f, indent=2)


if __name__ == "__main__":
    main()

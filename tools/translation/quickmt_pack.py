"""
Builds NewDesk's translation pack from the QuickMT models (quickmt/quickmt-he-en, quickmt/quickmt-en-he, CC-BY-4.0):
pre-norm Transformer, 8 encoder layers, 2 decoder layers, 1024 wide (eole). The eole weights are rebuilt here as a
small PyTorch model and exported to two ONNX graphs with 8-bit weights:
  encoder.onnx  input_ids[1,S] -> the cross-attention keys and values of each decoder layer
  decoder.onnx  one step: token[1,1], step[1], the self-attention cache and the cross keys/values
                -> logits[1,V] and the grown cache
Then the result is checked against CTranslate2 running the original model (greedy, same pieces).
Usage: python quickmt_pack.py <out-folder>
"""
import json
import math
import os
import shutil
import sys
import tempfile

import numpy as np
import onnxruntime as ort
import sentencepiece as spm
import sentencepiece.sentencepiece_model_pb2 as spm_pb2
import torch
from huggingface_hub import hf_hub_download, snapshot_download
from onnxruntime.quantization import QuantType, quantize_dynamic
from safetensors.torch import load_file

DIRECTIONS = {"he-en": "quickmt/quickmt-he-en", "en-he": "quickmt/quickmt-en-he"}
PIECE_TYPES = {1: "normal", 2: "unknown", 3: "control", 4: "user", 5: "unused", 6: "byte"}
SAMPLES = {
    "he-en": ["שלום, מה שלומך היום?", "הספר נמצא על השולחן בבית הכנסת.", "אני הולך ללמוד גמרא עם החברותא שלי בערב.",
              "מחיר: 25 ש\"ח (כולל מע\"מ) – 3/12/2026", "שמור את הקובץ לפני שתסגור את החלון, אחרת השינויים יאבדו."],
    "en-he": ["Hello, how are you today?", "The quick brown fox jumps over the lazy dog.",
              "Please save the file before closing the window, otherwise your changes will be lost.",
              "Price: $25 (incl. VAT) — 03/12/2026", "Ünïcödé “quotes” and   spaces 😀"],
}


class QuickMT(torch.nn.Module):
    def __init__(self, w, cfg, activation):
        super().__init__()
        # Linear weights are kept already turned ([in, out]) so each MatMul reads a stored weight directly, which
        # is what the 8-bit step needs to find them; the output layer gets its own turned copy of the embeddings.
        self.w = {k: (v.float().t().contiguous() if v.dim() == 2 and "embeddings" not in k else v.float()) for k, v in w.items()}
        self.w["generator.weight_t"] = w["tgt_emb.embeddings.weight"].float().t().contiguous()
        m = cfg["model"]
        self.d = m["hidden_size"]
        self.heads = m["heads"]
        self.dk = self.d // self.heads
        self.enc_layers = m["encoder"]["layers"]
        self.dec_layers = m["decoder"]["layers"]
        self.eps = 1e-6
        self.act = torch.relu if activation == "relu" else torch.nn.functional.gelu
        for k, v in self.w.items():
            # As parameters, so the export writes them as stored weights (initializers), which the 8-bit step needs.
            self.register_parameter(k.replace(".", "_"), torch.nn.Parameter(v, requires_grad=False))

    def p(self, name):
        return getattr(self, name.replace(".", "_"))

    def ln(self, x, name):
        return torch.nn.functional.layer_norm(x, (self.d,), self.p(name + ".weight"), self.p(name + ".bias"), self.eps)

    def split(self, x):  # [1,T,D] -> [1,H,T,dk]
        return x.view(1, -1, self.heads, self.dk).transpose(1, 2)

    def attend(self, q, k, v, name):
        scores = torch.matmul(q / math.sqrt(self.dk), k.transpose(2, 3))
        out = torch.matmul(torch.softmax(scores, dim=-1), v).transpose(1, 2).reshape(1, -1, self.d)
        return torch.matmul(out, self.p(name + ".final_linear.weight"))

    def lin(self, x, name):
        return torch.matmul(x, self.p(name))

    def mlp(self, x, name):
        return self.lin(self.act(self.lin(x, name + ".gate_up_proj.weight")), name + ".down_proj.weight")

    def embed(self, ids, prefix, positions):
        emb = torch.nn.functional.embedding(ids, self.p(prefix + ".embeddings.weight")) * math.sqrt(self.d)
        pe = self.p(prefix + ".pe.pe")[:, 0, :]
        return emb + pe[positions].unsqueeze(0)

    def encode(self, input_ids):
        s = input_ids.shape[1]
        x = self.embed(input_ids, "src_emb", torch.arange(s))
        for i in range(self.enc_layers):
            n = f"encoder.transformer_layers.{i}"
            h = self.ln(x, n + ".input_layernorm")
            q = self.split(self.lin(h, n + ".self_attn.linear_query.weight"))
            k = self.split(self.lin(h, n + ".self_attn.linear_keys.weight"))
            v = self.split(self.lin(h, n + ".self_attn.linear_values.weight"))
            x = x + self.attend(q, k, v, n + ".self_attn")
            x = x + self.mlp(self.ln(x, n + ".post_attention_layernorm"), n + ".mlp")
        memory = self.ln(x, "encoder.layer_norm")
        cross = []
        for i in range(self.dec_layers):
            n = f"decoder.transformer_layers.{i}.context_attn"
            cross.append(self.split(self.lin(memory, n + ".linear_keys.weight")))
            cross.append(self.split(self.lin(memory, n + ".linear_values.weight")))
        return tuple(cross)

    def step(self, token, step, *cache):
        # cache: self k, self v for each layer, then cross k, cross v for each layer
        selfs, cross = cache[: 2 * self.dec_layers], cache[2 * self.dec_layers:]
        x = self.embed(token, "tgt_emb", step)
        grown = []
        for i in range(self.dec_layers):
            n = f"decoder.transformer_layers.{i}"
            h = self.ln(x, n + ".input_layernorm")
            q = self.split(self.lin(h, n + ".self_attn.linear_query.weight"))
            k = torch.cat([selfs[2 * i], self.split(self.lin(h, n + ".self_attn.linear_keys.weight"))], dim=2)
            v = torch.cat([selfs[2 * i + 1], self.split(self.lin(h, n + ".self_attn.linear_values.weight"))], dim=2)
            grown += [k, v]
            x = x + self.attend(q, k, v, n + ".self_attn")
            h = self.ln(x, n + ".precontext_layernorm")
            q = self.split(self.lin(h, n + ".context_attn.linear_query.weight"))
            x = x + self.attend(q, cross[2 * i], cross[2 * i + 1], n + ".context_attn")
            x = x + self.mlp(self.ln(x, n + ".post_attention_layernorm"), n + ".mlp")
        x = self.ln(x, "decoder.layer_norm")
        logits = torch.matmul(x[:, -1, :], self.p("generator.weight_t")) + self.p("generator.bias")
        return (logits, *grown)

    def greedy(self, ids, start, eos, max_steps):
        with torch.no_grad():
            cross = self.encode(torch.tensor([ids]))
            empty = torch.zeros(1, self.heads, 0, self.dk)
            selfs = [empty] * (2 * self.dec_layers)
            out, tok = [], start
            for t in range(max_steps):
                logits, *selfs = self.step(torch.tensor([[tok]]), torch.tensor([t]), *selfs, *cross)
                tok = int(logits[0].argmax())
                if tok == eos:
                    break
                out.append(tok)
            return out


class EncoderGraph(torch.nn.Module):
    def __init__(self, m):
        super().__init__()
        self.m = m

    def forward(self, input_ids):
        return self.m.encode(input_ids)


class StepGraph(torch.nn.Module):
    def __init__(self, m):
        super().__init__()
        self.m = m

    def forward(self, token, step, *cache):
        return self.m.step(token, step, *cache)


def write_pieces(spm_path, out_path):
    proto = spm_pb2.ModelProto()
    with open(spm_path, "rb") as f:
        proto.ParseFromString(f.read())
    kind = {1: "unigram", 2: "bpe"}.get(proto.trainer_spec.model_type)
    if kind is None:
        raise SystemExit(f"{spm_path}: unsupported SentencePiece model type {proto.trainer_spec.model_type}")
    with open(out_path, "w", encoding="utf-8", newline="\n") as f:
        for p in proto.pieces:
            f.write(f"{p.piece}\t{p.score!r}\t{PIECE_TYPES.get(p.type, 'normal')}\n")
    n = proto.normalizer_spec
    return kind, proto.trainer_spec.byte_fallback, n.name, n.add_dummy_prefix, n.remove_extra_whitespaces


def make(direction, repo, out_root, pieces_check):
    out = os.path.join(out_root, direction)
    os.makedirs(out, exist_ok=True)
    root = snapshot_download(repo, allow_patterns=["eole-model/*", "*.json", "*.spm.model", "model.bin"])
    cfg = json.load(open(os.path.join(root, "eole-model", "config.json"), encoding="utf-8"))
    vocab = json.load(open(os.path.join(root, "eole-model", "vocab.json"), encoding="utf-8"))
    weights = load_file(os.path.join(root, "eole-model", "model.00.safetensors"))
    src_vocab, tgt_vocab = vocab["src"], vocab["tgt"]
    src_ids = {t: i for i, t in enumerate(src_vocab)}
    start, eos = tgt_vocab.index("<s>"), tgt_vocab.index("</s>")
    unk = src_vocab.index("<unk>")

    src_spm = os.path.join(root, "src.spm.model")
    sp = spm.SentencePieceProcessor(model_file=src_spm)
    kind, byte_fallback, normalizer, dummy_prefix, remove_spaces = write_pieces(src_spm, os.path.join(out, "source.tsv"))
    print(direction, "pieces:", kind, "byte_fallback:", byte_fallback, normalizer, dummy_prefix, remove_spaces)

    # CTranslate2 on the original model is the reference; pick the activation that matches it.
    import ctranslate2
    ct2 = ctranslate2.Translator(root, device="cpu", compute_type="float32")
    tgt_sp = spm.SentencePieceProcessor(model_file=os.path.join(root, "tgt.spm.model"))
    refs = {}
    for s in SAMPLES[direction]:
        pieces = sp.encode(s, out_type=str)
        r = ct2.translate_batch([pieces], beam_size=1, max_decoding_length=256)[0].hypotheses[0]
        rb = ct2.translate_batch([pieces], beam_size=4, max_decoding_length=256)[0].hypotheses[0]
        refs[s] = (pieces, r)
        print(f"[{direction}] {s}\n  ct2 greedy: {tgt_sp.decode(r)}\n  ct2 beam4:  {tgt_sp.decode(rb)}")
    pieces_check[direction] = {s: p for s, (p, _) in refs.items()}

    chosen = None
    for activation in ("relu", "gelu"):
        model = QuickMT(weights, cfg, activation).eval()
        same = 0
        for s, (pieces, r) in refs.items():
            ids = [src_ids.get(p, unk) for p in pieces]
            got = [tgt_vocab[i] for i in model.greedy(ids, start, eos, 256)]
            same += got == r
            if got != r:
                print(f"  {activation} differs: {' '.join(got)}\n  ct2:            {' '.join(r)}")
        print(direction, activation, f"{same}/{len(refs)} match CTranslate2")
        if same >= len(refs) - 1:
            chosen = activation
            break
    if chosen is None:
        raise SystemExit("the rebuilt model does not match CTranslate2")

    work = tempfile.mkdtemp()
    try:
        L, H, dk = model.dec_layers, model.heads, model.dk
        cross_names = [f"cross.{i}.{kv}" for i in range(L) for kv in ("key", "value")]
        torch.onnx.export(EncoderGraph(model), (torch.tensor([[5, 6, 7]]),), os.path.join(work, "encoder.onnx"),
                          input_names=["input_ids"], output_names=cross_names,
                          dynamic_axes={"input_ids": {1: "source"}, **{n: {2: "source"} for n in cross_names}},
                          opset_version=17, dynamo=False)
        past_names = [f"past.{i}.{kv}" for i in range(L) for kv in ("key", "value")]
        present_names = [f"present.{i}.{kv}" for i in range(L) for kv in ("key", "value")]
        empty = torch.zeros(1, H, 2, dk)
        cross = torch.zeros(1, H, 3, dk)
        torch.onnx.export(StepGraph(model), (torch.tensor([[2]]), torch.tensor([2]), *([empty] * (2 * L)), *([cross] * (2 * L))),
                          os.path.join(work, "decoder.onnx"),
                          input_names=["token", "step", *past_names, *cross_names],
                          output_names=["logits", *present_names],
                          dynamic_axes={**{n: {2: "past"} for n in past_names}, **{n: {2: "source"} for n in cross_names},
                                        **{n: {2: "length"} for n in present_names}},
                          opset_version=17, dynamo=False)
        for name in ("encoder", "decoder"):
            quantize_dynamic(os.path.join(work, f"{name}.onnx"), os.path.join(out, f"{name}.onnx"),
                             weight_type=QuantType.QInt8, op_types_to_quantize=["MatMul", "Gather"])
    finally:
        shutil.rmtree(work, ignore_errors=True)

    with open(os.path.join(out, "vocab.txt"), "w", encoding="utf-8", newline="\n") as f:
        for t in tgt_vocab:
            f.write(t.replace("\n", " ") + "\n")
    with open(os.path.join(out, "source-vocab.txt"), "w", encoding="utf-8", newline="\n") as f:
        for t in src_vocab:
            f.write(t.replace("\n", " ") + "\n")
    info = {
        "kind": "quickmt", "direction": direction, "model": repo, "license": "CC-BY-4.0",
        "decoder_start_token_id": start, "eos_token_id": eos, "pad_token_id": tgt_vocab.index("<blank>"),
        "unk_token_id": unk, "max_length": 256, "layers": L, "heads": H, "head_size": dk,
        "pieces": kind, "byte_fallback": bool(byte_fallback), "normalizer": normalizer,
    }
    with open(os.path.join(out, "pack.json"), "w", encoding="utf-8") as f:
        json.dump(info, f, indent=2)

    # The 8-bit graphs, run the way NewDesk runs them, against CTranslate2.
    enc = ort.InferenceSession(os.path.join(out, "encoder.onnx"))
    dec = ort.InferenceSession(os.path.join(out, "decoder.onnx"))
    for s, (pieces, r) in refs.items():
        ids = np.array([[src_ids.get(p, unk) for p in pieces]], dtype=np.int64)
        crosses = enc.run(None, {"input_ids": ids})
        past = [np.zeros((1, H, 0, dk), np.float32)] * (2 * L)
        tok, out_ids = start, []
        for t in range(256):
            feeds = {"token": np.array([[tok]], np.int64), "step": np.array([t], np.int64)}
            feeds.update(dict(zip(past_names, past)))
            feeds.update(dict(zip(cross_names, crosses)))
            logits, *past = dec.run(None, feeds)
            tok = int(logits[0].argmax())
            if tok == eos:
                break
            out_ids.append(tok)
        print(f"  int8: {tgt_sp.decode([tgt_vocab[i] for i in out_ids])}")
    print(direction, info)


def main():
    out_root = sys.argv[1]
    pieces_check = {}
    for direction, repo in DIRECTIONS.items():
        make(direction, repo, out_root, pieces_check)
    with open(os.path.join(out_root, "translation.json"), "w", encoding="utf-8") as f:
        json.dump({"format": 2, "engine": "quickmt", "directions": list(DIRECTIONS)}, f, indent=2)
    with open(sys.argv[2] if len(sys.argv) > 2 else os.path.join(out_root, "..", "pieces.json"), "w", encoding="utf-8") as f:
        json.dump(pieces_check, f, ensure_ascii=False, indent=1)


if __name__ == "__main__":
    main()

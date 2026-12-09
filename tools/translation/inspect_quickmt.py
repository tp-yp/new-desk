"""Prints the layout of a QuickMT (eole) model: its config and every weight's name and shape."""
import json
import sys

from huggingface_hub import hf_hub_download
from safetensors import safe_open

repo = sys.argv[1]
config = hf_hub_download(repo, "eole-model/config.json")
print(open(config, encoding="utf-8").read())
weights = hf_hub_download(repo, "eole-model/model.00.safetensors")
with safe_open(weights, "pt") as f:
    for key in f.keys():
        t = f.get_slice(key)
        print(key, t.get_shape(), t.get_dtype())
vocab = hf_hub_download(repo, "eole-model/vocab.json")
v = json.load(open(vocab, encoding="utf-8"))
print({k: (type(x).__name__, len(x), x[:12] if isinstance(x, list) else None) for k, x in v.items()})
for name in ("config.json",):
    print(open(hf_hub_download(repo, name), encoding="utf-8").read())

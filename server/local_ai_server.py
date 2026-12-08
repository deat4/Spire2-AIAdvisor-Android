"""In-process local TCP inference server for STS2 AlphaDefectAdvisor on Android Termux."""
import base64
import json
import os
import socket
import sys
import threading
import traceback
from contextlib import redirect_stdout
from pathlib import Path
from time import perf_counter

HOST = "127.0.0.1"
PORT = int(os.environ.get("STS2_AI_PORT", "18765"))
BASE_DIR = Path(__file__).resolve().parent
MODELS_DIR = BASE_DIR / "spirenet" / "models"
MANIFEST = MODELS_DIR / "SHA256SUMS"

sys.path.insert(0, str(BASE_DIR))
sys.path.insert(0, str(BASE_DIR / "spirenet"))

os.environ.setdefault("OMP_WAIT_POLICY", "PASSIVE")
os.environ.setdefault("KMP_BLOCKTIME", "0")
os.environ["ADVISOR_SPIRENET_MANIFEST"] = MANIFEST.read_text(encoding="utf-8")

import numpy as np
import torch
from policy import Policy

torch.set_num_threads(min(4, os.cpu_count() or 1))
torch.set_num_interop_threads(1)

CHAR_CHECKPOINTS: dict[str, str] = {}
for p in MODELS_DIR.glob("*.pt"):
    CHAR_CHECKPOINTS[p.name.split("-", 1)[0].upper()] = str(p)

_LOCK = threading.Lock()
_ACTIVE_KEY = None
_ACTIVE_NET = None


def handle_request(req: dict) -> dict:
    global _ACTIVE_KEY, _ACTIVE_NET
    with _LOCK:
        with redirect_stdout(sys.stderr):
            character = req["character"]
            family = req.get("family", "spirenet")
            operation = req.get("op", "legacy")
            if operation not in ("prepare", "infer", "legacy"):
                raise ValueError("Unknown worker operation: " + str(operation))
            if family != "spirenet":
                raise ValueError("Phone local server only supports spirenet family, got: " + str(family))
            key = (family, character, req.get("model", ""))
            configured_threads = req.get("threads", 0)
            if not isinstance(configured_threads, int) or configured_threads < 0:
                configured_threads = 0
            automatic = 2 if character == "IRONCLAD" else 4
            threads = min(os.cpu_count() or 1, configured_threads or automatic)
            if torch.get_num_threads() != threads:
                torch.set_num_threads(threads)
            measure = bool(req.get("measure", False))
            load_ms = 0.0
            if operation == "infer" and _ACTIVE_KEY != key:
                raise ValueError("Requested model is not loaded")
            if _ACTIVE_KEY != key:
                _ACTIVE_KEY, _ACTIVE_NET = None, None
                t0 = perf_counter()
                ckpt = req.get("checkpoint") or CHAR_CHECKPOINTS.get(character.upper())
                _ACTIVE_NET = Policy(character, checkpoint_path=ckpt)
                _ACTIVE_KEY = key
                load_ms = (perf_counter() - t0) * 1000.0
                print(f"[LocalAI] Loaded {character} in {load_ms:.1f} ms (threads={threads})", file=sys.stderr, flush=True)
            if operation == "prepare":
                return {
                    "ready": True,
                    "family": family,
                    "character": character,
                    "model": key[2],
                    "loadMs": load_ms,
                }
            frame = base64.b64decode(req["frame"])
            t1 = perf_counter()
            probs, win = _ACTIVE_NET.evaluate(frame)
            infer_ms = (perf_counter() - t1) * 1000.0
            out = {
                "p": probs,
                "threads": torch.get_num_threads(),
                "inferMs": infer_ms,
            }
            if win is not None:
                out["win"] = win
            if measure:
                out["loadMs"] = load_ms
            return out


def handle_client(conn: socket.socket, addr: tuple[str, int]) -> None:
    print(f"[LocalAI] Game connected from {addr[0]}:{addr[1]}", flush=True)
    try:
        rfile = conn.makefile("r", encoding="utf-8", newline="\n")
        wfile = conn.makefile("w", encoding="utf-8", newline="\n")
        for line in rfile:
            line = line.strip()
            if not line:
                continue
            try:
                req = json.loads(line)
                reply = handle_request(req)
            except Exception:
                reply = {"error": traceback.format_exc()}
                print(reply["error"], file=sys.stderr, flush=True)
            wfile.write(json.dumps(reply, ensure_ascii=False) + "\n")
            wfile.flush()
    except Exception as ex:
        print(f"[LocalAI] Client {addr} closed: {ex}", flush=True)
    finally:
        try:
            conn.close()
        except Exception:
            pass


def main() -> None:
    print(f"[LocalAI] PyTorch {torch.__version__} | {len(CHAR_CHECKPOINTS)} SpireNet v2.2 models ready", flush=True)
    srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind((HOST, PORT))
    srv.listen(8)
    print(f"[LocalAI] Listening on {HOST}:{PORT} (in-process, fast!) — switch to Slay the Spire 2!", flush=True)
    while True:
        conn, addr = srv.accept()
        conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        threading.Thread(target=handle_client, args=(conn, addr), daemon=True).start()


if __name__ == "__main__":
    main()

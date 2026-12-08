"""PC-side TCP bridge server for Android STS2 AlphaDefectAdvisor -> local SpireNet worker.py.

Usage:
    python pc_ai_server.py --mod-dir "D:\\steam\\steamapps\\common\\Slay the Spire 2\\mods\\AlphaDefectAdvisor" --port 18765
"""
import argparse
import json
import os
import socket
import subprocess
import sys
import threading
from pathlib import Path


class WorkerPool:
    def __init__(self, mod_dir: Path) -> None:
        self.mod_dir = mod_dir
        self.models_dir = mod_dir / "spirenet" / "models"
        self.manifest = self.models_dir / "SHA256SUMS"
        self.worker_py = mod_dir / "worker.py"
        self.char_checkpoints: dict[str, Path] = {}
        for p in self.models_dir.glob("*.pt"):
            self.char_checkpoints[p.name.split("-", 1)[0].upper()] = p
        self._lock = threading.Lock()
        self._proc: subprocess.Popen[str] | None = None

    def _ensure(self) -> subprocess.Popen[str]:
        if self._proc is None or self._proc.poll() is not None:
            env = os.environ.copy()
            env["PYTHONIOENCODING"] = "utf-8"
            env["ADVISOR_SPIRENET_MANIFEST"] = self.manifest.read_text(encoding="utf-8")
            self._proc = subprocess.Popen(
                [sys.executable, "-B", "-u", str(self.worker_py)],
                cwd=str(self.mod_dir),
                stdin=subprocess.PIPE,
                stdout=subprocess.PIPE,
                stderr=sys.stderr,
                text=True,
                encoding="utf-8",
                bufsize=1,
                env=env,
            )
            print(f"[PhoneAIServer] Started worker.py (pid={self._proc.pid})", flush=True)
        return self._proc

    def exchange(self, line: str) -> str:
        with self._lock:
            req = json.loads(line)
            if req.get("op") == "prepare" and req.get("family", "spirenet") == "spirenet":
                ch = str(req.get("character", "")).upper()
                if not req.get("checkpoint") and ch in self.char_checkpoints:
                    req["checkpoint"] = str(self.char_checkpoints[ch])
                    line = json.dumps(req, ensure_ascii=False)
            proc = self._ensure()
            assert proc.stdin is not None and proc.stdout is not None
            proc.stdin.write(line.rstrip("\r\n") + "\n")
            proc.stdin.flush()
            reply = proc.stdout.readline()
            if not reply:
                raise RuntimeError("worker.py exited unexpectedly")
            return reply.rstrip("\r\n")


def handle_client(pool: WorkerPool, conn: socket.socket, addr: tuple[str, int]) -> None:
    print(f"[PhoneAIServer] Phone connected from {addr[0]}:{addr[1]}", flush=True)
    try:
        rfile = conn.makefile("r", encoding="utf-8", newline="\n")
        wfile = conn.makefile("w", encoding="utf-8", newline="\n")
        for line in rfile:
            line = line.strip()
            if not line:
                continue
            try:
                reply = pool.exchange(line)
            except Exception as ex:
                reply = json.dumps({"error": str(ex)}, ensure_ascii=False)
            wfile.write(reply + "\n")
            wfile.flush()
    except Exception as ex:
        print(f"[PhoneAIServer] Client {addr} disconnected: {ex}", flush=True)
    finally:
        try:
            conn.close()
        except Exception:
            pass


def main() -> None:
    ap = argparse.ArgumentParser(description="PC TCP bridge for Android STS2 AIAdvisor")
    ap.add_argument(
        "--mod-dir",
        type=Path,
        default=Path(os.environ.get("STS2_AI_MOD_DIR", ".")),
        help="Path to PC mods/AlphaDefectAdvisor directory containing worker.py and spirenet/models",
    )
    ap.add_argument("--host", default="0.0.0.0")
    ap.add_argument("--port", type=int, default=int(os.environ.get("STS2_AI_PORT", "18765")))
    args = ap.parse_args()

    pool = WorkerPool(args.mod_dir.resolve())
    print(f"[PhoneAIServer] Loaded {len(pool.char_checkpoints)} SpireNet models from {pool.models_dir}", flush=True)
    srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind((args.host, args.port))
    srv.listen(8)
    print(f"[PhoneAIServer] Listening on {args.host}:{args.port} (ready for phone!)", flush=True)
    while True:
        conn, addr = srv.accept()
        conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        threading.Thread(target=handle_client, args=(pool, conn, addr), daemon=True).start()


if __name__ == "__main__":
    main()

# Qwen3-ASR-GGUF local helper for Yuyi.
# Run with the prepared Python runtime that contains qwen_asr_gguf,
# onnxruntime, llama.cpp DLLs, numpy and scipy.
import argparse
import io
import json
import math
import os
import sys
import threading
import wave
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

import numpy as np
from scipy.signal import resample_poly

# The runtime may be installed in a read-only directory. Tell the Qwen package
# not to open its bundled logs/latest.log file.
os.environ["YUYI_QWEN3_ASR_NO_LOG"] = "1"

# Multiprocessing on Windows imports this module in worker processes. Keep imports
# side-effect free; the engine starts only from main().
from qwen_asr_gguf.inference.asr import QwenASREngine
from qwen_asr_gguf.inference.schema import ASREngineConfig


LANGUAGE_ALIASES = {
    "en": "English",
    "zh": "Chinese",
    "zh-cn": "Chinese",
    "zh-tw": "Chinese",
    "simplified chinese": "Chinese",
    "traditional chinese": "Chinese",
    "ja": "Japanese",
    "ko": "Korean",
    "fr": "French",
    "de": "German",
    "es": "Spanish",
    "ru": "Russian",
    "pt": "Portuguese",
    "it": "Italian",
    "auto": None,
    "": None,
}


def language_for(value: str | None):
    if value is None:
        return None
    return LANGUAGE_ALIASES.get(value.strip().lower(), value.strip())


def decode_wav(data: bytes):
    with wave.open(io.BytesIO(data), "rb") as wav:
        channels = wav.getnchannels()
        sample_rate = wav.getframerate()
        width = wav.getsampwidth()
        raw = wav.readframes(wav.getnframes())
    if width != 2:
        raise ValueError("只支持 16-bit PCM WAV")
    audio = np.frombuffer(raw, dtype="<i2").astype(np.float32) / 32768.0
    if channels > 1:
        audio = audio.reshape(-1, channels).mean(axis=1)
    if sample_rate != 16000:
        g = math.gcd(sample_rate, 16000)
        audio = resample_poly(audio, 16000 // g, sample_rate // g).astype(np.float32)
    return audio


class State:
    def __init__(self, engine, language: str | None, lock: threading.Lock):
        self.engine = engine
        self.language = language
        self.lock = lock


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    state: State | None = None

    def log_message(self, fmt, *args):
        return

    def _send(self, status: int, payload: dict):
        body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if urlparse(self.path).path == "/health":
            self._send(200, {"ok": True})
        else:
            self._send(404, {"error": "not found"})

    def do_POST(self):
        parsed = urlparse(self.path)
        if parsed.path != "/transcribe":
            self._send(404, {"error": "not found"})
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if length <= 0 or length > 64 * 1024 * 1024:
                self._send(400, {"error": "invalid audio length"})
                return
            data = self.rfile.read(length)
            audio = decode_wav(data)
            code = parse_qs(parsed.query).get("language", [None])[0]
            language = language_for(code) if code is not None else self.state.language
            with self.state.lock:
                result = self.state.engine.asr(
                    audio=audio,
                    context="",
                    language=language,
                    chunk_size_sec=40.0,
                    memory_chunks=1,
                    temperature=0.4,
                    rollback_num=5,
                )
            self._send(200, {"text": result.text or ""})
        except Exception as ex:
            print("qwen3-asr transcribe error: " + str(ex), flush=True)
            try:
                self._send(500, {"error": str(ex)})
            except Exception:
                pass


def make_engine(model_dir: str, use_dml: bool):
    return QwenASREngine(ASREngineConfig(
        model_dir=model_dir,
        use_dml=use_dml,
        verbose=False,
        enable_aligner=False,
    ))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--model", required=True)
    parser.add_argument("--port", type=int, required=True)
    parser.add_argument("--language", default="English")
    parser.add_argument("--no-dml", action="store_true")
    args = parser.parse_args()

    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

    if not os.path.isdir(args.model):
        raise SystemExit("模型文件夹不存在：" + args.model)
    print(f"loading Qwen3-ASR-GGUF model from {args.model}", flush=True)
    use_dml = not args.no_dml
    try:
        engine = make_engine(args.model, use_dml)
    except Exception as dml_error:
        if not use_dml:
            raise
        print("DirectML initialization failed, falling back to CPU: " + str(dml_error), flush=True)
        engine = make_engine(args.model, False)
    Handler.state = State(engine, language_for(args.language), threading.Lock())
    server = ThreadingHTTPServer(("127.0.0.1", args.port), Handler)
    print(f"qwen3-asr ready on 127.0.0.1:{args.port} dml={use_dml}", flush=True)
    try:
        server.serve_forever()
    finally:
        try:
            engine.shutdown()
        except Exception:
            pass


if __name__ == "__main__":
    main()

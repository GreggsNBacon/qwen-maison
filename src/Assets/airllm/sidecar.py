"""maison AirLLM sidecar: serves a big model through Ollama's wire format on 127.0.0.1.

Endpoints (same shapes maison already reads from Ollama):
  POST /api/chat    NDJSON stream: {"message":{"content"|"thinking"},"done":bool,...}
  GET  /api/tags    {"models":[{"name":...}]}
  POST /api/show    {"model_info":{"general.architecture":"x","x.context_length":N}}
  GET  /maison/status  {"state","model","message"}
One model at a time, one request at a time. Stops itself after --idle minutes with no request.
--stub answers with canned text and imports no torch (used by maison's self-test).
"""
import argparse
import json
import os
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

ARGS = None
STATE = {"state": "idle", "model": "", "message": ""}   # idle | splitting | loading | ready | error
LOCK = threading.Lock()          # one generation at a time
LAST_USED = [time.time()]
MODEL = {"name": None, "obj": None}


def status(state, message="", model=None):
    STATE["state"] = state
    STATE["message"] = message
    if model is not None:
        STATE["model"] = model
    sys.stderr.write("[state] %s %s\n" % (state, message))
    sys.stderr.flush()


def load_model(name):
    """Loads (and, the first time, splits into layer shards) the HF repo or folder `name`."""
    if MODEL["name"] == name and MODEL["obj"] is not None:
        return MODEL["obj"]
    status("loading", "Loading %s. The first time this splits the model into layers, which can take a long while." % name, name)
    from airllm import AutoModel  # imported late: slow, and absent in --stub
    kwargs = {"max_seq_len": ARGS.max_seq_len}
    if ARGS.compression in ("4bit", "8bit"):
        kwargs["compression"] = ARGS.compression
    if ARGS.shards:
        kwargs["layer_shards_saving_path"] = ARGS.shards
    obj = AutoModel.from_pretrained(name, **kwargs)
    MODEL["name"], MODEL["obj"] = name, obj
    status("ready", "", name)
    return obj


def render_prompt(model, messages):
    tok = model.tokenizer
    msgs = [{"role": m.get("role", "user"), "content": m.get("content", "")} for m in messages]
    try:
        return tok.apply_chat_template(msgs, tokenize=False, add_generation_prompt=True)
    except Exception:
        text = "".join("%s: %s\n" % (m["role"], m["content"]) for m in msgs)
        return text + "assistant:"


class ThinkSplitter:
    """Routes text between <think> and </think> to 'thinking', the rest to 'content'."""
    def __init__(self):
        self.buf, self.thinking = "", False

    def feed(self, text, final=False):
        self.buf += text
        out = []
        while True:
            tag = "</think>" if self.thinking else "<think>"
            i = self.buf.find(tag)
            if i >= 0:
                if i: out.append(("thinking" if self.thinking else "content", self.buf[:i]))
                self.buf = self.buf[i + len(tag):]
                self.thinking = not self.thinking
                continue
            keep = 0 if final else max((k for k in range(1, len(tag)) if self.buf.endswith(tag[:k])), default=0)
            emit = self.buf[:len(self.buf) - keep]
            if emit: out.append(("thinking" if self.thinking else "content", emit))
            self.buf = self.buf[len(self.buf) - keep:]
            return out


def stream_real(model, messages, options, cancelled):
    """Yields text pieces. Uses the HF streamer; falls back to one final chunk if streaming isn't available."""
    import torch
    from transformers import StoppingCriteria, StoppingCriteriaList, TextIteratorStreamer
    prompt = render_prompt(model, messages)
    ids = model.tokenizer(prompt, return_tensors="pt", return_attention_mask=False, truncation=True,
                          max_length=ARGS.max_seq_len)["input_ids"]
    prompt_tokens = int(ids.shape[1])
    max_new = int(options.get("num_predict") or 512)
    max_new = max(1, min(max_new if max_new > 0 else 512, max(1, ARGS.max_seq_len - prompt_tokens)))

    class Stop(StoppingCriteria):
        def __call__(self, input_ids, scores, **kw):
            return cancelled()

    result = {"tokens": 0, "error": None}
    streamer = TextIteratorStreamer(model.tokenizer, skip_prompt=True, skip_special_tokens=True)

    def run():
        try:
            out = model.generate(ids.to(model.running_device), max_new_tokens=max_new, use_cache=True,
                                 return_dict_in_generate=True, streamer=streamer,
                                 stopping_criteria=StoppingCriteriaList([Stop()]))
            result["tokens"] = int(out.sequences.shape[1]) - prompt_tokens
        except Exception as e:  # surfaced to the caller below
            result["error"] = e
            streamer.end()

    t = threading.Thread(target=run, daemon=True)
    t.start()
    got = False
    for piece in streamer:
        got = True
        yield piece, None
    t.join()
    if result["error"] is not None:
        raise result["error"]
    yield None, {"prompt": prompt_tokens, "reply": result["tokens"]}


def stream_stub(messages, options, cancelled):
    last = next((m.get("content", "") for m in reversed(messages) if m.get("role") == "user"), "")
    reply = "<think>stub thinking</think>stub reply to: " + last[:40]
    for i in range(0, len(reply), 6):
        if cancelled(): break
        time.sleep(0.01)
        yield reply[i:i + 6], None
    yield None, {"prompt": max(1, len(last) // 4), "reply": max(1, len(reply) // 4)}


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *a):
        pass

    def _json(self, code, obj):
        body = json.dumps(obj).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def _body(self):
        # .NET sends JSON bodies chunked (no Content-Length), so read both forms.
        if "chunked" in (self.headers.get("Transfer-Encoding") or "").lower():
            data = b""
            while True:
                size = int(self.rfile.readline().split(b";")[0].strip() or b"0", 16)
                if size == 0:
                    while self.rfile.readline() not in (b"\r\n", b"\n", b""):   # trailers, then the final blank line
                        pass
                    break
                data += self.rfile.read(size)
                self.rfile.readline()
        else:
            data = self.rfile.read(int(self.headers.get("Content-Length") or 0))
        return json.loads(data or b"{}")

    def do_GET(self):
        LAST_USED[0] = time.time()
        if self.path.startswith("/api/tags"):
            names = [MODEL["name"]] if MODEL["name"] else ([STATE["model"]] if STATE["model"] else [])
            self._json(200, {"models": [{"name": n, "model": n} for n in names]})
        elif self.path.startswith("/maison/status"):
            self._json(200, STATE)
        else:
            self._json(404, {"error": "not found"})

    def do_POST(self):
        LAST_USED[0] = time.time()
        try:
            req = self._body()
        except Exception:
            return self._json(400, {"error": "bad json"})
        if self.path.startswith("/api/show"):
            arch = "airllm"
            return self._json(200, {"details": {"family": arch}, "capabilities": ["completion"],
                                    "model_info": {"general.architecture": arch, arch + ".context_length": ARGS.max_seq_len}})
        if self.path.startswith("/api/chat"):
            return self._chat(req)
        self._json(404, {"error": "not found"})

    def _chat(self, req):
        name = req.get("model") or ""
        messages = req.get("messages") or []
        options = req.get("options") or {}
        stream = req.get("stream", True) is not False
        broken = [False]

        def cancelled():
            return broken[0]

        def send(obj):
            line = (json.dumps(obj) + "\n").encode()
            try:
                if stream:
                    self.wfile.write(("%x\r\n" % len(line)).encode() + line + b"\r\n")
                    self.wfile.flush()
            except Exception:
                broken[0] = True

        if stream:
            self.send_response(200)
            self.send_header("Content-Type", "application/x-ndjson")
            self.send_header("Transfer-Encoding", "chunked")
            self.end_headers()
        collected = {"content": "", "thinking": ""}
        usage = {"prompt": 0, "reply": 0}
        err = None
        with LOCK:
            try:
                if ARGS.stub:
                    pieces = stream_stub(messages, options, cancelled)
                else:
                    holder = {}
                    th = threading.Thread(target=lambda: holder.setdefault("m", self._safe_load(name, holder)), daemon=True)
                    th.start()
                    while th.is_alive():          # keep the connection warm while a long split/load runs
                        th.join(5)
                        if th.is_alive(): send({"message": {"role": "assistant", "content": ""}, "done": False})
                    if "err" in holder: raise holder["err"]
                    pieces = stream_real(holder["m"], messages, options, cancelled)
                split = ThinkSplitter()
                for text, final in pieces:
                    if final is not None:
                        usage = final
                        break
                    for kind, t in split.feed(text):
                        collected[kind] += t
                        send({"model": name, "message": {"role": "assistant", kind: t}, "done": False})
                for kind, t in split.feed("", final=True):
                    collected[kind] += t
                    send({"model": name, "message": {"role": "assistant", kind: t}, "done": False})
            except Exception as e:
                err = e
                status("error", "%s: %s" % (type(e).__name__, e))
        LAST_USED[0] = time.time()
        if err is not None:
            if stream:
                send({"error": "%s: %s" % (type(err).__name__, err)})
                self._end_chunks()
            else:
                self._json(500, {"error": "%s: %s" % (type(err).__name__, err)})
            return
        done = {"model": name, "message": {"role": "assistant", "content": ""}, "done": True,
                "prompt_eval_count": usage["prompt"], "eval_count": usage["reply"]}
        if stream:
            send(done)
            self._end_chunks()
        else:
            done["message"] = {"role": "assistant", "content": collected["content"]}
            if collected["thinking"]: done["message"]["thinking"] = collected["thinking"]
            self._json(200, done)

    def _safe_load(self, name, holder):
        try:
            return load_model(name)
        except Exception as e:
            holder["err"] = e
            status("error", "%s: %s" % (type(e).__name__, e))
            return None

    def _end_chunks(self):
        try:
            self.wfile.write(b"0\r\n\r\n")
            self.wfile.flush()
        except Exception:
            pass


def idle_watch(server):
    while True:
        time.sleep(15)
        if ARGS.idle > 0 and time.time() - LAST_USED[0] > ARGS.idle * 60 and not LOCK.locked():
            sys.stderr.write("[idle] stopping\n")
            os._exit(0)


def main():
    global ARGS
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, required=True)
    ap.add_argument("--idle", type=float, default=10)
    ap.add_argument("--max-seq-len", type=int, default=4096)
    ap.add_argument("--compression", default="")
    ap.add_argument("--shards", default="")
    ap.add_argument("--stub", action="store_true")
    ARGS = ap.parse_args()
    server = ThreadingHTTPServer(("127.0.0.1", ARGS.port), Handler)
    server.daemon_threads = True
    status("idle", "stub" if ARGS.stub else "")
    threading.Thread(target=idle_watch, args=(server,), daemon=True).start()
    server.serve_forever()


if __name__ == "__main__":
    main()

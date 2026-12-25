"""Authenticated front door for a model running on this PC.

Ollama and LM Studio have no login, so never expose them directly. This listens on localhost only,
checks a secret key and forwards one kind of request. Publish it through an https tunnel.
Uses only the Python standard library.
"""
import argparse, hmac, http.client, json, os, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlparse

MAX_BYTES = 400_000

def make_handler(key: str, upstream: str, model: str, per_minute: int):
    target, busy, hits, lock = urlparse(upstream), threading.BoundedSemaphore(1), [], threading.Lock()

    class Handler(BaseHTTPRequestHandler):
        server_version, sys_version = "gateway", ""

        def reply(self, status: int, body: dict, **headers):
            data = json.dumps(body).encode()
            self.send_response(status)
            for k, v in {"content-type": "application/json", "content-length": str(len(data)), **headers}.items():
                self.send_header(k.replace("_", "-"), v)
            self.end_headers()
            self.wfile.write(data)

        def do_POST(self):
            sent = self.headers.get("authorization", "")
            if not hmac.compare_digest(sent.encode(), f"Bearer {key}".encode()):
                time.sleep(0.5)
                return self.reply(401, {"error": "unauthorised"})
            if self.path != "/v1/chat/completions":
                return self.reply(404, {"error": "not found"})
            size = int(self.headers.get("content-length") or 0)
            if not 0 < size <= MAX_BYTES:
                return self.reply(413, {"error": "too large"})
            try:
                body = json.loads(self.rfile.read(size))
                messages = body["messages"]
            except (ValueError, KeyError, TypeError):
                return self.reply(400, {"error": "bad request"})
            with lock:
                now = time.time()
                hits[:] = [t for t in hits if t > now - 60]
                if len(hits) >= per_minute:
                    return self.reply(429, {"error": "busy"}, retry_after="30")
                hits.append(now)
            if not busy.acquire(timeout=90):
                return self.reply(429, {"error": "busy"}, retry_after="30")
            try:  # only known fields go through, and the model is fixed here
                safe = {"model": model, "messages": messages, "temperature": 0, "stream": False}
                if "response_format" in body:
                    safe["response_format"] = body["response_format"]
                c = http.client.HTTPConnection(target.hostname, target.port or 80, timeout=170)
                c.request("POST", target.path.rstrip("/") + "/chat/completions", json.dumps(safe), {"content-type": "application/json"})
                r = c.getresponse()
                data = r.read()
                self.send_response(r.status)
                self.send_header("content-type", "application/json")
                self.send_header("content-length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)
            except OSError:
                self.reply(502, {"error": "the model isn't running"})
            finally:
                busy.release()

        def do_GET(self):
            self.reply(200, {"ok": True}) if self.path == "/health" else self.reply(404, {"error": "not found"})

        def log_message(self, *_):  # answers and keys are never logged
            print(time.strftime("%H:%M:%S"), self.command, self.path.split("?")[0])

    return Handler

def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--model", required=True)
    p.add_argument("--upstream", default="http://127.0.0.1:11434/v1")
    p.add_argument("--port", type=int, default=8787)
    p.add_argument("--per-minute", type=int, default=30)
    a = p.parse_args()
    key = os.environ.get("REVISE_GATEWAY_KEY", "")
    if len(key) < 32:
        raise SystemExit("Set REVISE_GATEWAY_KEY to a random secret of at least 32 characters first.")
    print(f"Listening on http://127.0.0.1:{a.port}. Point an https tunnel here.")
    ThreadingHTTPServer(("127.0.0.1", a.port), make_handler(key, a.upstream, a.model, a.per_minute)).serve_forever()

if __name__ == "__main__":
    main()

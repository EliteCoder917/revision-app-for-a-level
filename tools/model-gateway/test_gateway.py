import json, threading, urllib.error, urllib.request
from http.server import BaseHTTPRequestHandler, HTTPServer
from gateway import ThreadingHTTPServer, make_handler

KEY = "k" * 40

def serve(cls, handler):
    s = cls(("127.0.0.1", 0), handler)
    threading.Thread(target=s.serve_forever, daemon=True).start()
    return s, f"http://127.0.0.1:{s.server_port}"

def call(url, body=None, key=KEY):
    r = urllib.request.Request(url, json.dumps(body).encode() if body is not None else None, {"authorization": f"Bearer {key}", "content-type": "application/json"})
    try:
        with urllib.request.urlopen(r, timeout=10) as x:
            return x.status, json.load(x)
    except urllib.error.HTTPError as e:
        return e.code, json.load(e)

def test_gateway_checks_key_path_fields_and_rate():
    seen = []
    class Model(BaseHTTPRequestHandler):
        def do_POST(self):
            seen.append(json.loads(self.rfile.read(int(self.headers["content-length"]))))
            b = b'{"choices":[]}'
            self.send_response(200); self.send_header("content-length", str(len(b))); self.end_headers(); self.wfile.write(b)
        def log_message(self, *_): pass
    _, up = serve(HTTPServer, Model)
    _, url = serve(ThreadingHTTPServer, make_handler(KEY, up + "/v1", "fixed-model", 2))
    ask = {"model": "other", "messages": [{"role": "user", "content": "hi"}], "tools": ["x"]}
    assert call(url + "/v1/chat/completions", ask, "wrong")[0] == 401
    assert call(url + "/api/tags", ask)[0] == 404
    assert call(url + "/v1/chat/completions", {})[0] == 400
    assert call(url + "/v1/chat/completions", ask)[0] == 200
    assert seen[0]["model"] == "fixed-model" and "tools" not in seen[0]
    call(url + "/v1/chat/completions", ask)
    assert call(url + "/v1/chat/completions", ask)[0] == 429

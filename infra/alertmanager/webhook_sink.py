"""A minimal webhook receiver for the Alertmanager simulation. Standard library only.

  POST /alerts   Alertmanager notification payload; each alert is logged as one JSON line (so it lands in Loki with the
                 rest of the logs) and kept in memory
  GET  /alerts   the notifications received so far, newest last (the verification script reads this)
  GET  /health   liveness

It exists to prove the alert chain end to end (rule fires -> Alertmanager -> receiver) without needing a real mailbox or chat
workspace. It is not for production: it keeps the last 200 notifications in memory and has no authentication.
"""
import json
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

RECEIVED = []
LIMIT = 200


class Handler(BaseHTTPRequestHandler):
    def _send(self, status, body=b"", content_type="application/json"):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path == "/health":
            self._send(200, b"ok", "text/plain")
        elif self.path == "/alerts":
            self._send(200, json.dumps(RECEIVED).encode())
        else:
            self._send(404)

    def do_POST(self):
        if self.path != "/alerts":
            self._send(404)
            return
        length = int(self.headers.get("Content-Length", "0"))
        try:
            payload = json.loads(self.rfile.read(length) or b"{}")
        except json.JSONDecodeError:
            self._send(400)
            return
        for alert in payload.get("alerts", []):
            entry = {
                "status": alert.get("status"),
                "alertname": alert.get("labels", {}).get("alertname"),
                "job": alert.get("labels", {}).get("job"),
                "queue": alert.get("labels", {}).get("queue"),
                "severity": alert.get("labels", {}).get("severity"),
                "summary": alert.get("annotations", {}).get("summary"),
                "startsAt": alert.get("startsAt"),
                "endsAt": alert.get("endsAt"),
            }
            RECEIVED.append(entry)
            print(json.dumps({"event": "alert-notification", **entry}), flush=True)
        del RECEIVED[:-LIMIT]
        self._send(200, b"{}")

    def log_message(self, *_):
        pass  # one line per alert (above) is the log; per-request access lines would just be noise


if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 8080
    ThreadingHTTPServer(("0.0.0.0", port), Handler).serve_forever()

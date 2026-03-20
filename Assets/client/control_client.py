import json
import socket
import threading
import time
from typing import Callable, Optional


class ControlConnectionManager:
    def __init__(self, log: Callable[[str], None], set_status: Optional[Callable[[str], None]] = None):
        self._log = log
        self._set_status = set_status
        self._lock = threading.Lock()
        self._sock = None
        self._reader = None
        self._writer = None
        self._target = None
        self._req_seq = 0

    def is_connected(self):
        with self._lock:
            return self._sock is not None

    def is_connected_to(self, ip, port):
        with self._lock:
            return self._sock is not None and self._target == (ip, port)

    def next_request_id(self):
        with self._lock:
            self._req_seq += 1
            return f"py-{self._req_seq:06d}"

    def close(self):
        with self._lock:
            self._close_locked()

    def ensure_connected(self, ip, port, timeout_s=20):
        with self._lock:
            self._ensure_connected_locked(ip, port, timeout_s=timeout_s)

    def send_request(self, ip, port, payload, retries=2):
        last_error = None
        with self._lock:
            for attempt in range(retries):
                try:
                    self._ensure_connected_locked(ip, port)
                    req_id = payload.get("req_id", "n/a")
                    self._log(f"➡️ 发送[{req_id}] attempt={attempt + 1}")
                    self._writer.write(json.dumps(payload, ensure_ascii=False) + "\n")
                    self._writer.flush()
                    wait_start = time.perf_counter()
                    self._log(f"⏳ 等待回包[{req_id}] ...")
                    raw = self._reader.readline()
                    if not raw:
                        raise ConnectionError("control socket closed by server")
                    raw = raw.strip().lstrip("\ufeff")
                    self._log(f"📥 控制回包原文: {raw}")
                    elapsed_ms = int((time.perf_counter() - wait_start) * 1000)
                    data = json.loads(raw) if raw else {}
                    self._log(
                        f"✅ 回包解析完成[{req_id}], wait={elapsed_ms}ms, type={data.get('type', 'n/a')}, "
                        f"ok={data.get('ok')}, status={data.get('status', 'n/a')}, error_code={data.get('error_code', 'n/a')}"
                    )
                    return data
                except Exception as ex:
                    last_error = ex
                    self._log(f"⚠️ 控制长连接异常，准备重连: {ex} (attempt={attempt + 1})")
                    self._close_locked()
                    if self._set_status is not None:
                        self._set_status("连接异常")
        raise last_error

    def poll_action_status(self, ip, port, action_id, timeout_s=12.0, interval_s=0.12):
        deadline = time.time() + timeout_s
        while time.time() < deadline:
            req_id = self.next_request_id()
            payload = {
                "type": "get_action_status",
                "req_id": req_id,
                "action_id": action_id,
                "client_ms": int(time.time() * 1000),
            }
            resp = self.send_request(ip, port, payload)
            status = str(resp.get("status", "unknown"))
            if status in ("done", "failed"):
                self._log(f"✅ action[{action_id}] 状态={status}")
                return resp
            time.sleep(interval_s)

        self._log(f"⚠️ action[{action_id}] 等待超时")
        return {
            "ok": False,
            "status": "failed",
            "error": "action_timeout",
            "error_code": "E_ACTION_TIMEOUT",
            "action_id": action_id,
        }

    def _ensure_connected_locked(self, ip, port, timeout_s=20):
        target = (ip, port)
        if self._sock is not None and self._target == target:
            return

        self._close_locked()
        sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        sock.settimeout(timeout_s)
        sock.connect(target)
        self._reader = sock.makefile("r", encoding="utf-8", newline="\n")
        self._writer = sock.makefile("w", encoding="utf-8", newline="\n")
        self._sock = sock
        self._target = target
        self._log(f"🔌 控制长连接已建立: {ip}:{port}")

    def _close_locked(self):
        for obj in (self._reader, self._writer, self._sock):
            if obj is None:
                continue
            try:
                obj.close()
            except Exception:
                pass
        self._reader = None
        self._writer = None
        self._sock = None
        self._target = None

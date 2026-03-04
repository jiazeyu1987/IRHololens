#!/usr/bin/env python3
import json
import socket
import time


def send_cmd(reader, writer, payload):
    writer.write(json.dumps(payload, ensure_ascii=False) + "\n")
    writer.flush()
    line = reader.readline()
    if not line:
        raise RuntimeError("socket closed by server")
    return json.loads(line.strip().lstrip("\ufeff"))


def main():
    ip = "127.0.0.1"
    port = 9100
    req = 0

    def mk(cmd, **kwargs):
        nonlocal req
        req += 1
        d = {"type": cmd, "req_id": f"smoke-{req:05d}", "action_id": f"smoke-{req:05d}", "client_ms": int(time.time() * 1000)}
        d.update(kwargs)
        return d

    sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    sock.settimeout(15)
    sock.connect((ip, port))
    reader = sock.makefile("r", encoding="utf-8", newline="\n")
    writer = sock.makefile("w", encoding="utf-8", newline="\n")

    try:
        for cmd in ("get_capabilities", "get_error_codes", "get_health", "get_required_points", "get_points", "get_models", "get_register_quality"):
            resp = send_cmd(reader, writer, mk(cmd))
            print(cmd, resp.get("ok"), resp.get("status"), resp.get("error_code"))

        resp = send_cmd(reader, writer, mk("move_probe_up", step_mm=1.0, move_frame="world"))
        print("move_probe_up", resp)

        action_id = resp.get("action_id")
        if resp.get("status") == "queued" and action_id:
            deadline = time.time() + 5
            while time.time() < deadline:
                poll = send_cmd(reader, writer, mk("get_action_status", action_id=action_id))
                if poll.get("status") in ("done", "failed"):
                    print("action_status", poll)
                    break
                time.sleep(0.1)

        resp = send_cmd(reader, writer, mk("get_probe_state"))
        print("get_probe_state", resp.get("ok"), resp.get("display_x"), resp.get("display_y"), resp.get("display_z"))
    finally:
        try:
            writer.close()
            reader.close()
        except Exception:
            pass
        sock.close()


if __name__ == "__main__":
    main()

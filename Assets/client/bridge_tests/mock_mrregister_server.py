#!/usr/bin/env python3
import argparse
import json
import math
import select
import socket
import sys
import time
from typing import Dict


def now_ms() -> int:
    return int(time.time() * 1000.0)


def matrix_with_translation_mm(x: float, y: float, z: float):
    return [
        [1.0, 0.0, 0.0, float(x)],
        [0.0, 1.0, 0.0, float(y)],
        [0.0, 0.0, 1.0, float(z)],
        [0.0, 0.0, 0.0, 1.0],
    ]


def send_json(sock: socket.socket, payload: Dict):
    data = (json.dumps(payload, ensure_ascii=False) + "\n").encode("utf-8")
    sock.sendall(data)


def write_summary(path: str, counts: Dict, exit_code: int, message: str):
    if not path:
        return
    payload = {
        "timestamp_unix_ms": now_ms(),
        "passed": exit_code == 0,
        "exit_code": int(exit_code),
        "message": str(message),
        "counts": counts,
    }
    try:
        with open(path, "w", encoding="utf-8") as f:
            json.dump(payload, f, ensure_ascii=False, indent=2)
            f.write("\n")
    except OSError as ex:
        print(f"[WARN] failed to write summary json: {ex}")


def main():
    parser = argparse.ArgumentParser(description="Mock MRRegister bridge server for Unity smoke tests.")
    parser.add_argument("--host", default="0.0.0.0")
    parser.add_argument("--port", type=int, default=18944)
    parser.add_argument("--duration", type=float, default=20.0)
    parser.add_argument("--hz", type=float, default=20.0)
    parser.add_argument("--wait-client-timeout", type=float, default=10.0)
    parser.add_argument("--allow-no-client", action="store_true")
    parser.add_argument("--summary-json", default="")
    args = parser.parse_args()

    counts = {
        "devicepose": 0,
        "heartbeat": 0,
        "command": 0,
        "unknown": 0,
        "connections": 0,
        "acks_sent": 0,
        "transform_sent": 0,
        "systemstate_sent": 0,
    }

    server = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    server.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    server.bind((args.host, args.port))
    server.listen(5)
    server.setblocking(False)

    print(f"[INFO] Mock MRRegister server listening on {args.host}:{args.port}")
    start = time.time()
    deadline = start + max(1.0, float(args.duration))
    wait_client_deadline = start + max(1.0, float(args.wait_client_timeout))

    clients: Dict[socket.socket, Dict] = {}
    frame_interval = 1.0 / max(1.0, float(args.hz))

    def finish(exit_code: int, message: str):
        write_summary(args.summary_json, counts, exit_code, message)
        return exit_code

    try:
        while time.time() < deadline:
            read_list = [server] + list(clients.keys())
            readable, _, errored = select.select(read_list, [], read_list, 0.05)

            for sock in readable:
                if sock is server:
                    c, addr = server.accept()
                    c.setblocking(False)
                    clients[c] = {
                        "addr": addr,
                        "buffer": b"",
                        "stream_enabled": False,
                        "frame_id": 0,
                        "last_frame_ts": 0.0,
                        "last_state_ts": 0.0,
                        "last_device_pose_ts_ms": 0,
                    }
                    counts["connections"] += 1
                    print(f"[INFO] client connected: {addr[0]}:{addr[1]}")
                    continue

                state = clients.get(sock)
                if state is None:
                    continue
                try:
                    chunk = sock.recv(4096)
                except BlockingIOError:
                    continue
                except OSError:
                    chunk = b""

                if not chunk:
                    print(f"[INFO] client disconnected: {state['addr'][0]}:{state['addr'][1]}")
                    clients.pop(sock, None)
                    try:
                        sock.close()
                    except OSError:
                        pass
                    continue

                state["buffer"] += chunk
                while b"\n" in state["buffer"]:
                    line, rest = state["buffer"].split(b"\n", 1)
                    state["buffer"] = rest
                    text = line.decode("utf-8", errors="ignore").strip()
                    if not text:
                        continue

                    try:
                        msg = json.loads(text)
                    except json.JSONDecodeError:
                        counts["unknown"] += 1
                        continue

                    mtype = str(msg.get("type", "")).strip().lower()
                    if mtype == "devicepose":
                        counts["devicepose"] += 1
                        state["last_device_pose_ts_ms"] = int(msg.get("timestamp_unix_ms", now_ms()))
                    elif mtype == "heartbeat":
                        counts["heartbeat"] += 1
                        hb = {
                            "type": "Heartbeat",
                            "timestamp_unix_ms": now_ms(),
                            "source": "MRRegister",
                            "session_id": "mock-session",
                        }
                        send_json(sock, hb)
                    elif mtype == "command":
                        counts["command"] += 1
                        cmd = str(msg.get("cmd", "")).strip().lower()
                        if cmd in ("start_stream", "start"):
                            state["stream_enabled"] = True
                        elif cmd in ("stop_stream", "stop"):
                            state["stream_enabled"] = False
                        elif cmd in ("pause", "pause_stream"):
                            state["stream_enabled"] = False
                        elif cmd in ("resume", "resume_stream"):
                            state["stream_enabled"] = True

                        ack = {
                            "type": "Ack",
                            "timestamp_unix_ms": now_ms(),
                            "cmd_id": msg.get("cmd_id", ""),
                            "accepted": True,
                            "message": "ok",
                        }
                        send_json(sock, ack)
                        counts["acks_sent"] += 1
                    else:
                        counts["unknown"] += 1

            for sock in errored:
                clients.pop(sock, None)
                try:
                    sock.close()
                except OSError:
                    pass

            # If no client arrives in timeout window, fail early unless explicitly allowed.
            if not clients and counts["connections"] == 0 and time.time() > wait_client_deadline:
                if args.allow_no_client:
                    print("[WARN] no client connected within timeout; exiting by --allow-no-client")
                    break
                print("[FAIL] no Unity client connected within timeout.")
                print("       Start Unity Play mode with MRBridgeClient autoConnect enabled, then rerun.")
                return finish(3, "no Unity client connected within timeout")

            # Periodic outbound frames/state
            for sock, state in list(clients.items()):
                now_t = time.time()
                if now_t - state["last_state_ts"] >= 1.0:
                    state["last_state_ts"] = now_t
                    sys_state = {
                        "type": "SystemState",
                        "timestamp_unix_ms": now_ms(),
                        "state": "RUNNING" if state["stream_enabled"] else "IDLE",
                        "streaming_enabled": bool(state["stream_enabled"]),
                        "watchdog_enabled": True,
                        "client_count": len(clients),
                        "target_hz": int(args.hz),
                        "effective_hz": float(args.hz) if state["stream_enabled"] else 0.0,
                        "latency_p95_ms": 10.0,
                        "watchdog_reaction_ms": -1.0,
                    }
                    try:
                        send_json(sock, sys_state)
                        counts["systemstate_sent"] += 1
                    except OSError:
                        clients.pop(sock, None)
                        continue

                if not state["stream_enabled"]:
                    continue
                if now_t - state["last_frame_ts"] < frame_interval:
                    continue
                state["last_frame_ts"] = now_t
                state["frame_id"] += 1
                fid = state["frame_id"]
                x = 30.0 * math.sin(fid * 0.1)
                y = 0.0
                z = 1200.0 + 20.0 * math.cos(fid * 0.1)
                latency = max(0, now_ms() - int(state["last_device_pose_ts_ms"])) if state["last_device_pose_ts_ms"] else 0

                frame = {
                    "type": "TransformFrame",
                    "timestamp_unix_ms": now_ms(),
                    "frame_id": fid,
                    "coord_from": "MAIN_WORLD",
                    "coord_to": "HMD_WORLD",
                    "source_node_id": "mock-node",
                    "source_node_name": "MockNode",
                    "path": ["MAIN_WORLD", "HMD_WORLD"],
                    "matrix4x4": matrix_with_translation_mm(x, y, z),
                    "conversion_matrix4x4": matrix_with_translation_mm(0, 0, 0),
                    "translation_mm": [x, y, z],
                    "input_to_output_latency_ms": float(latency),
                }
                try:
                    send_json(sock, frame)
                    counts["transform_sent"] += 1
                except OSError:
                    clients.pop(sock, None)
                    continue

        # Summary and pass/fail
        print("[INFO] summary:")
        print(json.dumps(counts, ensure_ascii=False, indent=2))

        if counts["connections"] <= 0 and not args.allow_no_client:
            print("[FAIL] no client connected.")
            return finish(3, "no client connected")
        if counts["connections"] > 0:
            if counts["devicepose"] <= 0:
                print("[FAIL] no DevicePose received from Unity.")
                return finish(4, "no DevicePose received from Unity")
            if counts["heartbeat"] <= 0:
                print("[FAIL] no Heartbeat received from Unity.")
                return finish(5, "no Heartbeat received from Unity")
            if counts["command"] <= 0:
                print("[WARN] no Command received (start_stream).")
        print("[PASS] bridge smoke test passed.")
        return finish(0, "bridge smoke test passed")
    finally:
        for c in list(clients.keys()):
            try:
                c.close()
            except OSError:
                pass
        try:
            server.close()
        except OSError:
            pass


if __name__ == "__main__":
    sys.exit(main())

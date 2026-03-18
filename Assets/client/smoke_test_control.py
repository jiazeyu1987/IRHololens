#!/usr/bin/env python3
import argparse
import json
import socket
import sys
import time


def send_cmd(reader, writer, payload):
    writer.write(json.dumps(payload, ensure_ascii=False) + "\n")
    writer.flush()
    line = reader.readline()
    if not line:
        raise RuntimeError("socket closed by server")
    return json.loads(line.strip().lstrip("\ufeff"))


def poll_action(reader, writer, mk, response, timeout_s=6.0):
    action_id = response.get("action_id")
    if response.get("status") != "queued" or not action_id:
        return response
    deadline = time.time() + timeout_s
    while time.time() < deadline:
        poll = send_cmd(reader, writer, mk("get_action_status", action_id=action_id))
        if poll.get("status") in ("done", "failed"):
            return poll
        time.sleep(0.1)
    return {"ok": False, "status": "failed", "error": "action_timeout", "action_id": action_id}


def main():
    parser = argparse.ArgumentParser(description="HoloLens Control API smoke test")
    parser.add_argument("--ip", default="127.0.0.1", help="Server IP")
    parser.add_argument("--port", type=int, default=9100, help="Control port")
    parser.add_argument("--head-tool-id", default="", help="Optional head tool identifier")
    parser.add_argument("--head-poll-seconds", type=float, default=2.0, help="Head tracking poll duration")
    parser.add_argument("--run-icp-tms", action="store_true", help="Run step14/18 related ICP/TMS smoke commands")
    parser.add_argument("--enable-mock", action="store_true", help="Enable mock mode before optional ICP/TMS checks")
    parser.add_argument("--icp-iterations", type=int, default=20, help="icp_refine iterations")
    parser.add_argument("--icp-max-corr-mm", type=float, default=20.0, help="icp_refine max correspondence distance (mm)")
    parser.add_argument("--target-name", default="F3", help="tms_treat target point name")
    parser.add_argument("--position-threshold-mm", type=float, default=5.0, help="tms_treat position threshold (mm)")
    parser.add_argument("--angle-threshold-deg", type=float, default=10.0, help="tms_treat angle threshold (deg)")
    args = parser.parse_args()

    ip = args.ip
    port = args.port
    req = 0

    def mk(cmd, **kwargs):
        nonlocal req
        req += 1
        d = {"type": cmd, "req_id": f"smoke-{req:05d}", "action_id": f"smoke-{req:05d}", "client_ms": int(time.time() * 1000)}
        d.update(kwargs)
        return d

    sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    sock.settimeout(15)
    try:
        sock.connect((ip, port))
    except OSError as ex:
        print(f"connect failed: {ip}:{port} -> {ex}")
        print("Please start Unity ModelReceiverServer and verify control port 9100 is reachable.")
        sys.exit(2)
    reader = sock.makefile("r", encoding="utf-8", newline="\n")
    writer = sock.makefile("w", encoding="utf-8", newline="\n")

    failed = False
    try:
        base_cmds = (
            "get_capabilities",
            "get_error_codes",
            "get_health",
            "get_required_points",
            "get_points",
            "get_models",
            "get_register_quality",
        )
        caps = None
        model_names = set()
        for cmd in base_cmds:
            resp = send_cmd(reader, writer, mk(cmd))
            print(cmd, resp.get("ok"), resp.get("status"), resp.get("error_code"))
            if cmd == "get_capabilities":
                caps = resp
            if cmd == "get_models":
                for m in resp.get("models", []):
                    name = ""
                    if isinstance(m, dict):
                        name = str(m.get("name", "")).strip().lower()
                    else:
                        name = str(m).strip().lower()
                    if name:
                        model_names.add(name)
            if not resp.get("ok", False):
                failed = True

        resp = send_cmd(reader, writer, mk("move_probe_up", step_mm=1.0, move_frame="world"))
        resp = poll_action(reader, writer, mk, resp)
        print("move_probe_up", resp.get("ok"), resp.get("status"), resp.get("error_code"), resp.get("error"))
        if not resp.get("ok", False):
            failed = True

        probe_resp = send_cmd(reader, writer, mk("get_probe_state"))
        print(
            "get_probe_state",
            probe_resp.get("ok"),
            probe_resp.get("display_x"),
            probe_resp.get("display_y"),
            probe_resp.get("display_z"),
        )
        if not probe_resp.get("ok", False):
            failed = True

        supported = set()
        if isinstance(caps, dict):
            supported = set(caps.get("commands", []))

        if args.enable_mock and "set_mock_mode" in supported:
            mock_resp = send_cmd(reader, writer, mk("set_mock_mode", mock_enabled=True))
            print(
                "set_mock_mode",
                mock_resp.get("ok"),
                mock_resp.get("mock_mode_enabled"),
                mock_resp.get("error_code"),
                mock_resp.get("error"),
            )
            if not mock_resp.get("ok", False):
                failed = True

        head_cmds = {
            "bind_head_reference",
            "start_head_tracking",
            "stop_head_tracking",
            "get_head_tracking_state",
        }
        if head_cmds.issubset(supported):
            extra = {
                "include_mark": True,
                "include_skin": True,
                "include_brain": True,
                "include_mask": True,
            }
            if args.head_tool_id.strip():
                extra["head_tool_id"] = args.head_tool_id.strip()

            bind_resp = send_cmd(reader, writer, mk("bind_head_reference", **extra))
            bind_resp = poll_action(reader, writer, mk, bind_resp)
            print(
                "bind_head_reference",
                bind_resp.get("ok"),
                bind_resp.get("status"),
                bind_resp.get("error_code"),
                bind_resp.get("error"),
            )
            if not bind_resp.get("ok", False):
                failed = True

            state_resp = send_cmd(reader, writer, mk("get_head_tracking_state"))
            print(
                "get_head_tracking_state",
                state_resp.get("ok"),
                state_resp.get("head_reference_bound"),
                state_resp.get("head_tracking_enabled"),
                state_resp.get("tracked_child_count"),
                state_resp.get("applied_update_count"),
            )
            if not state_resp.get("ok", False):
                failed = True

            start_resp = send_cmd(reader, writer, mk("start_head_tracking", **extra))
            start_resp = poll_action(reader, writer, mk, start_resp)
            print(
                "start_head_tracking",
                start_resp.get("ok"),
                start_resp.get("head_tracking_enabled"),
                start_resp.get("error_code"),
                start_resp.get("error"),
            )
            if not start_resp.get("ok", False):
                failed = True

            deadline = time.time() + max(0.1, float(args.head_poll_seconds))
            while time.time() < deadline:
                poll = send_cmd(reader, writer, mk("get_head_tracking_state"))
                print(
                    "head_tracking_poll",
                    poll.get("ok"),
                    poll.get("head_tracking_enabled"),
                    poll.get("tracked_child_alive_count"),
                    poll.get("applied_update_count"),
                )
                time.sleep(0.3)

            stop_resp = send_cmd(reader, writer, mk("stop_head_tracking"))
            stop_resp = poll_action(reader, writer, mk, stop_resp)
            print(
                "stop_head_tracking",
                stop_resp.get("ok"),
                stop_resp.get("head_tracking_enabled"),
                stop_resp.get("error_code"),
                stop_resp.get("error"),
            )
            if not stop_resp.get("ok", False):
                failed = True
        else:
            missing = sorted(head_cmds.difference(supported))
            print("head_tracking", "SKIP", f"missing_commands={missing}")

        if args.run_icp_tms:
            icp_cmds = {"icp_refine", "get_icp_quality"}
            tms_cmds = {"tms_treat", "get_tms_state"}

            if not icp_cmds.issubset(supported):
                missing = sorted(icp_cmds.difference(supported))
                print("icp_refine", "SKIP", f"missing_commands={missing}")
            else:
                reg_models = {"skin", "brain", "brainmodel", "mask", "brainmask", "brain_mask", "mark", "marker", "mark_points"}
                has_reg_models = bool(reg_models.intersection(model_names))
                if not has_reg_models:
                    print("icp_refine", "SKIP", "reason=no_registration_models_loaded")
                else:
                    icp_resp = send_cmd(
                        reader,
                        writer,
                        mk(
                            "icp_refine",
                            icp_iterations=int(args.icp_iterations),
                            icp_max_corr_mm=float(args.icp_max_corr_mm),
                        ),
                    )
                    icp_resp = poll_action(reader, writer, mk, icp_resp, timeout_s=12.0)
                    print(
                        "icp_refine",
                        icp_resp.get("ok"),
                        icp_resp.get("icp_ok"),
                        icp_resp.get("message"),
                        icp_resp.get("used_points"),
                        icp_resp.get("rms_error_m"),
                    )
                    # transport成功，但业务失败(如点云不足)不直接判死；由quality回包确认
                    if not icp_resp.get("ok", False):
                        failed = True

                    icp_q = send_cmd(reader, writer, mk("get_icp_quality"))
                    print(
                        "get_icp_quality",
                        icp_q.get("ok"),
                        icp_q.get("icp_ok"),
                        icp_q.get("message"),
                        icp_q.get("used_points"),
                        icp_q.get("rms_error_m"),
                    )
                    if not icp_q.get("ok", False):
                        failed = True

            if not tms_cmds.issubset(supported):
                missing = sorted(tms_cmds.difference(supported))
                print("tms_treat", "SKIP", f"missing_commands={missing}")
            else:
                tms_resp = send_cmd(
                    reader,
                    writer,
                    mk(
                        "tms_treat",
                        target_name=str(args.target_name),
                        position_threshold_mm=float(args.position_threshold_mm),
                        angle_threshold_deg=float(args.angle_threshold_deg),
                    ),
                )
                # tms_treat 可能同步返回，不需要action轮询
                print(
                    "tms_treat",
                    tms_resp.get("ok"),
                    tms_resp.get("tms_ready"),
                    tms_resp.get("tms_triggered"),
                    tms_resp.get("message"),
                    tms_resp.get("position_error_mm"),
                    tms_resp.get("angle_error_deg"),
                )
                if not tms_resp.get("ok", False):
                    failed = True

                tms_state = send_cmd(reader, writer, mk("get_tms_state"))
                print(
                    "get_tms_state",
                    tms_state.get("ok"),
                    tms_state.get("tms_ready"),
                    tms_state.get("tms_triggered"),
                    tms_state.get("message"),
                    tms_state.get("position_error_mm"),
                    tms_state.get("angle_error_deg"),
                )
                if not tms_state.get("ok", False):
                    failed = True
    finally:
        try:
            writer.close()
            reader.close()
        except Exception:
            pass
        sock.close()

    if failed:
        sys.exit(2)


if __name__ == "__main__":
    main()

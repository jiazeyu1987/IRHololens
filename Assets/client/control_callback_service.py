import json
from datetime import datetime

from app_protocol import SenderAppProtocol


class ControlCallbackService:
    def __init__(self, app: SenderAppProtocol):
        object.__setattr__(self, "app", app)

    def __getattr__(self, name):
        return getattr(self.app, name)

    def __setattr__(self, name, value):
        if name == "app":
            object.__setattr__(self, name, value)
            return
        setattr(self.app, name, value)

    def on_add_point_success(self, response=None):
        if not response:
            self.control_log("ℹ️ add_point 已发送，但服务端未返回坐标。请确认HoloLens已部署新版服务端。")
            self.request_points_snapshot()
            return
        if not response.get("ok", False):
            self.control_log("⚠️ add_point 服务端返回失败")
            return
        if response.get("queued"):
            target = self.marker_count + 1
            self.control_log(f"ℹ️ add_point 已入队，等待控制点数达到 {target}")
            self.poll_points_until(target_count=target, mode="at_least")
            return
        self.request_points_snapshot()

    def on_remove_point_success(self, response=None):
        if not response:
            self.control_log("ℹ️ remove_point 已发送，但服务端未返回回包。")
            self.request_points_snapshot()
            return
        if not response.get("ok", False):
            self.control_log("⚠️ remove_point 服务端返回失败")
            return
        if response.get("queued"):
            target = max(0, self.marker_count - 1)
            self.control_log(f"ℹ️ remove_point 已入队，等待控制点数降至 {target}")
            self.poll_points_until(target_count=target, mode="at_most")
            return
        self.request_points_snapshot()

    def request_points_snapshot(self, success_callback=None):
        cb = success_callback or self.on_get_points_success
        self.send_control_command("get_points", success_callback=cb)

    def poll_points_until(self, target_count, mode="at_least", retries=12, delay_ms=120):
        def _check(response=None):
            if not response or not response.get("ok", False):
                if retries <= 0:
                    self.control_log("⚠️ 点数轮询失败，回包异常")
                    self.request_points_snapshot()
                    return
                self.root.after(delay_ms, lambda: self.poll_points_until(target_count, mode, retries - 1, delay_ms))
                return

            self.on_get_points_success(response)
            current = int(response.get("count", len(response.get("points", []))))
            if mode == "at_least":
                reached = current >= target_count
            else:
                reached = current <= target_count

            if reached:
                self.control_log(f"✅ 点数已达目标: current={current}, target={target_count}")
                return

            if retries <= 0:
                self.control_log(f"⚠️ 点数轮询超时: current={current}, target={target_count}")
                return

            self.root.after(delay_ms, lambda: self.poll_points_until(target_count, mode, retries - 1, delay_ms))

        self.request_points_snapshot(success_callback=_check)

    def request_required_points(self):
        self.send_control_command("get_required_points", success_callback=self.on_get_required_points_success)

    def request_models_snapshot(self):
        self.send_control_command("get_model_children", success_callback=self.on_get_models_success)

    def request_register_quality(self, success_callback=None):
        cb = success_callback or self.on_get_register_quality_success
        self.send_control_command("get_register_quality", success_callback=cb)

    def build_head_tracking_payload(self):
        payload = {
            "include_mark": bool(self.head_track_include_mark_var.get()),
            "include_skin": bool(self.head_track_include_skin_var.get()),
            "include_brain": bool(self.head_track_include_brain_var.get()),
            "include_mask": bool(self.head_track_include_mask_var.get()),
        }
        head_tool_id = self.head_tool_id_var.get().strip()
        if head_tool_id:
            payload["head_tool_id"] = head_tool_id
        return payload

    def bind_head_reference(self):
        self.send_control_command(
            "bind_head_reference",
            success_callback=self.on_bind_head_reference_success,
            extra_payload=self.build_head_tracking_payload()
        )

    def start_head_tracking(self):
        self.send_control_command(
            "start_head_tracking",
            success_callback=self.on_start_head_tracking_success,
            extra_payload=self.build_head_tracking_payload()
        )

    def stop_head_tracking(self):
        self.send_control_command(
            "stop_head_tracking",
            success_callback=self.on_stop_head_tracking_success
        )

    def request_head_tracking_state(self):
        self.send_control_command(
            "get_head_tracking_state",
            success_callback=self.on_get_head_tracking_state_success
        )

    def _render_head_tracking_state(self, response, source, emit_log=True):
        if not response:
            if emit_log:
                self.control_log(f"⚠️ {source} 未收到回包")
            return
        if not response.get("ok", False):
            if emit_log:
                self.control_log(f"⚠️ {source} 失败: {response.get('error', 'unknown')}")
            return

        bound = self._coerce_bool(response.get("head_reference_bound", False), False)
        enabled = self._coerce_bool(response.get("head_tracking_enabled", False), False)
        self.head_reference_bound = bound
        self.head_tracking_enabled = enabled
        tool = str(
            response.get("head_tool_identifier", "")
            or response.get("head_tool_object", "")
        ).strip()
        tracked_models = response.get("tracked_models", [])
        if isinstance(tracked_models, list):
            tracked_models_text = ",".join(str(x) for x in tracked_models) if tracked_models else "-"
        else:
            tracked_models_text = str(tracked_models)
        child_count = int(response.get("tracked_child_alive_count", response.get("tracked_child_count", 0)) or 0)
        applied_count = int(response.get("applied_update_count", response.get("head_tracking_applied_count", 0)) or 0)
        mode = "运行中" if enabled else ("已绑定" if bound else "未绑定")

        self.head_tracking_state_var.set(
            f"头动跟踪: {mode} 工具={tool or '自动'} 模型={tracked_models_text} 子节点={child_count} 更新={applied_count}"
        )
        if emit_log:
            self.control_log(
                f"🧠 {source}: mode={mode}, tool={tool or 'auto'}, models={tracked_models_text}, "
                f"children={child_count}, applied={applied_count}"
            )
        self.refresh_workflow_runtime_summary()

    def on_bind_head_reference_success(self, response=None):
        self._render_head_tracking_state(response, "bind_head_reference")

    def on_start_head_tracking_success(self, response=None):
        self._render_head_tracking_state(response, "start_head_tracking")

    def on_stop_head_tracking_success(self, response=None):
        self._render_head_tracking_state(response, "stop_head_tracking")

    def on_get_head_tracking_state_success(self, response=None):
        self._render_head_tracking_state(response, "get_head_tracking_state")

    def _render_mock_mode_state(self, response, source):
        if not response:
            self.control_log(f"⚠️ {source} 未收到回包")
            return
        if not response.get("ok", False):
            self.control_log(f"⚠️ {source} 失败: {response.get('error', 'unknown')}")
            return

        if "mock_mode_enabled" in response:
            mock_on = bool(response.get("mock_mode_enabled", False))
        else:
            mock_on = "ON" in self.mock_mode_var.get()
        point_count = int(response.get("point_count", response.get("count", 0)) or 0)
        self.mock_mode_var.set(f"Mock模式: {'ON' if mock_on else 'OFF'} 点数={point_count}")
        self.control_log(f"🧪 {source}: mock={'ON' if mock_on else 'OFF'}, points={point_count}")

    def on_set_mock_mode_success(self, response=None):
        self._render_mock_mode_state(response, "set_mock_mode")
        self.request_probe_state()
        self.refresh_workflow_runtime_summary()

    def on_run_mock_flow_success(self, response=None):
        self._render_mock_mode_state(response, "run_mock_flow")
        self.request_points_snapshot()
        self.request_probe_state()
        self.refresh_workflow_runtime_summary()

    def on_add_test_points_success(self, response=None):
        self._render_mock_mode_state(response, "add_test_point")
        self.request_points_snapshot()
        self.refresh_workflow_runtime_summary()

    def poll_register_quality_until_updated(self, start_ms, retries=20, delay_ms=150):
        def _check(response=None):
            if not response or not response.get("ok", False):
                if retries <= 0:
                    self.control_log("⚠️ 配准质量轮询失败，回包异常")
                    return
                self.root.after(delay_ms, lambda: self.poll_register_quality_until_updated(start_ms, retries - 1, delay_ms))
                return

            self.on_get_register_quality_success(response)
            quality_ms = int(response.get("quality_server_ms", 0))
            msg = str(response.get("message", "unknown"))
            updated = quality_ms >= start_ms and msg != "not_ready"
            if updated:
                self.control_log(f"✅ 配准质量已更新: message={msg}, quality_ms={quality_ms}")
                return

            if retries <= 0:
                self.control_log("⚠️ 配准质量轮询超时")
                return

            self.root.after(delay_ms, lambda: self.poll_register_quality_until_updated(start_ms, retries - 1, delay_ms))

        self.request_register_quality(success_callback=_check)

    def on_get_required_points_success(self, response=None):
        if not response:
            self.control_log("⚠️ get_required_points 未收到回包")
            return
        if not response.get("ok", False):
            self.control_log(f"⚠️ get_required_points 失败: {response.get('error', 'unknown')}")
            return

        required = int(response.get("required_points", 0))
        mark_loaded = bool(response.get("mark_loaded", False))
        child_count = int(response.get("mark_child_count", 0))
        self.required_points = required
        self.required_points_var.set(f"所需控制点: {required}")
        self.control_log(
            f"📐 所需控制点={required}, mark_loaded={mark_loaded}, mark_child_count={child_count}"
        )
        self.refresh_workflow_runtime_summary()

    def on_get_models_success(self, response=None):
        if not response:
            self.control_log("⚠️ get_model_children 未收到回包")
            return
        if not response.get("ok", False):
            self.control_log(f"⚠️ get_model_children 失败: {response.get('error', 'unknown')}")
            return

        raw_models = response.get("children", response.get("models", []))
        parsed = []
        for m in raw_models:
            if isinstance(m, str):
                ms = m.strip()
                if ms.startswith("{") and ms.endswith("}"):
                    try:
                        m = json.loads(ms)
                    except Exception:
                        pass
            if isinstance(m, dict):
                name = str(m.get("name", "")).strip()
                if not name:
                    # 兼容异常数据结构，避免整段 JSON 被显示为模型名
                    continue
                model_name = str(m.get("model_name", "")).strip()
                child_name = str(m.get("child_name", "")).strip()
                parsed.append({
                    "name": name,
                    "model_name": model_name,
                    "child_name": child_name,
                    "r": float(m.get("r", 1.0)),
                    "g": float(m.get("g", 1.0)),
                    "b": float(m.get("b", 1.0)),
                    "a": float(m.get("a", 1.0)),
                    "opacity_state": str(m.get("opacity_state", "不透明")),
                    "opacity_percent": self.alpha_to_percent(float(m.get("a", 1.0))),
                })
            else:
                name = str(m).strip()
                if not name or (name.startswith("{") and name.endswith("}")):
                    continue
                parsed.append({
                    "name": name,
                    "model_name": "",
                    "child_name": "",
                    "r": 1.0,
                    "g": 1.0,
                    "b": 1.0,
                    "a": 1.0,
                    "opacity_state": "不透明",
                    "opacity_percent": 100,
                })

        self.model_items = parsed
        self.refresh_models_panel()
        self._update_step14_runtime_state_from_response(response, "get_model_children", emit_log=False)
        self.control_log(f"📦 已同步子模型列表: {len(parsed)} 个")
        self.refresh_workflow_runtime_summary()

    def on_get_register_quality_success(self, response=None):
        if not response:
            self.control_log("⚠️ get_register_quality 未收到回包")
            self.latest_register_ok = False
            self.latest_register_message = "no_response"
            return
        if not response.get("ok", False):
            self.control_log(f"⚠️ get_register_quality 失败: {response.get('error', 'unknown')}")
            self.latest_register_ok = False
            self.latest_register_message = str(response.get("error", "unknown"))
            return

        register_ok = bool(response.get("register_ok", False))
        used_points = int(response.get("used_points", 0))
        rms_m = float(response.get("rms_error_m", 0.0))
        max_m = float(response.get("max_error_m", 0.0))
        residuals = response.get("residuals", [])
        msg = str(response.get("message", "unknown"))
        self.latest_register_ok = register_ok
        self.latest_register_message = msg
        rms_mm = rms_m * 1000.0
        max_mm = max_m * 1000.0

        if register_ok:
            text = f"配准质量: OK | 点数={used_points} | RMS={rms_mm:.2f}mm | Max={max_mm:.2f}mm | 残差数={len(residuals)}"
        else:
            text = f"配准质量: FAIL | reason={msg}"
        self.register_quality_var.set(text)
        self.control_log(f"📏 {text}")
        if residuals:
            summary = ", ".join([f"{int(r.get('index', 0))}:{float(r.get('residual_m', 0.0))*1000.0:.2f}mm" for r in residuals[:8]])
            self.control_log(f"📏 每点残差(前8): {summary}")
        self.refresh_workflow_runtime_summary()

    def on_icp_refine_success(self, response=None):
        if not response:
            self.control_log("⚠️ icp_refine 未收到回包")
            self.latest_icp_ok = False
            self.latest_icp_message = "no_response"
            return
        if not response.get("ok", False):
            self.control_log(f"⚠️ icp_refine 失败: {response.get('error', 'unknown')}")
            self.latest_icp_ok = False
            self.latest_icp_message = str(response.get("error", "unknown"))
            return
        self.latest_icp_ok = bool(response.get("icp_ok", response.get("ok", False)))
        self.latest_icp_message = str(response.get("message", "unknown"))
        rms_mm = float(response.get("rms_error_m", 0.0)) * 1000.0
        used = int(response.get("used_points", 0))
        self.control_log(
            f"🔧 ICP结果: ok={self.latest_icp_ok}, msg={self.latest_icp_message}, "
            f"used={used}, rms={rms_mm:.2f}mm"
        )

    def on_get_icp_quality_success(self, response=None):
        if not response:
            return
        if not response.get("ok", False):
            self.latest_icp_ok = False
            self.latest_icp_message = str(response.get("error", "unknown"))
            return
        self.latest_icp_ok = bool(response.get("icp_ok", False))
        self.latest_icp_message = str(response.get("message", "unknown"))

    def _coerce_int(self, value, default_value=0):
        try:
            return int(value)
        except Exception:
            return int(default_value)

    def _coerce_bool(self, value, default_value=False):
        if isinstance(value, bool):
            return value
        if value is None:
            return bool(default_value)
        text = str(value).strip().lower()
        if text in ("1", "true", "yes", "y", "on", "ok", "done", "success"):
            return True
        if text in ("0", "false", "no", "n", "off", "fail", "failed"):
            return False
        return bool(default_value)

    def _update_step14_runtime_state_from_response(self, response, source, emit_log=False):
        if not isinstance(response, dict):
            return False
        has_keys = any(
            key in response
            for key in (
                "step14_status",
                "step14_message",
                "step14_group_ok",
                "step14_ball_count",
                "step14_motion_tick",
            )
        )
        if not has_keys:
            return False

        self.step14_status = str(response.get("step14_status", self.step14_status or "idle") or "idle").strip().lower()
        self.step14_message = str(response.get("step14_message", response.get("message", self.step14_message or "not_ready")) or "not_ready").strip()
        self.step14_group_ok = self._coerce_bool(response.get("step14_group_ok", self.step14_group_ok), self.step14_group_ok)
        self.step14_ball_count = self._coerce_int(response.get("step14_ball_count", self.step14_ball_count), self.step14_ball_count)
        self.step14_motion_tick = self._coerce_int(response.get("step14_motion_tick", self.step14_motion_tick), self.step14_motion_tick)

        if emit_log:
            self.control_log(
                f"🪩 {source}: status={self.step14_status}, group_ok={self.step14_group_ok}, "
                f"balls={self.step14_ball_count}, tick={self.step14_motion_tick}, msg={self.step14_message or 'ok'}"
            )
        return True

    def on_step14_spawn_mock_reflective_group_success(self, response=None):
        if not response:
            self.control_log("⚠️ step14_spawn_mock_reflective_group 未收到回包")
            self.step14_status = "failed"
            self.step14_message = "no_response"
            self.step14_group_ok = False
            self.step14_ball_count = 0
            self.step14_motion_tick = 0
            self.refresh_workflow_runtime_summary()
            return
        if not response.get("ok", False):
            err = str(response.get("error", "unknown"))
            self.control_log(f"⚠️ step14_spawn_mock_reflective_group 失败: {err}")
            self.step14_status = "failed"
            self.step14_message = err
            self.step14_group_ok = self._coerce_bool(response.get("step14_group_ok", False), False)
            self.step14_ball_count = self._coerce_int(response.get("step14_ball_count", 0), 0)
            self.step14_motion_tick = self._coerce_int(response.get("step14_motion_tick", 0), 0)
            self.refresh_workflow_runtime_summary()
            return
        self._update_step14_runtime_state_from_response(response, "step14_spawn_mock_reflective_group", emit_log=True)
        self.refresh_workflow_runtime_summary()

    def _render_tms_state(self, response, source):
        if not response:
            self.control_log(f"⚠️ {source} 未收到回包")
            return
        if not response.get("ok", False):
            self.control_log(f"⚠️ {source} 失败: {response.get('error', 'unknown')}")
            self.latest_tms_ready = False
            self.latest_tms_triggered = False
            self.latest_tms_message = str(response.get("error", "unknown"))
            return

        self.latest_tms_ready = bool(response.get("tms_ready", False))
        self.latest_tms_triggered = bool(response.get("tms_triggered", False))
        self.latest_tms_message = str(response.get("message", "unknown"))
        pos_mm = float(response.get("position_error_mm", 0.0))
        ang_deg = float(response.get("angle_error_deg", 0.0))
        self.control_log(
            f"⚡ {source}: ready={self.latest_tms_ready}, triggered={self.latest_tms_triggered}, "
            f"pos_err={pos_mm:.2f}mm, ang_err={ang_deg:.2f}deg, msg={self.latest_tms_message}"
        )

    def on_tms_treat_success(self, response=None):
        self._render_tms_state(response, "tms_treat")

    def on_get_tms_state_success(self, response=None):
        self._render_tms_state(response, "get_tms_state")

    def on_get_points_success(self, response=None):
        if not response:
            self.control_log("⚠️ get_points 未收到回包")
            return
        if not response.get("ok", False):
            self.control_log(f"⚠️ get_points 失败: {response.get('error', 'unknown')}")
            return

        points = response.get("points", [])
        parsed_points = []
        for p in points:
            try:
                x = float(p.get("x", 0.0))
                y = float(p.get("y", 0.0))
                z = float(p.get("z", 0.0))
                parsed_points.append((x, y, z))
            except Exception:
                continue

        self.control_points = parsed_points
        self.marker_count = int(response.get("count", len(parsed_points)))
        self.marker_count_label.config(text=f"当前标记点个数: {self.marker_count}")
        self.refresh_points_tree()
        self.control_log(f"📍 已同步控制点: {len(parsed_points)} 个")
        self.refresh_workflow_runtime_summary()

    def on_move_probe_success(self, response=None):
        if not response:
            self.control_log("⚠️ 探针移动未收到回包")
            return
        if not response.get("ok", False):
            self.control_log(f"⚠️ 探针移动失败: {response.get('error', 'unknown')} ({response.get('error_code', 'n/a')})")
            return
        if response.get("queued"):
            self.control_log("ℹ️ 探针移动已入队，稍后读取最新探针状态")
            self.root.after(120, self.request_probe_state)
            return
        x = float(response.get("x", 0.0))
        y = float(response.get("y", 0.0))
        z = float(response.get("z", 0.0))
        self.control_log(f"🧭 探针当前位置: ({x:.4f}, {y:.4f}, {z:.4f})")

    def on_probe_state_success(self, response=None, retry=0):
        if not response:
            self.control_log("⚠️ get_probe_state 未收到回包")
            return
        if not response.get("ok", False):
            err = response.get("error", "unknown")
            if err == "probe_state_not_ready" and retry < 1:
                self.control_log("ℹ️ 探针状态尚未就绪，300ms后自动重试一次")
                self.root.after(300, lambda: self.request_probe_state(retry=retry + 1))
                return
            self.control_log(f"⚠️ get_probe_state 失败: {err}")
            return
        x = float(response.get("x", 0.0))
        y = float(response.get("y", 0.0))
        z = float(response.get("z", 0.0))
        dx = float(response.get("display_x", x))
        dy = float(response.get("display_y", y))
        dz = float(response.get("display_z", z))
        rx = float(response.get("raw_x", x))
        ry = float(response.get("raw_y", y))
        rz = float(response.get("raw_z", z))
        ox = float(response.get("offset_x", 0.0))
        oy = float(response.get("offset_y", 0.0))
        oz = float(response.get("offset_z", 0.0))
        self.control_log(
            f"🧭 探针状态 display=({dx:.4f},{dy:.4f},{dz:.4f}), "
            f"raw=({rx:.4f},{ry:.4f},{rz:.4f}), "
            f"offset=({ox:.4f},{oy:.4f},{oz:.4f})"
        )
        self.probe_state_history.append(
            {
                "timestamp": datetime.now().strftime("%Y-%m-%d %H:%M:%S.%f")[:-3],
                "display_x": dx,
                "display_y": dy,
                "display_z": dz,
                "raw_x": rx,
                "raw_y": ry,
                "raw_z": rz,
                "offset_x": ox,
                "offset_y": oy,
                "offset_z": oz,
            }
        )
        if len(self.probe_state_history) > 5000:
            self.probe_state_history = self.probe_state_history[-5000:]


    def on_get_capabilities_success(self, response=None):
        if not response or not response.get("ok", False):
            self.control_log("⚠️ 能力探测失败")
            return
        version = response.get("api_version", "unknown")
        cmds = response.get("commands", [])
        action_states = response.get("action_statuses", [])
        move_frames = response.get("move_frames", ["world", "local"])
        self.move_frame_combo["values"] = move_frames
        if self.move_frame_var.get() not in move_frames and move_frames:
            self.move_frame_var.set(move_frames[0])
        self.control_log(
            f"🧩 Capabilities: version={version}, commands={len(cmds)}, "
            f"action_statuses={action_states}, move_frames={move_frames}"
        )
        head_cmds = {
            "bind_head_reference",
            "bind_headband_reference",
            "start_head_tracking",
            "stop_head_tracking",
            "get_head_tracking_state",
        }
        missing = sorted(head_cmds.difference(set(cmds)))
        if missing:
            self.control_log(f"⚠️ 当前服务端缺少头动跟踪命令: {missing}")
        else:
            self.control_log("✅ 服务端支持头动跟踪命令(步骤15/16)")
        icp_tms_cmds = {"icp_refine", "get_icp_quality", "tms_treat", "get_tms_state"}
        missing_icp_tms = sorted(icp_tms_cmds.difference(set(cmds)))
        if missing_icp_tms:
            self.control_log(f"⚠️ 当前服务端缺少ICP/TMS命令: {missing_icp_tms}")
        else:
            self.control_log("✅ 服务端支持步骤14/18所需ICP/TMS命令")
        step14_tms_cmds = {"step14_spawn_mock_reflective_group", "tms_treat", "get_tms_state"}
        missing_step14_tms = sorted(step14_tms_cmds.difference(set(cmds)))
        if missing_step14_tms:
            self.control_log(f"⚠️ 当前服务端缺少步骤14/18命令: {missing_step14_tms}")
        else:
            self.control_log("✅ 服务端支持步骤14反光球组与步骤18阈值治疗命令")

    def on_get_error_codes_success(self, response=None):
        if not response or not response.get("ok", False):
            self.control_log("⚠️ get_error_codes 失败")
            return
        codes = response.get("error_codes", {})
        self.control_log(f"🧾 错误码字典已加载: {len(codes)} 项")

    def on_toggle_log_switch(self):
        enabled = bool(self.client_log_enabled_var.get())
        self._append_control_log(f"[{datetime.now().strftime('%H:%M:%S.%f')[:-3]}] 🧾 本地日志开关: {'ON' if enabled else 'OFF'}")
        # 同步服务端日志开关（控制连接存在时生效）
        self.send_control_command(
            "set_log_enabled",
            success_callback=self.on_set_log_enabled_success,
            extra_payload={"log_enabled": enabled}
        )

    def on_set_log_enabled_success(self, response=None):
        if not response:
            self._append_control_log(f"[{datetime.now().strftime('%H:%M:%S.%f')[:-3]}] ⚠️ set_log_enabled 未收到回包")
            return
        ok = bool(response.get("ok", False))
        server_enabled = response.get("log_enabled", None)
        self._append_control_log(
            f"[{datetime.now().strftime('%H:%M:%S.%f')[:-3]}] {'✅' if ok else '⚠️'} 服务端日志状态: {server_enabled}"
        )

    def on_runtime_state_saved(self, response=None):
        if not response:
            self.control_log("⚠️ save_runtime_state 未收到回包")
            return
        if not response.get("ok", False):
            self.control_log(f"⚠️ save_runtime_state 失败: {response.get('error', 'unknown')}")
            return
        self.control_log(
            f"💾 运行状态已保存: file={response.get('file', 'n/a')}, "
            f"points={response.get('points', 0)}, model_files={response.get('model_files', 0)}"
        )

    def on_runtime_state_loaded(self, response=None):
        if not response:
            self.control_log("⚠️ load_runtime_state 未收到回包")
            return
        if not response.get("ok", False):
            self.control_log(f"⚠️ load_runtime_state 失败: {response.get('error', 'unknown')}")
            return
        self.control_log(
            f"📂 运行状态已恢复: file={response.get('file', 'n/a')}, "
            f"points={response.get('points', 0)}, model_files={response.get('model_files', 0)}"
        )
        self.request_points_snapshot()
        self.request_probe_state()
        self.request_models_snapshot()

    def request_health_snapshot(self):
        self.send_control_command("get_health", success_callback=self.on_get_health_success)

    def on_get_health_success(self, response=None):
        if not response or not response.get("ok", False):
            self._set_health_text("健康状态: 异常")
            self.refresh_workflow_runtime_summary()
            return
        control_ok = bool(response.get("control_listening", False))
        file_ok = bool(response.get("file_listening", False))
        hb_ok = bool(response.get("heartbeat_listening", False))
        q = int(response.get("main_thread_queue", 0))
        ac = int(response.get("active_control_clients", 0))
        af = int(response.get("active_file_clients", 0))
        self._set_health_text(
            f"健康状态: 控制={'OK' if control_ok else 'X'} 文件={'OK' if file_ok else 'X'} 心跳={'OK' if hb_ok else 'X'} "
            f"队列={q} 控制连接={ac} 文件连接={af}"
        )
        if "mock_mode_enabled" in response:
            mock_on = bool(response.get("mock_mode_enabled", False))
            self.mock_mode_var.set(f"Mock模式: {'ON' if mock_on else 'OFF'}")
        if "head_reference_bound" in response or "head_tracking_enabled" in response:
            self._render_head_tracking_state(response, "get_health", emit_log=False)
        self._update_step14_runtime_state_from_response(response, "get_health", emit_log=False)
        self.refresh_workflow_runtime_summary()


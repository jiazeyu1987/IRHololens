import time
from app_protocol import SenderAppProtocol


class WorkflowActions:
    def __init__(self, app: SenderAppProtocol):
        self.app = app

    def execute(self, action_key, token):
        if action_key == "step11":
            self.workflow_run_step11(token)
        elif action_key == "step12":
            self.workflow_run_step12(token)
        elif action_key == "step13":
            self.workflow_run_step13(token)
        elif action_key == "step14":
            self.workflow_run_step14(token)
        elif action_key == "step15":
            self.workflow_run_step15(token)
        elif action_key == "step16":
            self.workflow_run_step16(token)
        elif action_key == "step18":
            self.workflow_run_step18(token)
        else:
            current = self.app.workflow_get_step(self.app.workflow_current_step_no)
            step_no = int(current["step_no"]) if current else self.app.workflow_current_step_no
            self.app.workflow_fail_action(step_no, f"未定义的动作: {action_key}")

    def workflow_run_step11(self, token):
        step_no = 11
        app = self.app
        if not app.files_to_send:
            app.workflow_fail_action(step_no, "未找到可上传文件，请先在“模型上传”页选择目录并刷新文件列表。")
            return

        if not app.control_client.is_connected():
            app.connect_control()
        app.send_all_files()
        deadline = time.time() + 120.0
        app.root.after(1800, lambda: self.workflow_poll_step11(token, deadline))

    def workflow_poll_step11(self, token, deadline):
        step_no = 11
        app = self.app
        if not app.workflow_is_action_active(step_no, token):
            return

        if app.control_client.is_connected():
            app.request_models_snapshot()
        if app.control_client.is_connected() and len(app.model_items) > 0:
            app.workflow_finish_action(step_no, f"步骤11完成：控制端已连接，模型已加载({len(app.model_items)}个)。")
            return

        if time.time() >= deadline:
            app.workflow_fail_action(step_no, "等待模型加载超时，请检查HoloLens端是否成功接收文件。")
            return
        app.root.after(1500, lambda: self.workflow_poll_step11(token, deadline))

    def workflow_run_step12(self, token):
        step_no = 12
        app = self.app
        app.request_required_points()
        app.request_points_snapshot()
        deadline = time.time() + 90.0
        app.root.after(1200, lambda: self.workflow_poll_step12(token, deadline))

    def workflow_poll_step12(self, token, deadline):
        step_no = 12
        app = self.app
        if not app.workflow_is_action_active(step_no, token):
            return

        required = int(app.required_points or 0)
        current = int(app.marker_count or 0)
        if required >= 3 and current >= required:
            app.workflow_finish_action(step_no, f"步骤12完成：控制点数量满足要求({current}/{required})。")
            return

        if time.time() >= deadline:
            if required < 3:
                app.workflow_fail_action(step_no, "所需控制点数无效，请确认mark模型已加载并已读取所需点数。")
            else:
                app.workflow_fail_action(step_no, f"控制点不足，当前{current}/{required}，请继续采点后重试。")
            return

        app.request_required_points()
        app.request_points_snapshot()
        app.root.after(1200, lambda: self.workflow_poll_step12(token, deadline))

    def workflow_run_step13(self, token):
        step_no = 13
        app = self.app
        app.latest_register_ok = None
        app.latest_register_message = "not_ready"
        app.register_points()
        deadline = time.time() + 90.0
        app.root.after(1500, lambda: self.workflow_poll_step13(token, deadline))

    def workflow_poll_step13(self, token, deadline):
        step_no = 13
        app = self.app
        if not app.workflow_is_action_active(step_no, token):
            return

        if app.latest_register_ok is True:
            app.workflow_finish_action(step_no, "步骤13完成：点对点刚体配准成功。")
            return

        if app.latest_register_ok is False and app.latest_register_message not in ("not_ready", "", "unknown"):
            app.workflow_fail_action(step_no, f"配准失败: {app.latest_register_message}")
            return

        if time.time() >= deadline:
            app.workflow_fail_action(step_no, "等待配准结果超时，请检查控制点与模型状态。")
            return

        app.request_register_quality()
        app.root.after(1200, lambda: self.workflow_poll_step13(token, deadline))

    def workflow_run_step14(self, token):
        step_no = 14
        app = self.app
        app.step14_status = "running"
        app.step14_message = "not_ready"
        app.step14_group_ok = False
        app.step14_ball_count = 0
        app.step14_motion_tick = 0
        app.send_control_command(
            "step14_spawn_mock_reflective_group",
            success_callback=app.on_step14_spawn_mock_reflective_group_success,
            extra_payload={
                "reflective_group_ball_radius_mm": 3.0,
                "reflective_group_edge_mm": 25.0,
                "reflective_group_move_radius_mm": 40.0,
                "reflective_group_update_interval_sec": 0.2,
            },
        )
        deadline = time.time() + 45.0
        app.root.after(1200, lambda: self.workflow_poll_step14(token, deadline))

    def workflow_poll_step14(self, token, deadline):
        step_no = 14
        app = self.app
        if not app.workflow_is_action_active(step_no, token):
            return

        if (
            str(app.step14_status or "").strip().lower() == "done"
            and bool(app.step14_group_ok)
            and int(app.step14_ball_count or 0) >= 4
            and int(app.step14_motion_tick or 0) >= 1
        ):
            app.workflow_finish_action(
                step_no,
                f"步骤14完成：反光球组已运行（balls={int(app.step14_ball_count)}, tick={int(app.step14_motion_tick)}）。",
            )
            return

        if str(app.step14_status or "").strip().lower() == "failed":
            msg = str(app.step14_message or "unknown")
            app.workflow_fail_action(step_no, f"步骤14失败: {msg}")
            return

        if time.time() >= deadline:
            app.workflow_fail_action(
                step_no,
                (
                    "等待步骤14运行态超时："
                    f"status={app.step14_status}, group_ok={app.step14_group_ok}, "
                    f"balls={app.step14_ball_count}, tick={app.step14_motion_tick}, msg={app.step14_message}"
                ),
            )
            return

        app.request_health_snapshot()
        app.root.after(1000, lambda: self.workflow_poll_step14(token, deadline))

    def workflow_run_step15(self, token):
        step_no = 15
        app = self.app
        app.send_control_command(
            "bind_head_reference",
            success_callback=app.on_bind_head_reference_success,
            extra_payload={
                "head_tool_id": "mock_reflective_group",
                "include_mark": True,
                "include_skin": True,
                "include_brain": True,
                "include_mask": True,
            },
        )
        deadline = time.time() + 30.0
        app.root.after(1200, lambda: self.workflow_poll_step15(token, deadline))

    def workflow_poll_step15(self, token, deadline):
        step_no = 15
        app = self.app
        if not app.workflow_is_action_active(step_no, token):
            return

        if app.head_reference_bound:
            app.workflow_finish_action(step_no, "步骤15完成：头带参考已绑定。")
            return

        if time.time() >= deadline:
            app.workflow_fail_action(step_no, "绑定头带参考超时，请确认头带工具状态。")
            return

        app.request_head_tracking_state()
        app.root.after(1200, lambda: self.workflow_poll_step15(token, deadline))

    def workflow_run_step16(self, token):
        step_no = 16
        app = self.app
        app.send_control_command(
            "start_head_tracking",
            success_callback=app.on_start_head_tracking_success,
            extra_payload={
                "head_tool_id": "mock_reflective_group",
                "include_mark": True,
                "include_skin": True,
                "include_brain": True,
                "include_mask": True,
            },
        )
        deadline = time.time() + 30.0
        app.root.after(1200, lambda: self.workflow_poll_step16(token, deadline))

    def workflow_poll_step16(self, token, deadline):
        step_no = 16
        app = self.app
        if not app.workflow_is_action_active(step_no, token):
            return

        if app.head_tracking_enabled:
            app.workflow_finish_action(step_no, "步骤16完成：头动跟踪已启动。")
            return

        if time.time() >= deadline:
            app.workflow_fail_action(step_no, "启动头动跟踪超时，请确认绑定状态和跟踪状态。")
            return

        app.request_head_tracking_state()
        app.root.after(1200, lambda: self.workflow_poll_step16(token, deadline))

    def workflow_run_step18(self, token):
        step_no = 18
        app = self.app
        app.latest_tms_ready = None
        app.latest_tms_triggered = None
        app.latest_tms_message = "not_ready"
        app.run_tms_treat()
        deadline = time.time() + 25.0
        app.root.after(1200, lambda: self.workflow_poll_step18(token, deadline))

    def workflow_poll_step18(self, token, deadline):
        step_no = 18
        app = self.app
        if not app.workflow_is_action_active(step_no, token):
            return

        if app.latest_tms_triggered is True:
            app.workflow_finish_action(step_no, "步骤18完成：已达到阈值并执行虚拟TMS治疗。")
            return

        if app.latest_tms_ready is False and app.latest_tms_message not in ("not_ready", "", "unknown"):
            app.workflow_fail_action(step_no, f"TMS未达阈值: {app.latest_tms_message}")
            return

        if time.time() >= deadline:
            app.workflow_fail_action(step_no, "等待TMS阈值判定超时，请检查探针位姿或启用Mock。")
            return

        app.request_tms_state()
        app.root.after(1000, lambda: self.workflow_poll_step18(token, deadline))

from tkinter import messagebox

from app_protocol import SenderAppProtocol
from workflow_config import (
    build_workflow_steps as build_default_workflow_steps,
    workflow_initial_status as default_workflow_initial_status,
    workflow_status_text as default_workflow_status_text,
)


class WorkflowStateService:
    def __init__(self, app: SenderAppProtocol):
        self.app = app

    def build_workflow_steps(self):
        return build_default_workflow_steps()

    def init_workflow_state(self):
        app = self.app
        app.workflow_steps = self.build_workflow_steps()
        app.workflow_step_map = {step["step_no"]: step for step in app.workflow_steps}
        app.workflow_status_map = {}
        app.workflow_message_map = {}
        app.workflow_action_token += 1

        for step in app.workflow_steps:
            step_no = int(step["step_no"])
            app.workflow_status_map[step_no] = "locked"
            app.workflow_message_map[step_no] = ""

        first_step = self.workflow_get_step(1)
        if first_step is not None:
            app.workflow_status_map[1] = self.workflow_initial_status(first_step)

        app.workflow_current_step_no = 1
        app.workflow_selected_step_no = 1
        app.latest_register_ok = None
        app.latest_register_message = "not_ready"
        app.step14_status = "idle"
        app.step14_message = "not_ready"
        app.step14_group_ok = False
        app.step14_ball_count = 0
        app.step14_motion_tick = 0
        app.head_reference_bound = False
        app.head_tracking_enabled = False
        self.refresh_workflow_runtime_summary()
        self.workflow_refresh_step_tree()
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_reset_progress(self):
        app = self.app
        if not messagebox.askyesno("确认", "确定要重置流程进度吗？"):
            return
        self.init_workflow_state()
        app.control_log("🔄 流程进度已重置")

    def workflow_initial_status(self, step):
        return default_workflow_initial_status(step)

    def workflow_status_text(self, status):
        return default_workflow_status_text(status)

    def workflow_get_step(self, step_no):
        return self.app.workflow_step_map.get(int(step_no))

    def workflow_is_unlocked(self, step_no):
        return self.app.workflow_status_map.get(int(step_no), "locked") != "locked"

    def workflow_set_current_step(self, step_no):
        app = self.app
        step_no = int(step_no)
        if not self.workflow_is_unlocked(step_no):
            messagebox.showwarning("提示", f"步骤{step_no}尚未解锁，请先完成前序步骤。")
            return
        app.workflow_selected_step_no = step_no
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()
        self.workflow_refresh_step_tree()

    def on_workflow_step_selected(self, _event=None):
        app = self.app
        if app.workflow_step_tree is None:
            return
        selected = app.workflow_step_tree.selection()
        if not selected:
            return
        try:
            step_no = int(selected[0])
        except Exception:
            return
        if not self.workflow_is_unlocked(step_no):
            self.workflow_refresh_step_tree()
            return
        app.workflow_selected_step_no = step_no
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_refresh_step_tree(self):
        app = self.app
        if app.workflow_step_tree is None:
            return
        selected_iid = str(app.workflow_selected_step_no)
        for iid in app.workflow_step_tree.get_children():
            app.workflow_step_tree.delete(iid)

        for step in app.workflow_steps:
            step_no = int(step["step_no"])
            title = step.get("title", "")
            status = self.workflow_status_text(app.workflow_status_map.get(step_no, "locked"))
            msg = app.workflow_message_map.get(step_no, "") or ""
            short_msg = msg if len(msg) <= 42 else (msg[:42] + "...")
            app.workflow_step_tree.insert(
                "",
                "end",
                iid=str(step_no),
                values=(step_no, title, status, short_msg),
            )

        if app.workflow_step_tree.exists(selected_iid):
            app.workflow_step_tree.selection_set(selected_iid)
            app.workflow_step_tree.focus(selected_iid)

    def workflow_update_detail_panel(self):
        app = self.app
        selected_step = self.workflow_get_step(app.workflow_selected_step_no)
        if selected_step is None:
            return

        step_no = int(selected_step["step_no"])
        status_code = app.workflow_status_map.get(step_no, "locked")
        status_text = self.workflow_status_text(status_code)
        title = selected_step.get("title", "")
        desc = selected_step.get("description", "")
        result = app.workflow_message_map.get(step_no, "")
        if not result:
            result = "尚无执行结果。"

        app.workflow_detail_title_var.set(f"步骤 {step_no}: {title} [{status_text}]")
        app.workflow_detail_desc_var.set(desc)
        app.workflow_step_result_var.set(f"结果: {result}")

        current_step = self.workflow_get_step(app.workflow_current_step_no)
        current_title = current_step.get("title", "") if current_step else ""
        if app.workflow_selected_step_no == app.workflow_current_step_no:
            app.workflow_status_var.set(
                f"流程状态: 当前执行步骤 {app.workflow_current_step_no}/18 - {current_title}"
            )
        else:
            app.workflow_status_var.set(
                f"流程状态: 当前执行步骤 {app.workflow_current_step_no}/18 - {current_title} | 当前查看步骤 {app.workflow_selected_step_no}"
            )

    def workflow_update_buttons(self):
        app = self.app
        selected_step = self.workflow_get_step(app.workflow_selected_step_no)
        if selected_step is None:
            return

        step_no = int(selected_step["step_no"])
        status_code = app.workflow_status_map.get(step_no, "locked")
        step_type = selected_step.get("step_type", "manual")
        is_current_selected = app.workflow_selected_step_no == app.workflow_current_step_no

        can_execute = is_current_selected and step_type == "action" and status_code in ("ready", "blocked")
        can_manual = is_current_selected and step_type in ("manual", "pending_impl") and status_code in (
            "ready",
            "blocked",
            "pending_impl",
        )
        manual_text = "标记完成(人工)"
        if step_type == "pending_impl":
            manual_text = "标记完成(人工/待实现)"

        app.workflow_execute_btn.configure(state=("normal" if can_execute else "disabled"))
        app.workflow_manual_btn.configure(text=manual_text, state=("normal" if can_manual else "disabled"))

        prev_enabled = app.workflow_selected_step_no > 1
        app.workflow_prev_btn.configure(state=("normal" if prev_enabled else "disabled"))

        next_step_no = app.workflow_selected_step_no + 1
        next_enabled = self.workflow_is_unlocked(next_step_no)
        app.workflow_next_btn.configure(state=("normal" if next_enabled else "disabled"))

        step12_ops_enabled = (
            app.workflow_selected_step_no == 12 and self.workflow_is_unlocked(12) and status_code != "locked"
        )
        state = "normal" if step12_ops_enabled else "disabled"
        app.workflow_add_point_btn.configure(state=state)
        app.workflow_remove_point_btn.configure(state=state)
        app.workflow_sync_point_btn.configure(state=state)
        app.workflow_sync_required_btn.configure(state=state)

    def workflow_set_step_status(self, step_no, status, message=None):
        app = self.app
        step_no = int(step_no)
        app.workflow_status_map[step_no] = status
        if message is not None:
            app.workflow_message_map[step_no] = message
        self.workflow_refresh_step_tree()
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_unlock_next_step(self, step_no):
        app = self.app
        next_no = int(step_no) + 1
        next_step = self.workflow_get_step(next_no)
        if next_step is None:
            return
        if app.workflow_status_map.get(next_no) == "locked":
            app.workflow_status_map[next_no] = self.workflow_initial_status(next_step)

    def workflow_mark_step_done(self, step_no, message):
        app = self.app
        step_no = int(step_no)
        self.workflow_set_step_status(step_no, "done", message)
        self.workflow_unlock_next_step(step_no)

        next_no = step_no + 1
        if self.workflow_is_unlocked(next_no):
            app.workflow_current_step_no = next_no
            app.workflow_selected_step_no = next_no
        else:
            app.workflow_current_step_no = step_no
            app.workflow_selected_step_no = step_no

        self.workflow_refresh_step_tree()
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_mark_current_done_manual(self):
        app = self.app
        step = self.workflow_get_step(app.workflow_current_step_no)
        if step is None:
            return
        step_type = step.get("step_type")
        if step_type not in ("manual", "pending_impl"):
            messagebox.showwarning("提示", "当前步骤是自动步骤，请点击“执行本步”。")
            return

        step_no = int(step["step_no"])
        if step_type == "pending_impl":
            msg = f"步骤{step_no}待实现，已人工确认通过。"
        else:
            msg = f"步骤{step_no}已人工确认完成。"
        self.workflow_mark_step_done(step_no, msg)
        app.control_log(f"✅ {msg}")

    def workflow_prev_step(self):
        app = self.app
        prev_no = app.workflow_selected_step_no - 1
        if prev_no < 1:
            return
        app.workflow_selected_step_no = prev_no
        self.workflow_refresh_step_tree()
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_next_step(self):
        app = self.app
        next_no = app.workflow_selected_step_no + 1
        if not self.workflow_is_unlocked(next_no):
            messagebox.showwarning("提示", "下一步尚未解锁。")
            return
        app.workflow_selected_step_no = next_no
        self.workflow_refresh_step_tree()
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_execute_current_step(self):
        app = self.app
        step = self.workflow_get_step(app.workflow_current_step_no)
        if step is None:
            return

        if app.workflow_selected_step_no != app.workflow_current_step_no:
            messagebox.showwarning("提示", "请先回到当前执行步骤再操作。")
            return

        step_no = int(step["step_no"])
        status_code = app.workflow_status_map.get(step_no, "locked")
        step_type = step.get("step_type")

        if status_code == "locked":
            messagebox.showwarning("提示", f"步骤{step_no}尚未解锁。")
            return
        if status_code == "done":
            messagebox.showinfo("提示", f"步骤{step_no}已完成。")
            return
        if step_type == "manual":
            messagebox.showinfo("提示", "该步骤为人工步骤，请完成现场操作后点击“标记完成(人工)”。")
            return
        if step_type == "pending_impl":
            messagebox.showinfo("提示", "该步骤当前为待实现，请人工确认后点击“标记完成(人工/待实现)”。")
            return

        self.workflow_start_action(step)

    def workflow_start_action(self, step):
        app = self.app
        step_no = int(step["step_no"])
        action_key = step.get("action_key", "")
        app.workflow_action_token += 1
        token = app.workflow_action_token
        self.workflow_set_step_status(step_no, "running", f"步骤{step_no}执行中...")
        app.control_log(f"▶️ 开始执行步骤{step_no}: {step.get('title', '')}")
        app.workflow_actions.execute(action_key, token)

    def workflow_fail_action(self, step_no, message):
        app = self.app
        self.workflow_set_step_status(step_no, "blocked", message)
        app.control_log(f"⚠️ 步骤{step_no}未通过: {message}")

    def workflow_finish_action(self, step_no, message):
        app = self.app
        self.workflow_mark_step_done(step_no, message)
        app.control_log(f"✅ {message}")

    def workflow_is_action_active(self, step_no, token):
        app = self.app
        return (
            token == app.workflow_action_token
            and app.workflow_current_step_no == step_no
            and app.workflow_status_map.get(step_no) == "running"
        )

    def refresh_workflow_runtime_summary(self):
        app = self.app
        control_connected = app.control_client.is_connected()
        required = app.required_points if app.required_points > 0 else "?"
        reg_text = app.register_quality_var.get().replace("配准质量: ", "")
        step14_text = (
            f"{str(app.step14_status or 'idle')}/balls={int(app.step14_ball_count or 0)}/tick={int(app.step14_motion_tick or 0)}"
        )
        app.workflow_runtime_var.set(
            f"运行态: 控制端={'已连接' if control_connected else '未连接'} | "
            f"{app.mock_mode_var.get()} | 点数={app.marker_count}/{required} | "
            f"配准={reg_text} | 反光组={step14_text} | "
            f"头动={'ON' if app.head_tracking_enabled else ('BOUND' if app.head_reference_bound else 'OFF')}"
        )

    def schedule_workflow_runtime_refresh(self):
        app = self.app
        self.refresh_workflow_runtime_summary()
        app.root.after(1000, app.schedule_workflow_runtime_refresh)

#!/usr/bin/env python3
"""
HoloLens 模型发送器
将 OBJ 和 TXT 文件发送到 HoloLens 2 设备
"""

import json
import time
import csv
import sys
import importlib
from datetime import datetime
import tkinter as tk
from tkinter import ttk, filedialog, messagebox
from control_client import ControlConnectionManager
from control_callback_service import ControlCallbackService
from control_orchestrator_service import ControlOrchestratorService
from file_inspection_service import FileInspectionService
from model_panel_service import ModelPanelService
from upload_service import UploadService
from workflow_actions import WorkflowActions
from workflow_state_service import WorkflowStateService
from ui_layout import build_main_layout


class HoloLensModelSender:
    def __init__(self, root):
        self.root = root
        self.root.title("HoloLens 2 模型发送器")
        self.root.geometry("700x600")
        # Windows 下默认最大化；其他平台保留 geometry
        try:
            self.root.state("zoomed")
        except Exception:
            pass
        self.root.resizable(True, True)

        # 默认端口
        self.port = 9000
        self.control_port = 9100
        self.files_to_send = []
        self.marker_count = 0
        self.control_points = []
        self.model_items = []
        self.required_points = 0
        self.register_quality_var = tk.StringVar(value="配准质量: 未知")
        self.control_client = ControlConnectionManager(log=self.control_log, set_status=self.set_control_status)
        self.probe_state_history = []
        self.client_log_enabled_var = tk.BooleanVar(value=True)
        self.health_polling = False
        self.health_var = tk.StringVar(value="健康状态: 未连接")
        self.head_tool_id_var = tk.StringVar(value="")
        self.head_track_include_mark_var = tk.BooleanVar(value=True)
        self.head_track_include_skin_var = tk.BooleanVar(value=True)
        self.head_track_include_brain_var = tk.BooleanVar(value=True)
        self.head_track_include_mask_var = tk.BooleanVar(value=True)
        self.head_tracking_state_var = tk.StringVar(value="头动跟踪: 未绑定")
        self.mock_mode_var = tk.StringVar(value="Mock模式: 未知")
        self.latest_register_ok = None
        self.latest_register_message = "not_ready"
        self.latest_icp_ok = None
        self.latest_icp_message = "not_ready"
        self.step14_status = "idle"
        self.step14_message = "not_ready"
        self.step14_group_ok = False
        self.step14_ball_count = 0
        self.step14_motion_tick = 0
        self.latest_tms_ready = None
        self.latest_tms_triggered = None
        self.latest_tms_message = "not_ready"
        self.head_reference_bound = False
        self.head_tracking_enabled = False
        self.workflow_steps = []
        self.workflow_step_map = {}
        self.workflow_status_map = {}
        self.workflow_message_map = {}
        self.workflow_current_step_no = 1
        self.workflow_selected_step_no = 1
        self.workflow_action_token = 0
        self.workflow_step_tree = None
        self.workflow_status_var = tk.StringVar(value="流程状态: 未初始化")
        self.workflow_runtime_var = tk.StringVar(value="运行态: 未连接")
        self.workflow_detail_title_var = tk.StringVar(value="")
        self.workflow_detail_desc_var = tk.StringVar(value="")
        self.workflow_step_result_var = tk.StringVar(value="")
        self.workflow_execute_btn = None
        self.workflow_manual_btn = None
        self.workflow_prev_btn = None
        self.workflow_next_btn = None
        self.workflow_add_point_btn = None
        self.workflow_remove_point_btn = None
        self.workflow_sync_point_btn = None
        self.workflow_sync_required_btn = None
        self.file_inspection_service = FileInspectionService(self)
        self.upload_service = UploadService(self)
        self.model_panel_service = ModelPanelService(self)
        self.workflow_actions = WorkflowActions(self)
        self.workflow_state_service = WorkflowStateService(self)
        self.control_callback_service = ControlCallbackService(self)
        self._bind_control_callback_methods()
        self.control_orchestrator_service = ControlOrchestratorService(self)
        self._bind_control_orchestrator_methods()

        self.root.protocol("WM_DELETE_WINDOW", self.on_close)

        self.create_widgets()

    def create_widgets(self):
        build_main_layout(self)

    def _bind_control_callback_methods(self):
        method_names = [
            "on_add_point_success",
            "on_remove_point_success",
            "request_points_snapshot",
            "poll_points_until",
            "request_required_points",
            "request_models_snapshot",
            "request_register_quality",
            "build_head_tracking_payload",
            "bind_head_reference",
            "start_head_tracking",
            "stop_head_tracking",
            "request_head_tracking_state",
            "_render_head_tracking_state",
            "on_bind_head_reference_success",
            "on_start_head_tracking_success",
            "on_stop_head_tracking_success",
            "on_get_head_tracking_state_success",
            "_render_mock_mode_state",
            "on_set_mock_mode_success",
            "on_run_mock_flow_success",
            "on_add_test_points_success",
            "poll_register_quality_until_updated",
            "on_get_required_points_success",
            "on_get_models_success",
            "on_get_register_quality_success",
            "on_icp_refine_success",
            "on_get_icp_quality_success",
            "on_step14_spawn_mock_reflective_group_success",
            "_render_tms_state",
            "on_tms_treat_success",
            "on_get_tms_state_success",
            "on_get_points_success",
            "on_move_probe_success",
            "on_probe_state_success",
            "on_get_capabilities_success",
            "on_get_error_codes_success",
            "on_toggle_log_switch",
            "on_set_log_enabled_success",
            "on_runtime_state_saved",
            "on_runtime_state_loaded",
            "request_health_snapshot",
            "on_get_health_success",
        ]
        svc = self.control_callback_service
        for name in method_names:
            setattr(self, name, getattr(svc, name))

    def _bind_control_orchestrator_methods(self):
        method_names = [
            "_read_control_target",
            "connect_control",
            "disconnect_control",
            "send_control_command",
            "send_control_command_thread",
            "start_health_polling",
            "stop_health_polling",
            "_schedule_health_poll",
            "on_close",
        ]
        svc = self.control_orchestrator_service
        for name in method_names:
            setattr(self, name, getattr(svc, name))

    def create_workflow_tab(self, parent):
        root_frame = ttk.Frame(parent, padding=10)
        root_frame.pack(fill="both", expand=True)

        top_frame = ttk.LabelFrame(root_frame, text="流程总览", padding=8)
        top_frame.pack(fill="x")
        ttk.Label(top_frame, textvariable=self.workflow_status_var).pack(anchor="w")
        ttk.Label(top_frame, textvariable=self.workflow_runtime_var).pack(anchor="w", pady=(4, 0))

        body_frame = ttk.Frame(root_frame)
        body_frame.pack(fill="both", expand=True, pady=(8, 0))
        body_frame.columnconfigure(0, weight=3)
        body_frame.columnconfigure(1, weight=4)
        body_frame.rowconfigure(0, weight=1)

        list_frame = ttk.LabelFrame(body_frame, text="步骤列表(1-18)", padding=6)
        list_frame.grid(row=0, column=0, sticky="nsew", padx=(0, 8))
        list_frame.columnconfigure(0, weight=1)
        list_frame.rowconfigure(0, weight=1)

        columns = ("step_no", "title", "status", "result")
        self.workflow_step_tree = ttk.Treeview(list_frame, columns=columns, show="headings", height=18)
        self.workflow_step_tree.heading("step_no", text="步骤")
        self.workflow_step_tree.heading("title", text="内容")
        self.workflow_step_tree.heading("status", text="状态")
        self.workflow_step_tree.heading("result", text="结果")
        self.workflow_step_tree.column("step_no", width=60, anchor="center")
        self.workflow_step_tree.column("title", width=260, anchor="w")
        self.workflow_step_tree.column("status", width=90, anchor="center")
        self.workflow_step_tree.column("result", width=220, anchor="w")
        self.workflow_step_tree.grid(row=0, column=0, sticky="nsew")

        tree_scroll = ttk.Scrollbar(list_frame, orient="vertical", command=self.workflow_step_tree.yview)
        self.workflow_step_tree.configure(yscrollcommand=tree_scroll.set)
        tree_scroll.grid(row=0, column=1, sticky="ns")

        self.workflow_step_tree.bind("<<TreeviewSelect>>", self.on_workflow_step_selected)

        detail_frame = ttk.LabelFrame(body_frame, text="当前步骤详情", padding=8)
        detail_frame.grid(row=0, column=1, sticky="nsew")
        detail_frame.columnconfigure(0, weight=1)

        ttk.Label(detail_frame, textvariable=self.workflow_detail_title_var, font=("Arial", 12, "bold")).grid(
            row=0, column=0, sticky="w"
        )
        ttk.Label(
            detail_frame,
            textvariable=self.workflow_detail_desc_var,
            justify="left",
            wraplength=620
        ).grid(row=1, column=0, sticky="w", pady=(8, 4))
        ttk.Label(
            detail_frame,
            textvariable=self.workflow_step_result_var,
            justify="left",
            wraplength=620
        ).grid(row=2, column=0, sticky="w", pady=(0, 8))

        action_btn_frame = ttk.Frame(detail_frame)
        action_btn_frame.grid(row=3, column=0, sticky="w", pady=(0, 8))
        self.workflow_execute_btn = ttk.Button(action_btn_frame, text="执行本步", command=self.workflow_execute_current_step)
        self.workflow_execute_btn.pack(side="left", padx=(0, 6))
        self.workflow_manual_btn = ttk.Button(
            action_btn_frame,
            text="标记完成(人工)",
            command=self.workflow_mark_current_done_manual
        )
        self.workflow_manual_btn.pack(side="left", padx=(0, 6))
        ttk.Button(action_btn_frame, text="重置流程", command=self.workflow_reset_progress).pack(side="left")

        step12_ops = ttk.LabelFrame(detail_frame, text="步骤12快捷操作", padding=6)
        step12_ops.grid(row=4, column=0, sticky="w", pady=(0, 8))
        self.workflow_add_point_btn = ttk.Button(step12_ops, text="添加标记点", command=self.add_marker_point)
        self.workflow_add_point_btn.pack(side="left", padx=(0, 4))
        self.workflow_remove_point_btn = ttk.Button(step12_ops, text="删除标记点", command=self.remove_marker_point)
        self.workflow_remove_point_btn.pack(side="left", padx=(0, 4))
        self.workflow_sync_point_btn = ttk.Button(step12_ops, text="同步控制点", command=self.request_points_snapshot)
        self.workflow_sync_point_btn.pack(side="left", padx=(0, 4))
        self.workflow_sync_required_btn = ttk.Button(step12_ops, text="读取所需点数", command=self.request_required_points)
        self.workflow_sync_required_btn.pack(side="left")

        nav_frame = ttk.Frame(detail_frame)
        nav_frame.grid(row=5, column=0, sticky="w")
        self.workflow_prev_btn = ttk.Button(nav_frame, text="上一步", command=self.workflow_prev_step)
        self.workflow_prev_btn.pack(side="left", padx=(0, 6))
        self.workflow_next_btn = ttk.Button(nav_frame, text="下一步", command=self.workflow_next_step)
        self.workflow_next_btn.pack(side="left")

    def build_workflow_steps(self):
        return self.workflow_state_service.build_workflow_steps()

    def init_workflow_state(self):
        self.workflow_state_service.init_workflow_state()

    def workflow_reset_progress(self):
        self.workflow_state_service.workflow_reset_progress()

    def workflow_initial_status(self, step):
        return self.workflow_state_service.workflow_initial_status(step)

    def workflow_status_text(self, status):
        return self.workflow_state_service.workflow_status_text(status)

    def workflow_get_step(self, step_no):
        return self.workflow_state_service.workflow_get_step(step_no)

    def workflow_is_unlocked(self, step_no):
        return self.workflow_state_service.workflow_is_unlocked(step_no)

    def workflow_set_current_step(self, step_no):
        self.workflow_state_service.workflow_set_current_step(step_no)

    def on_workflow_step_selected(self, _event=None):
        self.workflow_state_service.on_workflow_step_selected(_event)

    def workflow_refresh_step_tree(self):
        self.workflow_state_service.workflow_refresh_step_tree()

    def workflow_update_detail_panel(self):
        self.workflow_state_service.workflow_update_detail_panel()

    def workflow_update_buttons(self):
        self.workflow_state_service.workflow_update_buttons()

    def workflow_set_step_status(self, step_no, status, message=None):
        self.workflow_state_service.workflow_set_step_status(step_no, status, message)

    def workflow_unlock_next_step(self, step_no):
        self.workflow_state_service.workflow_unlock_next_step(step_no)

    def workflow_mark_step_done(self, step_no, message):
        self.workflow_state_service.workflow_mark_step_done(step_no, message)

    def workflow_mark_current_done_manual(self):
        self.workflow_state_service.workflow_mark_current_done_manual()

    def workflow_prev_step(self):
        self.workflow_state_service.workflow_prev_step()

    def workflow_next_step(self):
        self.workflow_state_service.workflow_next_step()

    def workflow_execute_current_step(self):
        self.workflow_state_service.workflow_execute_current_step()

    def workflow_start_action(self, step):
        self.workflow_state_service.workflow_start_action(step)

    def workflow_fail_action(self, step_no, message):
        self.workflow_state_service.workflow_fail_action(step_no, message)

    def workflow_finish_action(self, step_no, message):
        self.workflow_state_service.workflow_finish_action(step_no, message)

    def workflow_is_action_active(self, step_no, token):
        return self.workflow_state_service.workflow_is_action_active(step_no, token)

    def refresh_workflow_runtime_summary(self):
        self.workflow_state_service.refresh_workflow_runtime_summary()

    def schedule_workflow_runtime_refresh(self):
        self.workflow_state_service.schedule_workflow_runtime_refresh()

    def browse_folder(self):
        """浏览并选择文件夹"""
        folder = filedialog.askdirectory(title="选择包含 OBJ 和 TXT 文件的文件夹")
        if folder:
            self.folder_path.set(folder)
            self.refresh_files()

    def refresh_files(self):
        self.file_inspection_service.refresh_files()

    def show_model_debug_info(self):
        self.file_inspection_service.show_model_debug_info()

    def check_files(self):
        self.file_inspection_service.check_files()

    def test_connection(self):
        self.upload_service.test_connection()

    def test_connection_thread(self, ip, port):
        self.upload_service.test_connection_thread(ip, port)

    def send_all_files(self):
        self.upload_service.send_all_files()

    def send_files_thread(self, ip, port):
        self.upload_service.send_files_thread(ip, port)

    def send_file_single_connection(self, sock, file_path):
        self.upload_service.send_file_single_connection(sock, file_path)

    def update_marker_count(self, delta=0, reset=False):
        """更新并显示当前标记点个数（基于本客户端操作计数）"""
        if reset:
            self.marker_count = 0
        else:
            self.marker_count = max(0, self.marker_count + delta)
        self.marker_count_label.config(text=f"当前标记点个数: {self.marker_count}")

    def add_marker_point(self):
        self.send_control_command("add_point", success_callback=self.on_add_point_success)

    def remove_marker_point(self):
        self.send_control_command("remove_point", success_callback=self.on_remove_point_success)

    def register_points(self):
        self.send_control_command("register")
        start_ms = int(time.time() * 1000)
        self.control_log("ℹ️ register 已发送，等待配准质量更新")
        self.poll_register_quality_until_updated(start_ms=start_ms)

    def run_icp_refine(self):
        self.send_control_command(
            "icp_refine",
            success_callback=self.on_icp_refine_success,
            extra_payload={"icp_iterations": 20, "icp_max_corr_mm": 20.0}
        )

    def request_icp_quality(self):
        self.send_control_command("get_icp_quality", success_callback=self.on_get_icp_quality_success)

    def run_tms_treat(self):
        self.send_control_command(
            "tms_treat",
            success_callback=self.on_tms_treat_success,
            extra_payload={
                "target_name": "F3",
                "position_threshold_mm": 5.0,
                "angle_threshold_deg": 10.0,
            }
        )

    def request_tms_state(self):
        self.send_control_command("get_tms_state", success_callback=self.on_get_tms_state_success)

    def close_hololens_app(self):
        # 当前 Unity 服务端默认不一定实现 close/quit 指令；仍发送尝试
        self.send_control_command("close")

    def enable_mock_mode(self):
        self.send_control_command(
            "set_mock_mode",
            success_callback=self.on_set_mock_mode_success,
            extra_payload={"mock_enabled": True}
        )

    def disable_mock_mode(self):
        self.send_control_command(
            "set_mock_mode",
            success_callback=self.on_set_mock_mode_success,
            extra_payload={"mock_enabled": False}
        )

    def run_mock_flow(self):
        self.send_control_command(
            "run_mock_flow",
            success_callback=self.on_run_mock_flow_success,
            extra_payload={"mock_seed_points": True}
        )

    def add_test_points(self):
        self.send_control_command(
            "add_test_point",
            success_callback=self.on_add_test_points_success
        )

    def move_probe_up(self):
        step_mm = self.get_move_step_mm()
        if step_mm is None:
            return
        self.send_control_command(
            "move_probe_up",
            success_callback=self.on_move_probe_success,
            extra_payload={"step_mm": step_mm, "move_frame": self.get_move_frame()}
        )

    def move_probe_down(self):
        step_mm = self.get_move_step_mm()
        if step_mm is None:
            return
        self.send_control_command(
            "move_probe_down",
            success_callback=self.on_move_probe_success,
            extra_payload={"step_mm": step_mm, "move_frame": self.get_move_frame()}
        )

    def move_probe_left(self):
        step_mm = self.get_move_step_mm()
        if step_mm is None:
            return
        self.send_control_command(
            "move_probe_left",
            success_callback=self.on_move_probe_success,
            extra_payload={"step_mm": step_mm, "move_frame": self.get_move_frame()}
        )

    def move_probe_right(self):
        step_mm = self.get_move_step_mm()
        if step_mm is None:
            return
        self.send_control_command(
            "move_probe_right",
            success_callback=self.on_move_probe_success,
            extra_payload={"step_mm": step_mm, "move_frame": self.get_move_frame()}
        )

    def reset_probe_offset(self):
        self.send_control_command("reset_probe_offset", success_callback=self.on_probe_state_success)

    def get_move_step_mm(self):
        raw = self.move_step_mm_entry.get().strip()
        try:
            mm = float(raw)
        except ValueError:
            messagebox.showerror("错误", "移动步长必须是数字")
            return None

        if mm <= 0:
            messagebox.showerror("错误", "移动步长必须大于 0")
            return None
        if mm > 20:
            messagebox.showerror("错误", "移动步长不能大于 20mm")
            return None
        return mm

    def set_step_preset(self, mm):
        self.move_step_mm_entry.delete(0, "end")
        self.move_step_mm_entry.insert(0, f"{float(mm):.1f}")
        self.control_log(f"🧭 移动步长预设: {float(mm):.1f}mm")

    def get_move_frame(self):
        frame = (self.move_frame_var.get() or "world").strip().lower()
        return "local" if frame == "local" else "world"

    def save_runtime_state(self):
        self.send_control_command("save_runtime_state", success_callback=self.on_runtime_state_saved)

    def load_runtime_state(self):
        self.send_control_command("load_runtime_state", success_callback=self.on_runtime_state_loaded)

    def request_probe_state(self, retry=0):
        self.send_control_command(
            "get_probe_state",
            success_callback=lambda response: self.on_probe_state_success(response, retry)
        )

    def test_control_roundtrip(self):
        def _cb(response):
            if response:
                self.log(f"✅ 控制回包可用: {json.dumps(response, ensure_ascii=False)}")
                self._set_status_text("控制回包正常")
            else:
                self.log("⚠️ 控制命令可达，但未收到回包（可能目标为旧版服务端）")
                self._set_status_text("未收到控制回包")
        self.send_control_command("ping", success_callback=_cb)

    def export_probe_state_csv(self):
        if not self.probe_state_history:
            messagebox.showinfo("提示", "暂无探针状态记录可导出")
            return
        save_path = filedialog.asksaveasfilename(
            title="导出探针状态CSV",
            defaultextension=".csv",
            filetypes=[("CSV 文件", "*.csv"), ("所有文件", "*.*")]
        )
        if not save_path:
            return
        try:
            with open(save_path, "w", newline="", encoding="utf-8-sig") as f:
                writer = csv.DictWriter(
                    f,
                    fieldnames=["timestamp", "display_x", "display_y", "display_z", "raw_x", "raw_y", "raw_z", "offset_x", "offset_y", "offset_z"]
                )
                writer.writeheader()
                writer.writerows(self.probe_state_history)
            self.control_log(f"📤 探针状态CSV导出完成: {save_path}, rows={len(self.probe_state_history)}")
        except Exception as e:
            self.control_log(f"❌ 导出CSV失败: {e}")

    def refresh_points_tree(self):
        for item in self.points_tree.get_children():
            self.points_tree.delete(item)

        for idx, (x, y, z) in enumerate(self.control_points, 1):
            self.points_tree.insert("", "end", values=(idx, f"{x:.4f}", f"{y:.4f}", f"{z:.4f}"))

    def refresh_models_panel(self):
        self.model_panel_service.refresh_models_panel()

    def change_model_color(self, display_name, model_name, child_name, cur_r, cur_g, cur_b):
        self.model_panel_service.change_model_color(display_name, model_name, child_name, cur_r, cur_g, cur_b)

    def cycle_model_opacity(self, display_name, model_name, child_name):
        self.model_panel_service.cycle_model_opacity(display_name, model_name, child_name)

    def on_model_action_done(self, action, model_name, response=None):
        self.model_panel_service.on_model_action_done(action, model_name, response)

    def alpha_to_percent(self, alpha):
        return self.model_panel_service.alpha_to_percent(alpha)

    def percent_to_alpha(self, percent):
        return self.model_panel_service.percent_to_alpha(percent)

    def set_control_status(self, text):
        self.root.after(0, lambda: self.control_state_var.set(f"控制端状态: {text}"))

    def _set_health_text(self, text):
        self.root.after(0, lambda t=text: self.health_var.set(t))

    def control_log(self, message):
        if not self.client_log_enabled_var.get():
            return
        stamp = datetime.now().strftime("%H:%M:%S.%f")[:-3]
        line = f"[{stamp}] {message}"
        self._append_control_log(line)

    def _append_control_log(self, line):
        def _log():
            self.control_log_text.config(state="normal")
            self.control_log_text.insert("end", line + "\n")
            self.control_log_text.see("end")
            self.control_log_text.config(state="disabled")
        self.root.after(0, _log)

    def clear_control_log(self):
        self.control_log_text.config(state="normal")
        self.control_log_text.delete(1.0, "end")
        self.control_log_text.config(state="disabled")

    def copy_control_log(self):
        text = self.control_log_text.get("1.0", "end-1c")
        self.root.clipboard_clear()
        self.root.clipboard_append(text)
        self.control_log("✅ 已复制控制日志到剪贴板")

    def log(self, message):
        """添加日志"""
        if not self.client_log_enabled_var.get():
            return
        def _log():
            self.log_text.config(state="normal")
            self.log_text.insert("end", message + "\n")
            self.log_text.see("end")
            self.log_text.config(state="disabled")

        self.root.after(0, _log)

    def clear_log(self):
        """清空日志"""
        self.log_text.config(state="normal")
        self.log_text.delete(1.0, "end")
        self.log_text.config(state="disabled")

    @staticmethod
    def format_size(size):
        """格式化文件大小"""
        for unit in ['B', 'KB', 'MB', 'GB']:
            if size < 1024.0:
                return f"{size:.2f} {unit}"
            size /= 1024.0
        return f"{size:.2f} TB"


def main():
    root = tk.Tk()
    app = HoloLensModelSender(root)
    root.mainloop()


def run_self_check():
    required_modules = [
        "control_client",
        "workflow_config",
        "workflow_actions",
        "workflow_state_service",
        "control_callback_service",
        "control_orchestrator_service",
        "model_panel_service",
        "upload_service",
        "file_inspection_service",
        "app_protocol",
        "ui_messages",
        "ui_layout",
    ]
    failed = []
    for name in required_modules:
        try:
            importlib.import_module(name)
            print(f"[OK] {name}")
        except Exception as ex:
            failed.append((name, str(ex)))
            print(f"[FAIL] {name}: {ex}")
    if failed:
        print(f"self-check failed: {len(failed)} module(s)")
        return 1
    print("self-check passed")
    return 0


if __name__ == "__main__":
    if "--self-check" in sys.argv:
        raise SystemExit(run_self_check())
    main()

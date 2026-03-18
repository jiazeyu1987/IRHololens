#!/usr/bin/env python3
"""
HoloLens 模型发送器
将 OBJ 和 TXT 文件发送到 HoloLens 2 设备
"""

import os
import socket
import struct
import threading
import json
import time
import csv
from datetime import datetime
import tkinter as tk
from tkinter import ttk, filedialog, messagebox, scrolledtext, colorchooser
from pathlib import Path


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
        self.control_sock = None
        self.control_reader = None
        self.control_writer = None
        self.control_target = None
        self.control_lock = threading.Lock()
        self.control_req_lock = threading.Lock()
        self.control_req_seq = 0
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

        self.root.protocol("WM_DELETE_WINDOW", self.on_close)

        self.create_widgets()

    def create_widgets(self):
        """创建界面组件"""
        title_label = ttk.Label(
            self.root,
            text="HoloLens 2 IR 追踪系统 - 模型发送器",
            font=("Arial", 14, "bold")
        )
        title_label.pack(pady=10)

        self.control_state_var = tk.StringVar(value="控制端状态: 未连接")

        ip_frame = ttk.LabelFrame(self.root, text="设备与连接", padding=10)
        ip_frame.pack(fill="x", padx=10, pady=5)

        ttk.Label(ip_frame, text="IP 地址:").grid(row=0, column=0, padx=5, sticky="w")
        self.ip_entry = ttk.Entry(ip_frame, width=18)
        self.ip_entry.insert(0, "127.0.0.1")
        self.ip_entry.grid(row=0, column=1, padx=5, sticky="w")

        ttk.Label(ip_frame, text="上传端口:").grid(row=0, column=2, padx=5, sticky="w")
        self.port_entry = ttk.Entry(ip_frame, width=8)
        self.port_entry.insert(0, str(self.port))
        self.port_entry.grid(row=0, column=3, padx=5, sticky="w")

        ttk.Label(ip_frame, text="控制端口:").grid(row=0, column=4, padx=5, sticky="w")
        self.control_port_entry = ttk.Entry(ip_frame, width=8)
        self.control_port_entry.insert(0, str(self.control_port))
        self.control_port_entry.grid(row=0, column=5, padx=5, sticky="w")

        ttk.Label(ip_frame, text="文件延迟(秒):").grid(row=0, column=6, padx=5, sticky="w")
        self.delay_entry = ttk.Entry(ip_frame, width=8)
        self.delay_entry.insert(0, "2.0")
        self.delay_entry.grid(row=0, column=7, padx=5, sticky="w")

        connect_btn = ttk.Button(ip_frame, text="连接控制端", command=self.connect_control)
        connect_btn.grid(row=0, column=8, padx=5)
        disconnect_btn = ttk.Button(ip_frame, text="断开控制端", command=self.disconnect_control)
        disconnect_btn.grid(row=0, column=9, padx=5)
        ttk.Label(ip_frame, textvariable=self.control_state_var).grid(row=0, column=10, padx=10, sticky="w")
        ttk.Checkbutton(
            ip_frame,
            text="日志开关(前后端)",
            variable=self.client_log_enabled_var,
            command=self.on_toggle_log_switch
        ).grid(row=1, column=0, columnspan=4, padx=5, pady=(6, 0), sticky="w")
        ttk.Label(ip_frame, textvariable=self.health_var).grid(row=1, column=4, columnspan=7, padx=5, pady=(6, 0), sticky="w")

        self.notebook = ttk.Notebook(self.root)
        self.notebook.pack(fill="both", expand=True, padx=10, pady=5)

        workflow_tab = ttk.Frame(self.notebook)
        upload_tab = ttk.Frame(self.notebook)
        control_tab = ttk.Frame(self.notebook)
        self.notebook.add(workflow_tab, text="流程向导(1-18)")
        self.notebook.add(upload_tab, text="模型上传")
        self.notebook.add(control_tab, text="控制与配准")
        self.workflow_tab = workflow_tab

        folder_frame = ttk.LabelFrame(upload_tab, text="选择模型文件夹", padding=10)
        folder_frame.pack(fill="x", padx=5, pady=5)

        self.folder_path = tk.StringVar()
        folder_entry = ttk.Entry(folder_frame, textvariable=self.folder_path, width=50)
        folder_entry.grid(row=0, column=0, padx=5, sticky="ew")

        browse_btn = ttk.Button(folder_frame, text="浏览...", command=self.browse_folder)
        browse_btn.grid(row=0, column=1, padx=5)
        refresh_btn = ttk.Button(folder_frame, text="刷新文件列表", command=self.refresh_files)
        refresh_btn.grid(row=0, column=2, padx=5)
        test_conn_btn = ttk.Button(folder_frame, text="测试上传连接", command=self.test_connection)
        test_conn_btn.grid(row=0, column=3, padx=5)
        folder_frame.columnconfigure(0, weight=1)

        list_frame = ttk.LabelFrame(upload_tab, text="待发送文件", padding=10)
        list_frame.pack(fill="both", expand=True, padx=5, pady=5)

        columns = ("filename", "size", "type")
        self.file_tree = ttk.Treeview(list_frame, columns=columns, show="headings", height=10)
        self.file_tree.heading("filename", text="文件名")
        self.file_tree.heading("size", text="大小")
        self.file_tree.heading("type", text="类型")
        self.file_tree.column("filename", width=320)
        self.file_tree.column("size", width=100)
        self.file_tree.column("type", width=100)
        scrollbar = ttk.Scrollbar(list_frame, orient="vertical", command=self.file_tree.yview)
        self.file_tree.configure(yscrollcommand=scrollbar.set)
        self.file_tree.pack(side="left", fill="both", expand=True)
        scrollbar.pack(side="right", fill="y")

        upload_btn_frame = ttk.Frame(upload_tab)
        upload_btn_frame.pack(fill="x", padx=5, pady=5)

        self.send_btn = ttk.Button(upload_btn_frame, text="发送全部文件", command=self.send_all_files, state="disabled")
        self.send_btn.pack(side="left", padx=5)
        debug_btn = ttk.Button(upload_btn_frame, text="💡 模型加载诊断", command=self.show_model_debug_info)
        debug_btn.pack(side="left", padx=5)
        check_btn = ttk.Button(upload_btn_frame, text="📋 检查文件", command=self.check_files)
        check_btn.pack(side="left", padx=5)
        clear_btn = ttk.Button(upload_btn_frame, text="清空日志", command=self.clear_log)
        clear_btn.pack(side="left", padx=5)
        self.progress = ttk.Progressbar(upload_btn_frame, mode="determinate", length=220)
        self.progress.pack(side="right", padx=5)

        log_frame = ttk.LabelFrame(upload_tab, text="日志", padding=10)
        log_frame.pack(fill="both", expand=True, padx=5, pady=5)
        self.log_text = scrolledtext.ScrolledText(log_frame, height=10, state="disabled")
        self.log_text.pack(fill="both", expand=True)

        move_tab = ttk.Frame(self.notebook)
        self.notebook.add(move_tab, text="探针移动")

        register_frame = ttk.LabelFrame(control_tab, text="配准相关", padding=10)
        register_frame.pack(fill="x", padx=5, pady=5)
        self.required_points_var = tk.StringVar(value="所需控制点: 未知")
        self.required_points_label = ttk.Label(register_frame, textvariable=self.required_points_var)
        self.required_points_label.grid(row=0, column=0, padx=5, sticky="w")
        ttk.Label(register_frame, textvariable=self.register_quality_var).grid(row=0, column=1, padx=8, sticky="w")
        ttk.Button(register_frame, text="读取所需点数", command=self.request_required_points).grid(row=0, column=2, padx=5, pady=2)
        ttk.Button(register_frame, text="配准", command=self.register_points).grid(row=0, column=3, padx=5, pady=2)
        ttk.Button(register_frame, text="ICP精配准", command=self.run_icp_refine).grid(row=0, column=4, padx=5, pady=2)
        ttk.Button(register_frame, text="读取配准质量", command=self.request_register_quality).grid(row=0, column=5, padx=5, pady=2)
        ttk.Button(register_frame, text="保存运行状态", command=self.save_runtime_state).grid(row=0, column=6, padx=5, pady=2)
        ttk.Button(register_frame, text="恢复运行状态", command=self.load_runtime_state).grid(row=0, column=7, padx=5, pady=2)
        ttk.Button(register_frame, text="关闭HoloLens", command=self.close_hololens_app).grid(row=0, column=8, padx=5, pady=2)
        ttk.Button(register_frame, text="开启Mock模式", command=self.enable_mock_mode).grid(row=1, column=0, padx=5, pady=2)
        ttk.Button(register_frame, text="关闭Mock模式", command=self.disable_mock_mode).grid(row=1, column=1, padx=5, pady=2)
        ttk.Button(register_frame, text="一键Mock流程", command=self.run_mock_flow).grid(row=1, column=2, padx=5, pady=2)
        ttk.Button(register_frame, text="生成Mock点", command=self.add_test_points).grid(row=1, column=3, padx=5, pady=2)
        ttk.Label(register_frame, textvariable=self.mock_mode_var).grid(row=1, column=4, columnspan=5, padx=8, sticky="w")

        head_track_frame = ttk.LabelFrame(control_tab, text="头动跟踪(步骤15/16)", padding=10)
        head_track_frame.pack(fill="x", padx=5, pady=5)
        ttk.Label(head_track_frame, text="头带工具ID(可选):").grid(row=0, column=0, padx=5, pady=2, sticky="w")
        ttk.Entry(head_track_frame, textvariable=self.head_tool_id_var, width=24).grid(row=0, column=1, padx=5, pady=2, sticky="w")
        ttk.Checkbutton(head_track_frame, text="mark", variable=self.head_track_include_mark_var).grid(row=0, column=2, padx=5, pady=2, sticky="w")
        ttk.Checkbutton(head_track_frame, text="skin", variable=self.head_track_include_skin_var).grid(row=0, column=3, padx=5, pady=2, sticky="w")
        ttk.Checkbutton(head_track_frame, text="brain", variable=self.head_track_include_brain_var).grid(row=0, column=4, padx=5, pady=2, sticky="w")
        ttk.Checkbutton(head_track_frame, text="mask", variable=self.head_track_include_mask_var).grid(row=0, column=5, padx=5, pady=2, sticky="w")

        ttk.Button(head_track_frame, text="绑定头带参考", command=self.bind_head_reference).grid(row=1, column=0, padx=5, pady=4, sticky="w")
        ttk.Button(head_track_frame, text="开启头动跟踪", command=self.start_head_tracking).grid(row=1, column=1, padx=5, pady=4, sticky="w")
        ttk.Button(head_track_frame, text="停止头动跟踪", command=self.stop_head_tracking).grid(row=1, column=2, padx=5, pady=4, sticky="w")
        ttk.Button(head_track_frame, text="查询跟踪状态", command=self.request_head_tracking_state).grid(row=1, column=3, padx=5, pady=4, sticky="w")

        ttk.Label(head_track_frame, textvariable=self.head_tracking_state_var).grid(
            row=2, column=0, columnspan=6, padx=5, pady=(4, 0), sticky="w"
        )

        points_frame = ttk.LabelFrame(control_tab, text="控制点与模型列表", padding=10)
        points_frame.pack(fill="both", expand=False, padx=10, pady=5)

        points_left = ttk.Frame(points_frame)
        points_left.pack(side="left", fill="both", expand=True)
        points_right = ttk.Frame(points_frame)
        points_right.pack(side="left", fill="both", expand=True, padx=(8, 0))

        points_left_header = ttk.Frame(points_left)
        points_left_header.pack(fill="x", pady=(0, 4))
        ttk.Label(points_left_header, text="控制点列表(HoloLens真实坐标)").pack(side="left")
        self.marker_count_label = ttk.Label(points_left_header, text=f"当前标记点个数: {self.marker_count}")
        self.marker_count_label.pack(side="left", padx=8)
        ttk.Button(points_left_header, text="添加标记点", command=self.add_marker_point).pack(side="left", padx=2)
        ttk.Button(points_left_header, text="删除标记点", command=self.remove_marker_point).pack(side="left", padx=2)
        ttk.Button(points_left_header, text="同步控制点", command=self.request_points_snapshot).pack(side="left", padx=2)

        self.points_tree = ttk.Treeview(
            points_left,
            columns=("index", "x", "y", "z"),
            show="headings",
            height=6
        )
        self.points_tree.heading("index", text="#")
        self.points_tree.heading("x", text="X")
        self.points_tree.heading("y", text="Y")
        self.points_tree.heading("z", text="Z")

        self.points_tree.column("index", width=50, anchor="center")
        self.points_tree.column("x", width=120, anchor="center")
        self.points_tree.column("y", width=120, anchor="center")
        self.points_tree.column("z", width=120, anchor="center")

        points_scrollbar = ttk.Scrollbar(points_left, orient="vertical", command=self.points_tree.yview)
        self.points_tree.configure(yscrollcommand=points_scrollbar.set)

        self.points_tree.pack(side="left", fill="both", expand=True)
        points_scrollbar.pack(side="right", fill="y")

        models_top = ttk.Frame(points_right)
        models_top.pack(fill="x", pady=(0, 4))
        ttk.Label(models_top, text="模型列表(已上传)").pack(side="left")
        ttk.Button(models_top, text="读取模型列表", command=self.request_models_snapshot).pack(side="left", padx=8)

        models_header = ttk.Frame(points_right)
        models_header.pack(fill="x")
        ttk.Label(models_header, text="模型", width=12).pack(side="left", padx=(0, 4))
        ttk.Label(models_header, text="颜色", width=10).pack(side="left", padx=(0, 4))
        ttk.Label(models_header, text="透明度", width=10).pack(side="left")

        models_canvas_wrap = ttk.Frame(points_right)
        models_canvas_wrap.pack(fill="both", expand=True)
        self.models_canvas = tk.Canvas(models_canvas_wrap, height=170, highlightthickness=0)
        self.models_canvas.pack(side="left", fill="both", expand=True)
        models_scrollbar = ttk.Scrollbar(models_canvas_wrap, orient="vertical", command=self.models_canvas.yview)
        models_scrollbar.pack(side="right", fill="y")
        self.models_canvas.configure(yscrollcommand=models_scrollbar.set)
        self.models_rows_frame = ttk.Frame(self.models_canvas)
        self.models_canvas_window = self.models_canvas.create_window((0, 0), window=self.models_rows_frame, anchor="nw")
        self.models_rows_frame.bind(
            "<Configure>",
            lambda e: self.models_canvas.configure(scrollregion=self.models_canvas.bbox("all"))
        )
        self.models_canvas.bind(
            "<Configure>",
            lambda e: self.models_canvas.itemconfigure(self.models_canvas_window, width=e.width)
        )

        move_frame = ttk.LabelFrame(move_tab, text="探针移动", padding=10)
        move_frame.pack(fill="x", padx=10, pady=10)
        ttk.Label(move_frame, text="移动步长(mm):").grid(row=0, column=0, padx=(5, 2), pady=2, sticky="e")
        self.move_step_mm_entry = ttk.Entry(move_frame, width=10)
        self.move_step_mm_entry.insert(0, "1.0")
        self.move_step_mm_entry.grid(row=0, column=1, padx=2, pady=2, sticky="w")
        ttk.Button(move_frame, text="1mm", command=lambda: self.set_step_preset(1.0)).grid(row=0, column=2, padx=2, pady=2)
        ttk.Button(move_frame, text="5mm", command=lambda: self.set_step_preset(5.0)).grid(row=0, column=3, padx=2, pady=2)
        ttk.Button(move_frame, text="10mm", command=lambda: self.set_step_preset(10.0)).grid(row=0, column=4, padx=2, pady=2)
        ttk.Label(move_frame, text="坐标系:").grid(row=0, column=5, padx=(10, 2), pady=2, sticky="e")
        self.move_frame_var = tk.StringVar(value="world")
        self.move_frame_combo = ttk.Combobox(move_frame, textvariable=self.move_frame_var, values=["world", "local"], width=8, state="readonly")
        self.move_frame_combo.grid(row=0, column=6, padx=2, pady=2, sticky="w")

        ttk.Button(move_frame, text="探针上移(+步长)", command=self.move_probe_up).grid(row=1, column=0, padx=5, pady=6)
        ttk.Button(move_frame, text="探针下移(-步长)", command=self.move_probe_down).grid(row=1, column=1, padx=5, pady=6)
        ttk.Button(move_frame, text="探针左移(-步长)", command=self.move_probe_left).grid(row=1, column=2, padx=5, pady=6)
        ttk.Button(move_frame, text="探针右移(+步长)", command=self.move_probe_right).grid(row=1, column=3, padx=5, pady=6)
        ttk.Button(move_frame, text="偏移归零", command=self.reset_probe_offset).grid(row=1, column=4, padx=5, pady=6)
        ttk.Button(move_frame, text="导出探针CSV", command=self.export_probe_state_csv).grid(row=1, column=5, padx=5, pady=6)

        control_log_frame = ttk.LabelFrame(control_tab, text="控制日志", padding=10)
        control_log_frame.pack(fill="both", expand=True, padx=10, pady=5)

        self.control_log_text = scrolledtext.ScrolledText(control_log_frame, height=10, state="disabled")
        self.control_log_text.pack(fill="both", expand=True)

        control_log_btns = ttk.Frame(control_tab)
        control_log_btns.pack(fill="x", padx=10, pady=(0, 5))
        ttk.Button(control_log_btns, text="复制控制日志", command=self.copy_control_log).pack(side="left", padx=5)
        ttk.Button(control_log_btns, text="清空控制日志", command=self.clear_control_log).pack(side="left", padx=5)
        ttk.Button(control_log_btns, text="导出探针CSV", command=self.export_probe_state_csv).pack(side="left", padx=5)

        self.status_label = ttk.Label(
            control_tab,
            text="就绪",
            relief="sunken",
            anchor="w"
        )
        self.status_label.pack(fill="x", padx=10, pady=(0, 5))

        self.create_workflow_tab(self.workflow_tab)
        self.init_workflow_state()
        self.refresh_workflow_runtime_summary()
        self.schedule_workflow_runtime_refresh()
        self.notebook.select(self.workflow_tab)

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
        manual_tip = "该步骤在 Slicer 侧完成，完成后点击“标记完成(人工)”。"
        return [
            {"step_no": 1, "title": "导入患者MRI数据", "description": manual_tip, "step_type": "manual"},
            {"step_no": 2, "title": "使用JF3识别F3点", "description": manual_tip, "step_type": "manual"},
            {"step_no": 3, "title": "使用BrainS分割皮肤模型", "description": manual_tip, "step_type": "manual"},
            {"step_no": 4, "title": "使用MRRegister分割脑Mask与脑模型", "description": manual_tip, "step_type": "manual"},
            {"step_no": 5, "title": "在皮肤上标记左眼/右眼/鼻尖/嘴角", "description": manual_tip, "step_type": "manual"},
            {"step_no": 6, "title": "在MRRegister中加载MNI模板", "description": manual_tip, "step_type": "manual"},
            {"step_no": 7, "title": "执行模板与脑Mask配准", "description": manual_tip, "step_type": "manual"},
            {"step_no": 8, "title": "将F3/皮肤/Mask/脑统一到MNI", "description": manual_tip, "step_type": "manual"},
            {"step_no": 9, "title": "导出皮肤与脑模型OBJ", "description": manual_tip, "step_type": "manual"},
            {"step_no": 10, "title": "导出F3与四个Mark点坐标", "description": manual_tip, "step_type": "manual"},
            {
                "step_no": 11,
                "title": "打开HoloLens并加载导出模型/点",
                "description": "执行本步将连接控制端并上传当前文件列表，然后自动同步模型列表。",
                "step_type": "action",
                "action_key": "step11",
            },
            {
                "step_no": 12,
                "title": "采集左眼/右眼/鼻尖/嘴角真实点",
                "description": "执行本步会同步“所需点数”和“控制点列表”。当控制点数量达到要求时自动通过。",
                "step_type": "action",
                "action_key": "step12",
            },
            {
                "step_no": 13,
                "title": "执行点对点刚体配准",
                "description": "执行本步将触发 register 并轮询配准质量，显示 OK 后自动通过。",
                "step_type": "action",
                "action_key": "step13",
            },
            {
                "step_no": 14,
                "title": "执行表面ICP精配准",
                "description": "执行本步将触发 icp_refine 精配准；无反光球时在Mock模式下使用虚拟表面点集。",
                "step_type": "action",
                "action_key": "step14",
            },
            {
                "step_no": 15,
                "title": "绑定头带参考并记录初始位姿",
                "description": "执行本步将调用 bind_head_reference，并等待 head_reference_bound = true。",
                "step_type": "action",
                "action_key": "step15",
            },
            {
                "step_no": 16,
                "title": "启动头动跟踪并更新模型位姿",
                "description": "执行本步将调用 start_head_tracking，并等待 head_tracking_enabled = true。",
                "step_type": "action",
                "action_key": "step16",
            },
            {
                "step_no": 17,
                "title": "将TMS探头对齐到F3目标位姿",
                "description": "该步骤为现场操作步骤，完成后点击“标记完成(人工)”。",
                "step_type": "manual",
            },
            {
                "step_no": 18,
                "title": "达到阈值后执行TMS治疗",
                "description": "执行本步将调用 tms_treat 阈值判定并触发虚拟治疗（无真实TMS设备时走模拟）。",
                "step_type": "action",
                "action_key": "step18",
            },
        ]

    def init_workflow_state(self):
        self.workflow_steps = self.build_workflow_steps()
        self.workflow_step_map = {step["step_no"]: step for step in self.workflow_steps}
        self.workflow_status_map = {}
        self.workflow_message_map = {}
        self.workflow_action_token += 1

        for step in self.workflow_steps:
            step_no = int(step["step_no"])
            self.workflow_status_map[step_no] = "locked"
            self.workflow_message_map[step_no] = ""

        first_step = self.workflow_get_step(1)
        if first_step is not None:
            self.workflow_status_map[1] = self.workflow_initial_status(first_step)

        self.workflow_current_step_no = 1
        self.workflow_selected_step_no = 1
        self.latest_register_ok = None
        self.latest_register_message = "not_ready"
        self.refresh_workflow_runtime_summary()
        self.workflow_refresh_step_tree()
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_reset_progress(self):
        if not messagebox.askyesno("确认", "确定要重置流程进度吗？"):
            return
        self.init_workflow_state()
        self.control_log("🔄 流程进度已重置")

    def workflow_initial_status(self, step):
        if step.get("step_type") == "pending_impl":
            return "pending_impl"
        return "ready"

    def workflow_status_text(self, status):
        mapping = {
            "locked": "未解锁",
            "ready": "待执行",
            "running": "执行中",
            "done": "已完成",
            "blocked": "待处理",
            "pending_impl": "待实现",
        }
        return mapping.get(status, status)

    def workflow_get_step(self, step_no):
        return self.workflow_step_map.get(int(step_no))

    def workflow_is_unlocked(self, step_no):
        return self.workflow_status_map.get(int(step_no), "locked") != "locked"

    def workflow_set_current_step(self, step_no):
        step_no = int(step_no)
        if not self.workflow_is_unlocked(step_no):
            messagebox.showwarning("提示", f"步骤{step_no}尚未解锁，请先完成前序步骤。")
            return
        self.workflow_selected_step_no = step_no
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()
        self.workflow_refresh_step_tree()

    def on_workflow_step_selected(self, _event=None):
        if self.workflow_step_tree is None:
            return
        selected = self.workflow_step_tree.selection()
        if not selected:
            return
        try:
            step_no = int(selected[0])
        except Exception:
            return
        if not self.workflow_is_unlocked(step_no):
            self.workflow_refresh_step_tree()
            return
        self.workflow_selected_step_no = step_no
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_refresh_step_tree(self):
        if self.workflow_step_tree is None:
            return
        selected_iid = str(self.workflow_selected_step_no)
        for iid in self.workflow_step_tree.get_children():
            self.workflow_step_tree.delete(iid)

        for step in self.workflow_steps:
            step_no = int(step["step_no"])
            title = step.get("title", "")
            status = self.workflow_status_text(self.workflow_status_map.get(step_no, "locked"))
            msg = self.workflow_message_map.get(step_no, "") or ""
            short_msg = msg if len(msg) <= 42 else (msg[:42] + "...")
            self.workflow_step_tree.insert(
                "",
                "end",
                iid=str(step_no),
                values=(step_no, title, status, short_msg)
            )

        if self.workflow_step_tree.exists(selected_iid):
            self.workflow_step_tree.selection_set(selected_iid)
            self.workflow_step_tree.focus(selected_iid)

    def workflow_update_detail_panel(self):
        selected_step = self.workflow_get_step(self.workflow_selected_step_no)
        if selected_step is None:
            return

        step_no = int(selected_step["step_no"])
        status_code = self.workflow_status_map.get(step_no, "locked")
        status_text = self.workflow_status_text(status_code)
        title = selected_step.get("title", "")
        desc = selected_step.get("description", "")
        result = self.workflow_message_map.get(step_no, "")
        if not result:
            result = "尚无执行结果。"

        self.workflow_detail_title_var.set(f"步骤 {step_no}: {title} [{status_text}]")
        self.workflow_detail_desc_var.set(desc)
        self.workflow_step_result_var.set(f"结果: {result}")

        current_step = self.workflow_get_step(self.workflow_current_step_no)
        current_title = current_step.get("title", "") if current_step else ""
        if self.workflow_selected_step_no == self.workflow_current_step_no:
            self.workflow_status_var.set(
                f"流程状态: 当前执行步骤 {self.workflow_current_step_no}/18 - {current_title}"
            )
        else:
            self.workflow_status_var.set(
                f"流程状态: 当前执行步骤 {self.workflow_current_step_no}/18 - {current_title} | 当前查看步骤 {self.workflow_selected_step_no}"
            )

    def workflow_update_buttons(self):
        selected_step = self.workflow_get_step(self.workflow_selected_step_no)
        if selected_step is None:
            return

        step_no = int(selected_step["step_no"])
        status_code = self.workflow_status_map.get(step_no, "locked")
        step_type = selected_step.get("step_type", "manual")
        is_current_selected = (self.workflow_selected_step_no == self.workflow_current_step_no)

        can_execute = (
            is_current_selected
            and step_type == "action"
            and status_code in ("ready", "blocked")
        )
        can_manual = (
            is_current_selected
            and step_type in ("manual", "pending_impl")
            and status_code in ("ready", "blocked", "pending_impl")
        )
        manual_text = "标记完成(人工)"
        if step_type == "pending_impl":
            manual_text = "标记完成(人工/待实现)"

        self.workflow_execute_btn.configure(state=("normal" if can_execute else "disabled"))
        self.workflow_manual_btn.configure(text=manual_text, state=("normal" if can_manual else "disabled"))

        prev_enabled = self.workflow_selected_step_no > 1
        self.workflow_prev_btn.configure(state=("normal" if prev_enabled else "disabled"))

        next_step_no = self.workflow_selected_step_no + 1
        next_enabled = self.workflow_is_unlocked(next_step_no)
        self.workflow_next_btn.configure(state=("normal" if next_enabled else "disabled"))

        step12_ops_enabled = (
            self.workflow_selected_step_no == 12
            and self.workflow_is_unlocked(12)
            and status_code != "locked"
        )
        state = "normal" if step12_ops_enabled else "disabled"
        self.workflow_add_point_btn.configure(state=state)
        self.workflow_remove_point_btn.configure(state=state)
        self.workflow_sync_point_btn.configure(state=state)
        self.workflow_sync_required_btn.configure(state=state)

    def workflow_set_step_status(self, step_no, status, message=None):
        step_no = int(step_no)
        self.workflow_status_map[step_no] = status
        if message is not None:
            self.workflow_message_map[step_no] = message
        self.workflow_refresh_step_tree()
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_unlock_next_step(self, step_no):
        next_no = int(step_no) + 1
        next_step = self.workflow_get_step(next_no)
        if next_step is None:
            return
        if self.workflow_status_map.get(next_no) == "locked":
            self.workflow_status_map[next_no] = self.workflow_initial_status(next_step)

    def workflow_mark_step_done(self, step_no, message):
        step_no = int(step_no)
        self.workflow_set_step_status(step_no, "done", message)
        self.workflow_unlock_next_step(step_no)

        next_no = step_no + 1
        if self.workflow_is_unlocked(next_no):
            self.workflow_current_step_no = next_no
            self.workflow_selected_step_no = next_no
        else:
            self.workflow_current_step_no = step_no
            self.workflow_selected_step_no = step_no

        self.workflow_refresh_step_tree()
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_mark_current_done_manual(self):
        step = self.workflow_get_step(self.workflow_current_step_no)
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
        self.control_log(f"✅ {msg}")

    def workflow_prev_step(self):
        prev_no = self.workflow_selected_step_no - 1
        if prev_no < 1:
            return
        self.workflow_selected_step_no = prev_no
        self.workflow_refresh_step_tree()
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_next_step(self):
        next_no = self.workflow_selected_step_no + 1
        if not self.workflow_is_unlocked(next_no):
            messagebox.showwarning("提示", "下一步尚未解锁。")
            return
        self.workflow_selected_step_no = next_no
        self.workflow_refresh_step_tree()
        self.workflow_update_detail_panel()
        self.workflow_update_buttons()

    def workflow_execute_current_step(self):
        step = self.workflow_get_step(self.workflow_current_step_no)
        if step is None:
            return

        if self.workflow_selected_step_no != self.workflow_current_step_no:
            messagebox.showwarning("提示", "请先回到当前执行步骤再操作。")
            return

        step_no = int(step["step_no"])
        status_code = self.workflow_status_map.get(step_no, "locked")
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
        step_no = int(step["step_no"])
        action_key = step.get("action_key", "")
        self.workflow_action_token += 1
        token = self.workflow_action_token
        self.workflow_set_step_status(step_no, "running", f"步骤{step_no}执行中...")
        self.control_log(f"▶️ 开始执行步骤{step_no}: {step.get('title', '')}")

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
            self.workflow_fail_action(step_no, f"未定义的动作: {action_key}")

    def workflow_fail_action(self, step_no, message):
        self.workflow_set_step_status(step_no, "blocked", message)
        self.control_log(f"⚠️ 步骤{step_no}未通过: {message}")

    def workflow_finish_action(self, step_no, message):
        self.workflow_mark_step_done(step_no, message)
        self.control_log(f"✅ {message}")

    def workflow_is_action_active(self, step_no, token):
        return (
            token == self.workflow_action_token
            and self.workflow_current_step_no == step_no
            and self.workflow_status_map.get(step_no) == "running"
        )

    def workflow_run_step11(self, token):
        step_no = 11
        if not self.files_to_send:
            self.workflow_fail_action(step_no, "未找到可上传文件，请先在“模型上传”页选择目录并刷新文件列表。")
            return

        if self.control_sock is None:
            self.connect_control()
        self.send_all_files()
        deadline = time.time() + 120.0
        self.root.after(1800, lambda: self.workflow_poll_step11(token, deadline))

    def workflow_poll_step11(self, token, deadline):
        step_no = 11
        if not self.workflow_is_action_active(step_no, token):
            return

        if self.control_sock is not None:
            self.request_models_snapshot()
        if self.control_sock is not None and len(self.model_items) > 0:
            self.workflow_finish_action(step_no, f"步骤11完成：控制端已连接，模型已加载({len(self.model_items)}个)。")
            return

        if time.time() >= deadline:
            self.workflow_fail_action(step_no, "等待模型加载超时，请检查HoloLens端是否成功接收文件。")
            return
        self.root.after(1500, lambda: self.workflow_poll_step11(token, deadline))

    def workflow_run_step12(self, token):
        step_no = 12
        self.request_required_points()
        self.request_points_snapshot()
        deadline = time.time() + 90.0
        self.root.after(1200, lambda: self.workflow_poll_step12(token, deadline))

    def workflow_poll_step12(self, token, deadline):
        step_no = 12
        if not self.workflow_is_action_active(step_no, token):
            return

        required = int(self.required_points or 0)
        current = int(self.marker_count or 0)
        if required >= 3 and current >= required:
            self.workflow_finish_action(step_no, f"步骤12完成：控制点数量满足要求({current}/{required})。")
            return

        if time.time() >= deadline:
            if required < 3:
                self.workflow_fail_action(step_no, "所需控制点数无效，请确认mark模型已加载并已读取所需点数。")
            else:
                self.workflow_fail_action(step_no, f"控制点不足，当前{current}/{required}，请继续采点后重试。")
            return

        self.request_required_points()
        self.request_points_snapshot()
        self.root.after(1200, lambda: self.workflow_poll_step12(token, deadline))

    def workflow_run_step13(self, token):
        step_no = 13
        self.latest_register_ok = None
        self.latest_register_message = "not_ready"
        self.register_points()
        deadline = time.time() + 90.0
        self.root.after(1500, lambda: self.workflow_poll_step13(token, deadline))

    def workflow_poll_step13(self, token, deadline):
        step_no = 13
        if not self.workflow_is_action_active(step_no, token):
            return

        if self.latest_register_ok is True:
            self.workflow_finish_action(step_no, "步骤13完成：点对点刚体配准成功。")
            return

        if self.latest_register_ok is False and self.latest_register_message not in ("not_ready", "", "unknown"):
            self.workflow_fail_action(step_no, f"配准失败: {self.latest_register_message}")
            return

        if time.time() >= deadline:
            self.workflow_fail_action(step_no, "等待配准结果超时，请检查控制点与模型状态。")
            return

        self.request_register_quality()
        self.root.after(1200, lambda: self.workflow_poll_step13(token, deadline))

    def workflow_run_step14(self, token):
        step_no = 14
        self.latest_icp_ok = None
        self.latest_icp_message = "not_ready"
        self.run_icp_refine()
        deadline = time.time() + 90.0
        self.root.after(1500, lambda: self.workflow_poll_step14(token, deadline))

    def workflow_poll_step14(self, token, deadline):
        step_no = 14
        if not self.workflow_is_action_active(step_no, token):
            return

        if self.latest_icp_ok is True:
            self.workflow_finish_action(step_no, "步骤14完成：ICP精配准成功。")
            return

        if self.latest_icp_ok is False and self.latest_icp_message not in ("not_ready", "", "unknown"):
            self.workflow_fail_action(step_no, f"ICP失败: {self.latest_icp_message}")
            return

        if time.time() >= deadline:
            self.workflow_fail_action(step_no, "等待ICP结果超时，请检查表面点集或Mock模式。")
            return

        self.request_icp_quality()
        self.root.after(1200, lambda: self.workflow_poll_step14(token, deadline))

    def workflow_run_step15(self, token):
        step_no = 15
        self.bind_head_reference()
        deadline = time.time() + 30.0
        self.root.after(1200, lambda: self.workflow_poll_step15(token, deadline))

    def workflow_poll_step15(self, token, deadline):
        step_no = 15
        if not self.workflow_is_action_active(step_no, token):
            return

        if self.head_reference_bound:
            self.workflow_finish_action(step_no, "步骤15完成：头带参考已绑定。")
            return

        if time.time() >= deadline:
            self.workflow_fail_action(step_no, "绑定头带参考超时，请确认头带工具状态。")
            return

        self.request_head_tracking_state()
        self.root.after(1200, lambda: self.workflow_poll_step15(token, deadline))

    def workflow_run_step16(self, token):
        step_no = 16
        self.start_head_tracking()
        deadline = time.time() + 30.0
        self.root.after(1200, lambda: self.workflow_poll_step16(token, deadline))

    def workflow_poll_step16(self, token, deadline):
        step_no = 16
        if not self.workflow_is_action_active(step_no, token):
            return

        if self.head_tracking_enabled:
            self.workflow_finish_action(step_no, "步骤16完成：头动跟踪已启动。")
            return

        if time.time() >= deadline:
            self.workflow_fail_action(step_no, "启动头动跟踪超时，请确认绑定状态和跟踪状态。")
            return

        self.request_head_tracking_state()
        self.root.after(1200, lambda: self.workflow_poll_step16(token, deadline))

    def workflow_run_step18(self, token):
        step_no = 18
        self.latest_tms_ready = None
        self.latest_tms_triggered = None
        self.latest_tms_message = "not_ready"
        self.run_tms_treat()
        deadline = time.time() + 25.0
        self.root.after(1200, lambda: self.workflow_poll_step18(token, deadline))

    def workflow_poll_step18(self, token, deadline):
        step_no = 18
        if not self.workflow_is_action_active(step_no, token):
            return

        if self.latest_tms_triggered is True:
            self.workflow_finish_action(step_no, "步骤18完成：已达到阈值并执行虚拟TMS治疗。")
            return

        if self.latest_tms_ready is False and self.latest_tms_message not in ("not_ready", "", "unknown"):
            self.workflow_fail_action(step_no, f"TMS未达阈值: {self.latest_tms_message}")
            return

        if time.time() >= deadline:
            self.workflow_fail_action(step_no, "等待TMS阈值判定超时，请检查探针位姿或启用Mock。")
            return

        self.request_tms_state()
        self.root.after(1000, lambda: self.workflow_poll_step18(token, deadline))

    def refresh_workflow_runtime_summary(self):
        control_connected = self.control_sock is not None
        required = self.required_points if self.required_points > 0 else "?"
        reg_text = self.register_quality_var.get().replace("配准质量: ", "")
        self.workflow_runtime_var.set(
            f"运行态: 控制端={'已连接' if control_connected else '未连接'} | "
            f"{self.mock_mode_var.get()} | 点数={self.marker_count}/{required} | "
            f"配准={reg_text} | 头动={'ON' if self.head_tracking_enabled else ('BOUND' if self.head_reference_bound else 'OFF')}"
        )

    def schedule_workflow_runtime_refresh(self):
        self.refresh_workflow_runtime_summary()
        self.root.after(1000, self.schedule_workflow_runtime_refresh)

    def browse_folder(self):
        """浏览并选择文件夹"""
        folder = filedialog.askdirectory(title="选择包含 OBJ 和 TXT 文件的文件夹")
        if folder:
            self.folder_path.set(folder)
            self.refresh_files()

    def refresh_files(self):
        """刷新文件列表"""
        folder = self.folder_path.get()

        if not folder or not os.path.exists(folder):
            messagebox.showwarning("警告", "请选择有效的文件夹")
            return

        # 清空列表
        for item in self.file_tree.get_children():
            self.file_tree.delete(item)

        self.files_to_send = []

        # 扫描模型与标记点数据文件
        for file_path in Path(folder).iterdir():
            if file_path.is_file() and file_path.suffix.lower() in ['.obj', '.txt', '.csv', '.json']:
                self.files_to_send.append(file_path)

                # 获取文件大小
                size = file_path.stat().st_size
                size_str = self.format_size(size)

                # 添加到树形视图
                self.file_tree.insert(
                    "",
                    "end",
                    values=(file_path.name, size_str, file_path.suffix.upper())
                )

        if self.files_to_send:
            self.send_btn["state"] = "normal"
            self.log(f"找到 {len(self.files_to_send)} 个文件")
            self.status_label["text"] = f"找到 {len(self.files_to_send)} 个文件"
        else:
            self.send_btn["state"] = "disabled"
            self.log("未找到可发送文件(.obj/.txt/.csv/.json)")
            self.status_label["text"] = "未找到文件"

    def show_model_debug_info(self):
        """显示模型加载诊断信息"""
        debug_window = tk.Toplevel(self.root)
        debug_window.title("模型加载诊断")
        debug_window.geometry("600x500")
        debug_window.resizable(True, True)

        text = scrolledtext.ScrolledText(debug_window, wrap="word", font=("Consolas", 10))
        text.pack(fill="both", expand=True, padx=10, pady=10)

        info = """
╔══════════════════════════════════════════════════════════════╗
║           HoloLens 模型加载诊断指南                            ║
╚══════════════════════════════════════════════════════════════╝

🔍 问题排查步骤：

1️⃣ 检查语音提示
   • 发送成功后，HoloLens 会说 "模型接收完成"
   • ❌ 没听到 → 模型未加载，检查文件格式
   • ✅ 听到了 → 模型已加载，继续下一步

2️⃣ 检查模型位置
   模型会加载在：相机前方 1.5 米处
   • 转身查看身后
   • 上下左右移动头部查看
   • 走动几步改变视角

3️⃣ 检查模型大小
   • 模型缩放为 0.001 倍（非常小）
   • 115 MB 的 OBJ 模型可能缩小后仍然很大
   • 或者太小需要靠近看

4️⃣ 使用语音命令测试
   尝试说以下命令：
   • "皮肤" - 切换皮肤层透明度（三态：1→0.3→0）
   • "血肿" - 切换血肿层透明度
   • "通道" - 切换通道层透明度
   如果透明度变化，说明模型已加载

5️⃣ 检查文件内容

   name.txt 格式（每行一个名称）：
   ├── 皮肤
   ├── 血肿
   └── 通道

   OBJ 文件要求：
   ├── 包含顶点数据 (v)
   ├── 包含面数据 (f)
   └── 可选：材质数据 (mtllib)

6️⃣ Unity Editor 调试
   如果在 Editor 中运行，查看 Console：
   ├── 📃 name.txt loaded with X names
   ├── 🔤 Renaming child XXX -> Yyy
   └── 🎨 Set color of XXX to YYY

7️⃣ 常见问题

   问题：模型加载但看不到
   解决：模型可能在相机正后方，转身查看

   问题：模型太大包围了视野
   解决：后退几步或缩小模型

   问题：模型太小
   解决：靠近查看或放大模型

   问题：name.txt 无效
   解决：确保 UTF-8 编码，每行一个名称

8️⃣ 检查已加载模型数量
   在 HoloLens 上查看是否有其他已加载的模型
   模型会存储在 loadedModels 字典中

╔══════════════════════════════════════════════════════════════╗
║  如果以上都无法解决，请提供以下信息：                        ║
║  1. 是否听到 "模型接收完成" 语音                             ║
║  2. Unity Console 中的日志（如果是 Editor 模式）              ║
║  3. OBJ 文件的大小和来源                                      ║
║  4. name.txt 的内容                                          ║
╚══════════════════════════════════════════════════════════════╝
"""

        text.insert("1.0", info)
        text.config(state="disabled")

    def check_files(self):
        """检查文件内容"""
        if not self.files_to_send:
            messagebox.showinfo("提示", "请先选择文件夹并刷新文件列表")
            return

        self.log("\n" + "="*60)
        self.log("📋 开始检查文件...")
        print("\n" + "="*60)
        print("文件检查报告")
        print("="*60)

        for file_path in self.files_to_send:
            self.log(f"\n📄 文件: {file_path.name}")
            print(f"\n文件: {file_path.name}")
            print("-" * 60)

            try:
                # 检查文件大小
                size = file_path.stat().st_size
                self.log(f"   大小: {self.format_size(size)} ({size} 字节)")
                print(f"大小: {self.format_size(size)} ({size} 字节)")

                if file_path.suffix.lower() == '.txt':
                    # 检查 TXT 文件
                    with open(file_path, 'r', encoding='utf-8') as f:
                        lines = f.readlines()

                    self.log(f"   行数: {len(lines)}")
                    self.log(f"   内容预览:")
                    print(f"行数: {len(lines)}")

                    for i, line in enumerate(lines[:10], 1):
                        content = line.strip()
                        self.log(f"      {i}. {content}")
                        print(f"  {i}. {content}")

                    if len(lines) > 10:
                        self.log(f"      ... (还有 {len(lines) - 10} 行)")
                        print(f"... (还有 {len(lines) - 10} 行)")

                elif file_path.suffix.lower() in ['.csv', '.json']:
                    with open(file_path, 'r', encoding='utf-8') as f:
                        content = f.read()
                    lines = content.splitlines()
                    self.log(f"   行数: {len(lines)}")
                    self.log("   内容预览:")
                    print(f"行数: {len(lines)}")
                    for i, line in enumerate(lines[:10], 1):
                        preview = line.strip()
                        self.log(f"      {i}. {preview[:120]}")
                        print(f"  {i}. {preview[:120]}")
                    if len(lines) > 10:
                        self.log(f"      ... (还有 {len(lines) - 10} 行)")
                        print(f"... (还有 {len(lines) - 10} 行)")

                elif file_path.suffix.lower() == '.obj':
                    # 检查 OBJ 文件
                    with open(file_path, 'r', encoding='utf-8') as f:
                        lines = f.readlines()

                    self.log(f"   总行数: {len(lines)}")

                    # 统计OBJ元素
                    v_count = sum(1 for line in lines if line.startswith('v '))
                    vt_count = sum(1 for line in lines if line.startswith('vt '))
                    vn_count = sum(1 for line in lines if line.startswith('vn '))
                    f_count = sum(1 for line in lines if line.startswith('f '))
                    mtllib_count = sum(1 for line in lines if line.startswith('mtllib '))
                    usemtl_count = sum(1 for line in lines if line.startswith('usemtl '))

                    self.log(f"   顶点 (v): {v_count}")
                    self.log(f"   纹理坐标 (vt): {vt_count}")
                    self.log(f"   法线 (vn): {vn_count}")
                    self.log(f"   面 (f): {f_count}")
                    self.log(f"   材质库 (mtllib): {mtllib_count}")
                    self.log(f"   材质引用 (usemtl): {usemtl_count}")

                    print(f"顶点 (v): {v_count}")
                    print(f"纹理坐标 (vt): {vt_count}")
                    print(f"法线 (vn): {vn_count}")
                    print(f"面 (f): {f_count}")
                    print(f"材质库 (mtllib): {mtllib_count}")
                    print(f"材质引用 (usemtl): {usemtl_count}")

                    # 检查文件头
                    self.log(f"   文件头预览:")
                    print(f"\n文件头预览:")
                    for i, line in enumerate(lines[:5], 1):
                        content = line.strip()
                        self.log(f"      {i}. {content[:80]}")
                        print(f"  {i}. {content[:80]}")

                    # 警告检查
                    if v_count == 0:
                        self.log(f"   ⚠️ 警告: 没有顶点数据!")
                        print("⚠️ 警告: 没有顶点数据!")
                    if f_count == 0:
                        self.log(f"   ⚠️ 警告: 没有面数据!")
                        print("⚠️ 警告: 没有面数据!")

            except Exception as e:
                self.log(f"   ❌ 检查失败: {str(e)}")
                print(f"❌ 检查失败: {str(e)}")
                import traceback
                traceback.print_exc()

        self.log("\n" + "="*60)
        self.log("✅ 文件检查完成")
        print("\n" + "="*60)

        messagebox.showinfo(
            "检查完成",
            f"已检查 {len(self.files_to_send)} 个文件\n详细信息请查看日志和控制台"
        )

    def test_connection(self):
        """测试连接到 HoloLens"""
        ip = self.ip_entry.get().strip()
        port_str = self.port_entry.get().strip()

        if not ip:
            messagebox.showerror("错误", "请输入 HoloLens IP 地址")
            return

        try:
            port = int(port_str)
        except ValueError:
            messagebox.showerror("错误", "端口必须是数字")
            return

        # 在新线程中测试连接
        thread = threading.Thread(
            target=self.test_connection_thread,
            args=(ip, port),
            daemon=True
        )
        thread.start()

    def test_connection_thread(self, ip, port):
        """在线程中测试连接"""
        self.log(f"🔍 测试连接 {ip}:{port}...")
        self.status_label["text"] = f"正在测试连接 {ip}:{port}..."

        try:
            sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            sock.settimeout(5)  # 5秒超时
            sock.connect((ip, port))
            sock.close()

            self.log("✅ 连接成功！HoloLens 设备在线。")
            self.status_label["text"] = "连接成功"

            self.root.after(
                0,
                lambda: messagebox.showinfo(
                    "连接成功",
                    f"成功连接到 HoloLens 设备！\n\nIP: {ip}\n端口: {port}\n\n可以开始发送文件了。"
                )
            )

        except Exception as e:
            error_msg = f"无法连接到 HoloLens:\n{str(e)}"
            self.log(f"❌ 连接失败: {str(e)}")
            self.status_label["text"] = "连接失败"

            # 打印详细错误
            print("\n" + "="*60)
            print("测试连接失败:")
            print(error_msg)
            import traceback
            traceback.print_exc()
            print("="*60 + "\n")

            self.root.after(
                0,
                lambda: messagebox.showerror("连接失败", error_msg)
            )

    def send_all_files(self):
        """发送所有文件"""
        if not self.files_to_send:
            messagebox.showwarning("警告", "没有文件可发送")
            return

        ip = self.ip_entry.get().strip()
        port_str = self.port_entry.get().strip()

        if not ip:
            messagebox.showerror("错误", "请输入 HoloLens IP 地址")
            return

        try:
            port = int(port_str)
        except ValueError:
            messagebox.showerror("错误", "端口必须是数字")
            return

        # 禁用按钮防止重复发送
        self.send_btn["state"] = "disabled"
        self.progress["maximum"] = len(self.files_to_send)
        self.progress["value"] = 0

        # 在新线程中发送文件
        thread = threading.Thread(
            target=self.send_files_thread,
            args=(ip, port),
            daemon=True
        )
        thread.start()

    def send_files_thread(self, ip, port):
        """在线程中发送文件 - 使用单个连接发送所有文件"""
        sock = None
        try:
            # 获取文件间延迟时间
            try:
                delay = float(self.delay_entry.get().strip())
            except ValueError:
                delay = 0.5  # 默认改为0.5秒

            self.log(f"🔗 连接到 {ip}:{port}...")
            self.log(f"📦 将在单个连接中发送所有文件")
            if delay > 0:
                self.log(f"⏱️ 文件间延迟: {delay} 秒")
            self.status_label["text"] = f"正在连接 {ip}:{port}..."

            # 创建单个连接
            sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            sock.settimeout(60)  # 60秒超时
            sock.connect((ip, port))
            self.log("✅ 连接成功！")

            success_count = 0
            failed_files = []

            for idx, file_path in enumerate(self.files_to_send):
                try:
                    self.log(f"[{idx + 1}/{len(self.files_to_send)}] 发送: {file_path.name}")

                    # 在同一个连接中发送文件
                    self.send_file_single_connection(sock, file_path)
                    success_count += 1

                    # 更新进度条
                    self.root.after(0, lambda v=idx + 1: self.progress.configure(value=v))

                    # 文件间延迟（等待服务器处理）
                    if idx < len(self.files_to_send) - 1 and delay > 0:
                        import time
                        self.log(f"   ⏳ 等待 {delay} 秒...")
                        time.sleep(delay)

                except Exception as e:
                    self.log(f"❌ 发送失败: {file_path.name} - {str(e)}")
                    failed_files.append((file_path.name, str(e)))
                    print(f"\n❌ 发送文件失败: {file_path.name}")
                    print(f"   错误: {str(e)}")
                    import traceback
                    traceback.print_exc()

            # 所有文件发送完毕，关闭连接
            self.log("📋 所有文件发送完毕，关闭连接")
            sock.close()

            # 汇总结果
            self.root.after(0, lambda: self.progress.configure(value=len(self.files_to_send)))

            if failed_files:
                error_msg = f"发送完成！\n成功: {success_count}/{len(self.files_to_send)}\n\n失败文件:\n"
                for name, error in failed_files[:5]:
                    error_msg += f"• {name}: {error}\n"
                if len(failed_files) > 5:
                    error_msg += f"... 还有 {len(failed_files) - 5} 个文件失败"

                print("\n" + "="*60)
                print("发送失败详情:")
                print(error_msg)
                print("="*60 + "\n")
                self.log("\n" + "="*50)
                self.log("发送失败详情:")
                for name, error in failed_files:
                    self.log(f"  • {name}: {error}")
                self.log("="*50)

                self.root.after(0, lambda msg=error_msg: messagebox.showwarning("部分失败", msg))
            else:
                self.root.after(
                    0,
                    lambda: messagebox.showinfo(
                        "成功",
                        f"所有文件发送成功！\n共 {success_count} 个文件\n\n请在 HoloLens 上查看模型"
                    )
                )

            self.log(f"✅ 发送完成: {success_count}/{len(self.files_to_send)} 成功")
            self.status_label["text"] = f"发送完成: {success_count}/{len(self.files_to_send)}"

        except Exception as e:
            error_msg = f"无法连接到 HoloLens:\n{str(e)}"
            self.log(f"❌ 连接错误: {str(e)}")

            print("\n" + "="*60)
            print("连接错误:")
            print(error_msg)
            print("="*60 + "\n")
            import traceback
            traceback.print_exc()

            self.root.after(
                0,
                lambda msg=error_msg: messagebox.showerror("错误", msg)
            )
            self.status_label["text"] = "连接失败"

        finally:
            if sock:
                try:
                    sock.close()
                except:
                    pass
            self.root.after(0, lambda: self.send_btn.configure(state="normal"))

    def send_file_single_connection(self, sock, file_path):
        """在单个连接中发送文件（不关闭连接）"""
        # 读取文件数据
        with open(file_path, 'rb') as f:
            file_data = f.read()

        file_name = file_path.name
        file_name_bytes = file_name.encode('utf-8')

        # 1. 发送文件大小（8字节，big-endian）
        size_bytes = struct.pack('>Q', len(file_data))
        sock.sendall(size_bytes)

        # 2. 发送文件名长度（2字节，big-endian）
        name_len_bytes = struct.pack('>H', len(file_name_bytes))
        sock.sendall(name_len_bytes)

        # 3. 发送文件名
        sock.sendall(file_name_bytes)

        # 4. 发送文件数据
        sock.sendall(file_data)

        self.log(f"   ✓ {file_path.name} ({self.format_size(len(file_data))})")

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
                self.status_label["text"] = "控制回包正常"
            else:
                self.log("⚠️ 控制命令可达，但未收到回包（可能目标为旧版服务端）")
                self.status_label["text"] = "未收到控制回包"
        self.send_control_command("ping", success_callback=_cb)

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

        bound = bool(response.get("head_reference_bound", False))
        enabled = bool(response.get("head_tracking_enabled", False))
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
        for child in self.models_rows_frame.winfo_children():
            child.destroy()

        for idx, item in enumerate(self.model_items):
            name = item["name"]
            model_name = item.get("model_name", "")
            child_name = item.get("child_name", "")
            r, g, b = item["r"], item["g"], item["b"]
            opacity_percent = int(item.get("opacity_percent", self.alpha_to_percent(float(item.get("a", 1.0)))))

            row = ttk.Frame(self.models_rows_frame)
            row.grid(row=idx, column=0, sticky="ew", pady=2)
            row.columnconfigure(0, weight=1)

            ttk.Label(row, text=name, width=14).pack(side="left", padx=(0, 4))
            color_text = f"#{int(max(0, min(1, r))*255):02X}{int(max(0, min(1, g))*255):02X}{int(max(0, min(1, b))*255):02X}"
            tk.Button(
                row,
                text="",
                width=3,
                bg=color_text,
                activebackground=color_text,
                relief="raised",
                bd=1,
                command=lambda n=name, mn=model_name, cn=child_name, cr=r, cg=g, cb=b: self.change_model_color(n, mn, cn, cr, cg, cb)
            ).pack(side="left", padx=(0, 4))
            ttk.Button(
                row,
                text=f"{opacity_percent}%",
                command=lambda n=name, mn=model_name, cn=child_name: self.cycle_model_opacity(n, mn, cn)
            ).pack(side="left")

    def change_model_color(self, display_name, model_name, child_name, cur_r, cur_g, cur_b):
        init_rgb = (int(cur_r * 255), int(cur_g * 255), int(cur_b * 255))
        _, hex_code = colorchooser.askcolor(color=init_rgb, title=f"选择 {display_name} 颜色")
        if not hex_code:
            return
        hex_code = hex_code.lstrip("#")
        try:
            r = int(hex_code[0:2], 16) / 255.0
            g = int(hex_code[2:4], 16) / 255.0
            b = int(hex_code[4:6], 16) / 255.0
        except Exception:
            self.control_log("⚠️ 颜色解析失败")
            return

        for item in self.model_items:
            if item["name"] == display_name:
                item["r"] = r
                item["g"] = g
                item["b"] = b
                break
        self.refresh_models_panel()

        if model_name and child_name:
            self.send_control_command(
                "set_child_color",
                extra_payload={"model_name": model_name, "child_name": child_name, "colorR": r, "colorG": g, "colorB": b},
                success_callback=lambda resp: self.on_model_action_done("set_child_color", display_name, resp)
            )
        else:
            self.send_control_command(
                "set_model_color",
                extra_payload={"model_name": display_name, "colorR": r, "colorG": g, "colorB": b},
                success_callback=lambda resp: self.on_model_action_done("set_model_color", display_name, resp)
            )

    def cycle_model_opacity(self, display_name, model_name, child_name):
        for item in self.model_items:
            if item["name"] == display_name:
                curr = int(item.get("opacity_percent", 100))
                if curr >= 100:
                    nxt = 30
                elif curr >= 30:
                    nxt = 0
                else:
                    nxt = 100
                item["opacity_percent"] = nxt
                item["a"] = self.percent_to_alpha(nxt)
                break
        self.refresh_models_panel()

        if model_name and child_name:
            self.send_control_command(
                "cycle_child_opacity",
                extra_payload={"model_name": model_name, "child_name": child_name},
                success_callback=lambda resp: self.on_model_action_done("cycle_child_opacity", display_name, resp)
            )
        else:
            self.send_control_command(
                "cycle_model_opacity",
                extra_payload={"model_name": display_name},
                success_callback=lambda resp: self.on_model_action_done("cycle_model_opacity", display_name, resp)
            )

    def on_model_action_done(self, action, model_name, response=None):
        if not response:
            self.control_log(f"⚠️ {action} 未收到回包: {model_name}")
            return
        if not response.get("ok", False):
            self.control_log(f"⚠️ {action} 失败: {model_name}, error={response.get('error', 'unknown')}")
            return
        self.control_log(f"✅ {action} 已发送: {model_name}（模型列表仅在手动“读取模型列表”时刷新）")

    def alpha_to_percent(self, alpha):
        if alpha >= 0.65:
            return 100
        if alpha > 0.05:
            return 30
        return 0

    def percent_to_alpha(self, percent):
        if percent >= 100:
            return 1.0
        if percent >= 30:
            return 0.3
        return 0.0

    def set_control_status(self, text):
        self.root.after(0, lambda: self.control_state_var.set(f"控制端状态: {text}"))

    def connect_control(self):
        ip = self.ip_entry.get().strip()
        port_str = self.control_port_entry.get().strip()
        if not ip:
            messagebox.showerror("错误", "请输入 HoloLens IP 地址")
            return
        try:
            control_port = int(port_str)
        except ValueError:
            messagebox.showerror("错误", "控制端口必须是数字")
            return

        self.set_control_status("连接中...")

        def _work():
            try:
                self.control_log("尝试建立控制长连接...")
                with self.control_lock:
                    self._ensure_control_connection_locked(ip, control_port)
                self.set_control_status(f"已连接 {ip}:{control_port}")
                self.control_log(f"✅ 控制端已连接: {ip}:{control_port}")
                self.send_control_command("get_capabilities", success_callback=self.on_get_capabilities_success)
                self.send_control_command("get_error_codes", success_callback=self.on_get_error_codes_success)
                self.send_control_command("set_log_enabled", success_callback=self.on_set_log_enabled_success, extra_payload={"log_enabled": bool(self.client_log_enabled_var.get())})
                self.start_health_polling()
            except Exception as e:
                with self.control_lock:
                    self._close_control_connection_locked()
                self.set_control_status("连接失败")
                self.control_log(f"❌ 控制端连接失败: {e}")

        threading.Thread(target=_work, daemon=True).start()

    def disconnect_control(self):
        def _work():
            self.stop_health_polling()
            with self.control_lock:
                self._close_control_connection_locked()
            self.set_control_status("未连接")
            self.health_var.set("健康状态: 未连接")
            self.control_log("🔌 控制端已断开")
        threading.Thread(target=_work, daemon=True).start()

    def send_control_command(self, command_type, success_callback=None, extra_payload=None):
        """通过控制端口发送 JSON 指令到 HoloLens"""
        ip = self.ip_entry.get().strip()
        port_str = self.control_port_entry.get().strip()

        if not ip:
            messagebox.showerror("错误", "请输入 HoloLens IP 地址")
            return

        try:
            control_port = int(port_str)
        except ValueError:
            messagebox.showerror("错误", "控制端口必须是数字")
            return

        thread = threading.Thread(
            target=self.send_control_command_thread,
            args=(ip, control_port, command_type, success_callback, extra_payload),
            daemon=True
        )
        thread.start()

    def send_control_command_thread(self, ip, control_port, command_type, success_callback=None, extra_payload=None):
        req_id = self.next_control_req_id()
        payload = {
            "type": command_type,
            "req_id": req_id,
            "action_id": req_id,
            "client_ms": int(time.time() * 1000),
        }
        if extra_payload:
            payload.update(extra_payload)
        self.control_log(f"📨 控制命令payload[{req_id}]: {json.dumps(payload, ensure_ascii=False)}")

        try:
            t0 = time.perf_counter()
            with self.control_lock:
                if self.control_sock is None or self.control_target != (ip, control_port):
                    raise RuntimeError("控制端未连接，请先点击“连接控制端”")
                response = self._send_control_request_locked(ip, control_port, payload)
                if response and response.get("status") == "queued":
                    action_id = response.get("action_id", req_id)
                    self.control_log(f"⏳ action[{action_id}] 已排队，等待执行完成")
                    response = self._poll_action_status_locked(ip, control_port, action_id)
            elapsed_ms = int((time.perf_counter() - t0) * 1000)

            self.control_log(f"✅ 控制命令已发送[{req_id}]: {command_type} -> {ip}:{control_port}, elapsed={elapsed_ms}ms")
            if not response:
                self.control_log(f"ℹ️ 未收到控制回包[{req_id}]")
            if response and not response.get("ok", False):
                self.root.after(0, lambda: self._set_status_text(f"控制命令失败: {command_type}"))
            else:
                self.root.after(0, lambda: self._set_status_text(f"控制命令发送成功: {command_type}"))

            if success_callback:
                self.root.after(0, lambda r=response: success_callback(r))
        except Exception as e:
            self.control_log(f"❌ 控制命令发送失败[{req_id}]({command_type}): {str(e)}")
            self.root.after(0, lambda: self._set_status_text(f"控制命令发送失败: {command_type}"))

    def _set_status_text(self, text):
        self.status_label["text"] = text

    def next_control_req_id(self):
        with self.control_req_lock:
            self.control_req_seq += 1
            return f"py-{self.control_req_seq:06d}"

    def _close_control_connection_locked(self):
        for obj in (self.control_reader, self.control_writer, self.control_sock):
            if obj is not None:
                try:
                    obj.close()
                except Exception:
                    pass
        self.control_reader = None
        self.control_writer = None
        self.control_sock = None
        self.control_target = None

    def _ensure_control_connection_locked(self, ip, control_port):
        target = (ip, control_port)
        if self.control_sock and self.control_target == target:
            return

        self._close_control_connection_locked()
        sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        sock.settimeout(20)
        sock.connect(target)
        self.control_reader = sock.makefile("r", encoding="utf-8", newline="\n")
        self.control_writer = sock.makefile("w", encoding="utf-8", newline="\n")
        self.control_sock = sock
        self.control_target = target
        self.control_log(f"🔌 控制长连接已建立: {ip}:{control_port}")

    def _send_control_request_locked(self, ip, control_port, payload):
        last_error = None
        for attempt in range(2):
            try:
                self._ensure_control_connection_locked(ip, control_port)
                req_id = payload.get("req_id", "n/a")
                self.control_log(f"➡️ 发送[{req_id}] attempt={attempt + 1}")
                self.control_writer.write(json.dumps(payload, ensure_ascii=False) + "\n")
                self.control_writer.flush()
                wait_start = time.perf_counter()
                self.control_log(f"⏳ 等待回包[{req_id}] ...")
                raw = self.control_reader.readline()
                if not raw:
                    raise ConnectionError("control socket closed by server")
                raw = raw.strip().lstrip("\ufeff")
                self.control_log(f"📥 控制回包原文: {raw}")
                elapsed_ms = int((time.perf_counter() - wait_start) * 1000)
                data = json.loads(raw) if raw else {}
                self.control_log(
                    f"✅ 回包解析完成[{req_id}], wait={elapsed_ms}ms, type={data.get('type', 'n/a')}, "
                    f"ok={data.get('ok')}, status={data.get('status', 'n/a')}, error_code={data.get('error_code', 'n/a')}"
                )
                return data
            except Exception as e:
                last_error = e
                self.control_log(f"⚠️ 控制长连接异常，准备重连: {e} (attempt={attempt + 1})")
                self._close_control_connection_locked()
                self.set_control_status("连接异常")
        raise last_error

    def _poll_action_status_locked(self, ip, control_port, action_id, timeout_s=12.0, interval_s=0.12):
        deadline = time.time() + timeout_s
        while time.time() < deadline:
            req_id = self.next_control_req_id()
            payload = {
                "type": "get_action_status",
                "req_id": req_id,
                "action_id": action_id,
                "client_ms": int(time.time() * 1000),
            }
            resp = self._send_control_request_locked(ip, control_port, payload)
            status = str(resp.get("status", "unknown"))
            if status in ("done", "failed"):
                self.control_log(f"✅ action[{action_id}] 状态={status}")
                return resp
            time.sleep(interval_s)

        self.control_log(f"⚠️ action[{action_id}] 等待超时")
        return {"ok": False, "status": "failed", "error": "action_timeout", "error_code": "E_ACTION_TIMEOUT", "action_id": action_id}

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
            self.health_var.set("健康状态: 异常")
            self.refresh_workflow_runtime_summary()
            return
        control_ok = bool(response.get("control_listening", False))
        file_ok = bool(response.get("file_listening", False))
        hb_ok = bool(response.get("heartbeat_listening", False))
        q = int(response.get("main_thread_queue", 0))
        ac = int(response.get("active_control_clients", 0))
        af = int(response.get("active_file_clients", 0))
        self.health_var.set(
            f"健康状态: 控制={'OK' if control_ok else 'X'} 文件={'OK' if file_ok else 'X'} 心跳={'OK' if hb_ok else 'X'} "
            f"队列={q} 控制连接={ac} 文件连接={af}"
        )
        if "mock_mode_enabled" in response:
            mock_on = bool(response.get("mock_mode_enabled", False))
            self.mock_mode_var.set(f"Mock模式: {'ON' if mock_on else 'OFF'}")
        if "head_reference_bound" in response or "head_tracking_enabled" in response:
            self._render_head_tracking_state(response, "get_health", emit_log=False)
        self.refresh_workflow_runtime_summary()

    def start_health_polling(self):
        if self.health_polling:
            return
        self.health_polling = True
        self._schedule_health_poll()

    def stop_health_polling(self):
        self.health_polling = False

    def _schedule_health_poll(self):
        if not self.health_polling:
            return
        self.request_health_snapshot()
        self.root.after(1000, self._schedule_health_poll)

    def on_close(self):
        self.stop_health_polling()
        with self.control_lock:
            self._close_control_connection_locked()
        self.root.destroy()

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


if __name__ == "__main__":
    main()

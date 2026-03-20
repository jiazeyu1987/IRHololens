import tkinter as tk
from tkinter import ttk, scrolledtext


def build_main_layout(app):
    """创建界面组件"""
    title_label = ttk.Label(
        app.root,
        text="HoloLens 2 IR 追踪系统 - 模型发送器",
        font=("Arial", 14, "bold")
    )
    title_label.pack(pady=10)

    app.control_state_var = tk.StringVar(value="控制端状态: 未连接")

    ip_frame = ttk.LabelFrame(app.root, text="设备与连接", padding=10)
    ip_frame.pack(fill="x", padx=10, pady=5)

    ttk.Label(ip_frame, text="IP 地址:").grid(row=0, column=0, padx=5, sticky="w")
    app.ip_entry = ttk.Entry(ip_frame, width=18)
    app.ip_entry.insert(0, "127.0.0.1")
    app.ip_entry.grid(row=0, column=1, padx=5, sticky="w")

    ttk.Label(ip_frame, text="上传端口:").grid(row=0, column=2, padx=5, sticky="w")
    app.port_entry = ttk.Entry(ip_frame, width=8)
    app.port_entry.insert(0, str(app.port))
    app.port_entry.grid(row=0, column=3, padx=5, sticky="w")

    ttk.Label(ip_frame, text="控制端口:").grid(row=0, column=4, padx=5, sticky="w")
    app.control_port_entry = ttk.Entry(ip_frame, width=8)
    app.control_port_entry.insert(0, str(app.control_port))
    app.control_port_entry.grid(row=0, column=5, padx=5, sticky="w")

    ttk.Label(ip_frame, text="文件延迟(秒):").grid(row=0, column=6, padx=5, sticky="w")
    app.delay_entry = ttk.Entry(ip_frame, width=8)
    app.delay_entry.insert(0, "2.0")
    app.delay_entry.grid(row=0, column=7, padx=5, sticky="w")

    connect_btn = ttk.Button(ip_frame, text="连接控制端", command=app.connect_control)
    connect_btn.grid(row=0, column=8, padx=5)
    disconnect_btn = ttk.Button(ip_frame, text="断开控制端", command=app.disconnect_control)
    disconnect_btn.grid(row=0, column=9, padx=5)
    ttk.Label(ip_frame, textvariable=app.control_state_var).grid(row=0, column=10, padx=10, sticky="w")
    ttk.Checkbutton(
        ip_frame,
        text="日志开关(前后端)",
        variable=app.client_log_enabled_var,
        command=app.on_toggle_log_switch
    ).grid(row=1, column=0, columnspan=4, padx=5, pady=(6, 0), sticky="w")
    ttk.Label(ip_frame, textvariable=app.health_var).grid(row=1, column=4, columnspan=7, padx=5, pady=(6, 0), sticky="w")

    app.notebook = ttk.Notebook(app.root)
    app.notebook.pack(fill="both", expand=True, padx=10, pady=5)

    workflow_tab = ttk.Frame(app.notebook)
    upload_tab = ttk.Frame(app.notebook)
    control_tab = ttk.Frame(app.notebook)
    app.notebook.add(workflow_tab, text="流程向导(1-18)")
    app.notebook.add(upload_tab, text="模型上传")
    app.notebook.add(control_tab, text="控制与配准")
    app.workflow_tab = workflow_tab

    folder_frame = ttk.LabelFrame(upload_tab, text="选择模型文件夹", padding=10)
    folder_frame.pack(fill="x", padx=5, pady=5)

    app.folder_path = tk.StringVar()
    folder_entry = ttk.Entry(folder_frame, textvariable=app.folder_path, width=50)
    folder_entry.grid(row=0, column=0, padx=5, sticky="ew")

    browse_btn = ttk.Button(folder_frame, text="浏览...", command=app.browse_folder)
    browse_btn.grid(row=0, column=1, padx=5)
    refresh_btn = ttk.Button(folder_frame, text="刷新文件列表", command=app.refresh_files)
    refresh_btn.grid(row=0, column=2, padx=5)
    test_conn_btn = ttk.Button(folder_frame, text="测试上传连接", command=app.test_connection)
    test_conn_btn.grid(row=0, column=3, padx=5)
    folder_frame.columnconfigure(0, weight=1)

    list_frame = ttk.LabelFrame(upload_tab, text="待发送文件", padding=10)
    list_frame.pack(fill="both", expand=True, padx=5, pady=5)

    columns = ("filename", "size", "type")
    app.file_tree = ttk.Treeview(list_frame, columns=columns, show="headings", height=10)
    app.file_tree.heading("filename", text="文件名")
    app.file_tree.heading("size", text="大小")
    app.file_tree.heading("type", text="类型")
    app.file_tree.column("filename", width=320)
    app.file_tree.column("size", width=100)
    app.file_tree.column("type", width=100)
    scrollbar = ttk.Scrollbar(list_frame, orient="vertical", command=app.file_tree.yview)
    app.file_tree.configure(yscrollcommand=scrollbar.set)
    app.file_tree.pack(side="left", fill="both", expand=True)
    scrollbar.pack(side="right", fill="y")

    upload_btn_frame = ttk.Frame(upload_tab)
    upload_btn_frame.pack(fill="x", padx=5, pady=5)

    app.send_btn = ttk.Button(upload_btn_frame, text="发送全部文件", command=app.send_all_files, state="disabled")
    app.send_btn.pack(side="left", padx=5)
    debug_btn = ttk.Button(upload_btn_frame, text="💡 模型加载诊断", command=app.show_model_debug_info)
    debug_btn.pack(side="left", padx=5)
    check_btn = ttk.Button(upload_btn_frame, text="📋 检查文件", command=app.check_files)
    check_btn.pack(side="left", padx=5)
    clear_btn = ttk.Button(upload_btn_frame, text="清空日志", command=app.clear_log)
    clear_btn.pack(side="left", padx=5)
    app.progress = ttk.Progressbar(upload_btn_frame, mode="determinate", length=220)
    app.progress.pack(side="right", padx=5)

    log_frame = ttk.LabelFrame(upload_tab, text="日志", padding=10)
    log_frame.pack(fill="both", expand=True, padx=5, pady=5)
    app.log_text = scrolledtext.ScrolledText(log_frame, height=10, state="disabled")
    app.log_text.pack(fill="both", expand=True)

    move_tab = ttk.Frame(app.notebook)
    app.notebook.add(move_tab, text="探针移动")

    register_frame = ttk.LabelFrame(control_tab, text="配准相关", padding=10)
    register_frame.pack(fill="x", padx=5, pady=5)
    app.required_points_var = tk.StringVar(value="所需控制点: 未知")
    app.required_points_label = ttk.Label(register_frame, textvariable=app.required_points_var)
    app.required_points_label.grid(row=0, column=0, padx=5, sticky="w")
    ttk.Label(register_frame, textvariable=app.register_quality_var).grid(row=0, column=1, padx=8, sticky="w")
    ttk.Button(register_frame, text="读取所需点数", command=app.request_required_points).grid(row=0, column=2, padx=5, pady=2)
    ttk.Button(register_frame, text="配准", command=app.register_points).grid(row=0, column=3, padx=5, pady=2)
    ttk.Button(register_frame, text="ICP精配准", command=app.run_icp_refine).grid(row=0, column=4, padx=5, pady=2)
    ttk.Button(register_frame, text="读取配准质量", command=app.request_register_quality).grid(row=0, column=5, padx=5, pady=2)
    ttk.Button(register_frame, text="保存运行状态", command=app.save_runtime_state).grid(row=0, column=6, padx=5, pady=2)
    ttk.Button(register_frame, text="恢复运行状态", command=app.load_runtime_state).grid(row=0, column=7, padx=5, pady=2)
    ttk.Button(register_frame, text="关闭HoloLens", command=app.close_hololens_app).grid(row=0, column=8, padx=5, pady=2)
    ttk.Button(register_frame, text="开启Mock模式", command=app.enable_mock_mode).grid(row=1, column=0, padx=5, pady=2)
    ttk.Button(register_frame, text="关闭Mock模式", command=app.disable_mock_mode).grid(row=1, column=1, padx=5, pady=2)
    ttk.Button(register_frame, text="一键Mock流程", command=app.run_mock_flow).grid(row=1, column=2, padx=5, pady=2)
    ttk.Button(register_frame, text="生成Mock点", command=app.add_test_points).grid(row=1, column=3, padx=5, pady=2)
    ttk.Label(register_frame, textvariable=app.mock_mode_var).grid(row=1, column=4, columnspan=5, padx=8, sticky="w")

    head_track_frame = ttk.LabelFrame(control_tab, text="头动跟踪(步骤15/16)", padding=10)
    head_track_frame.pack(fill="x", padx=5, pady=5)
    ttk.Label(head_track_frame, text="头带工具ID(可选):").grid(row=0, column=0, padx=5, pady=2, sticky="w")
    ttk.Entry(head_track_frame, textvariable=app.head_tool_id_var, width=24).grid(row=0, column=1, padx=5, pady=2, sticky="w")
    ttk.Checkbutton(head_track_frame, text="mark", variable=app.head_track_include_mark_var).grid(row=0, column=2, padx=5, pady=2, sticky="w")
    ttk.Checkbutton(head_track_frame, text="skin", variable=app.head_track_include_skin_var).grid(row=0, column=3, padx=5, pady=2, sticky="w")
    ttk.Checkbutton(head_track_frame, text="brain", variable=app.head_track_include_brain_var).grid(row=0, column=4, padx=5, pady=2, sticky="w")
    ttk.Checkbutton(head_track_frame, text="mask", variable=app.head_track_include_mask_var).grid(row=0, column=5, padx=5, pady=2, sticky="w")

    ttk.Button(head_track_frame, text="绑定头带参考", command=app.bind_head_reference).grid(row=1, column=0, padx=5, pady=4, sticky="w")
    ttk.Button(head_track_frame, text="开启头动跟踪", command=app.start_head_tracking).grid(row=1, column=1, padx=5, pady=4, sticky="w")
    ttk.Button(head_track_frame, text="停止头动跟踪", command=app.stop_head_tracking).grid(row=1, column=2, padx=5, pady=4, sticky="w")
    ttk.Button(head_track_frame, text="查询跟踪状态", command=app.request_head_tracking_state).grid(row=1, column=3, padx=5, pady=4, sticky="w")

    ttk.Label(head_track_frame, textvariable=app.head_tracking_state_var).grid(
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
    app.marker_count_label = ttk.Label(points_left_header, text=f"当前标记点个数: {app.marker_count}")
    app.marker_count_label.pack(side="left", padx=8)
    ttk.Button(points_left_header, text="添加标记点", command=app.add_marker_point).pack(side="left", padx=2)
    ttk.Button(points_left_header, text="删除标记点", command=app.remove_marker_point).pack(side="left", padx=2)
    ttk.Button(points_left_header, text="同步控制点", command=app.request_points_snapshot).pack(side="left", padx=2)

    app.points_tree = ttk.Treeview(
        points_left,
        columns=("index", "x", "y", "z"),
        show="headings",
        height=6
    )
    app.points_tree.heading("index", text="#")
    app.points_tree.heading("x", text="X")
    app.points_tree.heading("y", text="Y")
    app.points_tree.heading("z", text="Z")

    app.points_tree.column("index", width=50, anchor="center")
    app.points_tree.column("x", width=120, anchor="center")
    app.points_tree.column("y", width=120, anchor="center")
    app.points_tree.column("z", width=120, anchor="center")

    points_scrollbar = ttk.Scrollbar(points_left, orient="vertical", command=app.points_tree.yview)
    app.points_tree.configure(yscrollcommand=points_scrollbar.set)

    app.points_tree.pack(side="left", fill="both", expand=True)
    points_scrollbar.pack(side="right", fill="y")

    models_top = ttk.Frame(points_right)
    models_top.pack(fill="x", pady=(0, 4))
    ttk.Label(models_top, text="模型列表(已上传)").pack(side="left")
    ttk.Button(models_top, text="读取模型列表", command=app.request_models_snapshot).pack(side="left", padx=8)

    models_header = ttk.Frame(points_right)
    models_header.pack(fill="x")
    ttk.Label(models_header, text="模型", width=12).pack(side="left", padx=(0, 4))
    ttk.Label(models_header, text="颜色", width=10).pack(side="left", padx=(0, 4))
    ttk.Label(models_header, text="透明度", width=10).pack(side="left")

    models_canvas_wrap = ttk.Frame(points_right)
    models_canvas_wrap.pack(fill="both", expand=True)
    app.models_canvas = tk.Canvas(models_canvas_wrap, height=170, highlightthickness=0)
    app.models_canvas.pack(side="left", fill="both", expand=True)
    models_scrollbar = ttk.Scrollbar(models_canvas_wrap, orient="vertical", command=app.models_canvas.yview)
    models_scrollbar.pack(side="right", fill="y")
    app.models_canvas.configure(yscrollcommand=models_scrollbar.set)
    app.models_rows_frame = ttk.Frame(app.models_canvas)
    app.models_canvas_window = app.models_canvas.create_window((0, 0), window=app.models_rows_frame, anchor="nw")
    app.models_rows_frame.bind(
        "<Configure>",
        lambda e: app.models_canvas.configure(scrollregion=app.models_canvas.bbox("all"))
    )
    app.models_canvas.bind(
        "<Configure>",
        lambda e: app.models_canvas.itemconfigure(app.models_canvas_window, width=e.width)
    )

    move_frame = ttk.LabelFrame(move_tab, text="探针移动", padding=10)
    move_frame.pack(fill="x", padx=10, pady=10)
    ttk.Label(move_frame, text="移动步长(mm):").grid(row=0, column=0, padx=(5, 2), pady=2, sticky="e")
    app.move_step_mm_entry = ttk.Entry(move_frame, width=10)
    app.move_step_mm_entry.insert(0, "1.0")
    app.move_step_mm_entry.grid(row=0, column=1, padx=2, pady=2, sticky="w")
    ttk.Button(move_frame, text="1mm", command=lambda: app.set_step_preset(1.0)).grid(row=0, column=2, padx=2, pady=2)
    ttk.Button(move_frame, text="5mm", command=lambda: app.set_step_preset(5.0)).grid(row=0, column=3, padx=2, pady=2)
    ttk.Button(move_frame, text="10mm", command=lambda: app.set_step_preset(10.0)).grid(row=0, column=4, padx=2, pady=2)
    ttk.Label(move_frame, text="坐标系:").grid(row=0, column=5, padx=(10, 2), pady=2, sticky="e")
    app.move_frame_var = tk.StringVar(value="world")
    app.move_frame_combo = ttk.Combobox(move_frame, textvariable=app.move_frame_var, values=["world", "local"], width=8, state="readonly")
    app.move_frame_combo.grid(row=0, column=6, padx=2, pady=2, sticky="w")

    ttk.Button(move_frame, text="探针上移(+步长)", command=app.move_probe_up).grid(row=1, column=0, padx=5, pady=6)
    ttk.Button(move_frame, text="探针下移(-步长)", command=app.move_probe_down).grid(row=1, column=1, padx=5, pady=6)
    ttk.Button(move_frame, text="探针左移(-步长)", command=app.move_probe_left).grid(row=1, column=2, padx=5, pady=6)
    ttk.Button(move_frame, text="探针右移(+步长)", command=app.move_probe_right).grid(row=1, column=3, padx=5, pady=6)
    ttk.Button(move_frame, text="偏移归零", command=app.reset_probe_offset).grid(row=1, column=4, padx=5, pady=6)
    ttk.Button(move_frame, text="导出探针CSV", command=app.export_probe_state_csv).grid(row=1, column=5, padx=5, pady=6)

    control_log_frame = ttk.LabelFrame(control_tab, text="控制日志", padding=10)
    control_log_frame.pack(fill="both", expand=True, padx=10, pady=5)

    app.control_log_text = scrolledtext.ScrolledText(control_log_frame, height=10, state="disabled")
    app.control_log_text.pack(fill="both", expand=True)

    control_log_btns = ttk.Frame(control_tab)
    control_log_btns.pack(fill="x", padx=10, pady=(0, 5))
    ttk.Button(control_log_btns, text="复制控制日志", command=app.copy_control_log).pack(side="left", padx=5)
    ttk.Button(control_log_btns, text="清空控制日志", command=app.clear_control_log).pack(side="left", padx=5)
    ttk.Button(control_log_btns, text="导出探针CSV", command=app.export_probe_state_csv).pack(side="left", padx=5)

    app.status_label = ttk.Label(
        control_tab,
        text="就绪",
        relief="sunken",
        anchor="w"
    )
    app.status_label.pack(fill="x", padx=10, pady=(0, 5))

    app.create_workflow_tab(app.workflow_tab)
    app.init_workflow_state()
    app.refresh_workflow_runtime_summary()
    app.schedule_workflow_runtime_refresh()
    app.notebook.select(app.workflow_tab)


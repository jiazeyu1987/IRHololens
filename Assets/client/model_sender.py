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
import tkinter as tk
from tkinter import ttk, filedialog, messagebox, scrolledtext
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

        self.create_widgets()

    def create_widgets(self):
        """创建界面组件"""

        # 标题
        title_label = ttk.Label(
            self.root,
            text="HoloLens 2 IR 追踪系统 - 模型发送器",
            font=("Arial", 14, "bold")
        )
        title_label.pack(pady=10)

        # IP 地址输入区域
        ip_frame = ttk.LabelFrame(self.root, text="HoloLens 设备配置", padding=10)
        ip_frame.pack(fill="x", padx=10, pady=5)

        ttk.Label(ip_frame, text="IP 地址:").grid(row=0, column=0, padx=5, sticky="w")
        self.ip_entry = ttk.Entry(ip_frame, width=20)
        self.ip_entry.insert(0, "127.0.0.1")
        self.ip_entry.grid(row=0, column=1, padx=5, sticky="w")

        ttk.Label(ip_frame, text="端口:").grid(row=0, column=2, padx=5, sticky="w")
        self.port_entry = ttk.Entry(ip_frame, width=10)
        self.port_entry.insert(0, str(self.port))
        self.port_entry.grid(row=0, column=3, padx=5, sticky="w")

        ttk.Label(ip_frame, text="控制端口:").grid(row=0, column=4, padx=5, sticky="w")
        self.control_port_entry = ttk.Entry(ip_frame, width=10)
        self.control_port_entry.insert(0, str(self.control_port))
        self.control_port_entry.grid(row=0, column=5, padx=5, sticky="w")

        ttk.Label(ip_frame, text="文件延迟(秒):").grid(row=0, column=6, padx=5, sticky="w")
        self.delay_entry = ttk.Entry(ip_frame, width=8)
        self.delay_entry.insert(0, "2.0")
        self.delay_entry.grid(row=0, column=7, padx=5, sticky="w")

        # 文件夹选择区域
        folder_frame = ttk.LabelFrame(self.root, text="选择模型文件夹", padding=10)
        folder_frame.pack(fill="x", padx=10, pady=5)

        self.folder_path = tk.StringVar()
        folder_entry = ttk.Entry(folder_frame, textvariable=self.folder_path, width=50)
        folder_entry.grid(row=0, column=0, padx=5, sticky="ew")

        browse_btn = ttk.Button(
            folder_frame,
            text="浏览...",
            command=self.browse_folder
        )
        browse_btn.grid(row=0, column=1, padx=5)

        refresh_btn = ttk.Button(
            folder_frame,
            text="刷新文件列表",
            command=self.refresh_files
        )
        refresh_btn.grid(row=0, column=2, padx=5)

        test_conn_btn = ttk.Button(
            folder_frame,
            text="测试连接",
            command=self.test_connection
        )
        test_conn_btn.grid(row=0, column=3, padx=5)

        folder_frame.columnconfigure(0, weight=1)

        # 文件列表区域
        list_frame = ttk.LabelFrame(self.root, text="待发送文件", padding=10)
        list_frame.pack(fill="both", expand=True, padx=10, pady=5)

        # 创建 Treeview 显示文件列表
        columns = ("filename", "size", "type")
        self.file_tree = ttk.Treeview(list_frame, columns=columns, show="headings", height=8)

        self.file_tree.heading("filename", text="文件名")
        self.file_tree.heading("size", text="大小")
        self.file_tree.heading("type", text="类型")

        self.file_tree.column("filename", width=300)
        self.file_tree.column("size", width=100)
        self.file_tree.column("type", width=100)

        scrollbar = ttk.Scrollbar(list_frame, orient="vertical", command=self.file_tree.yview)
        self.file_tree.configure(yscrollcommand=scrollbar.set)

        self.file_tree.pack(side="left", fill="both", expand=True)
        scrollbar.pack(side="right", fill="y")

        # 日志区域
        log_frame = ttk.LabelFrame(self.root, text="发送日志", padding=10)
        log_frame.pack(fill="both", expand=True, padx=10, pady=5)

        self.log_text = scrolledtext.ScrolledText(log_frame, height=10, state="disabled")
        self.log_text.pack(fill="both", expand=True)

        # 按钮区域
        button_frame = ttk.Frame(self.root)
        button_frame.pack(fill="x", padx=10, pady=10)

        self.send_btn = ttk.Button(
            button_frame,
            text="发送全部文件",
            command=self.send_all_files,
            state="disabled"
        )
        self.send_btn.pack(side="left", padx=5)

        debug_btn = ttk.Button(
            button_frame,
            text="💡 模型加载诊断",
            command=self.show_model_debug_info
        )
        debug_btn.pack(side="left", padx=5)

        check_btn = ttk.Button(
            button_frame,
            text="📋 检查文件",
            command=self.check_files
        )
        check_btn.pack(side="left", padx=5)

        clear_btn = ttk.Button(
            button_frame,
            text="清空日志",
            command=self.clear_log
        )
        clear_btn.pack(side="left", padx=5)

        self.progress = ttk.Progressbar(
            button_frame,
            mode="determinate",
            length=200
        )
        self.progress.pack(side="right", padx=5)

        # 控制命令区域
        control_frame = ttk.LabelFrame(self.root, text="标记点与配准控制", padding=10)
        control_frame.pack(fill="x", padx=10, pady=5)

        self.marker_count_label = ttk.Label(control_frame, text=f"当前标记点个数: {self.marker_count}")
        self.marker_count_label.grid(row=0, column=0, padx=5, sticky="w")

        add_point_btn = ttk.Button(
            control_frame,
            text="添加标记点",
            command=self.add_marker_point
        )
        add_point_btn.grid(row=0, column=1, padx=5, pady=2)

        remove_point_btn = ttk.Button(
            control_frame,
            text="删除标记点",
            command=self.remove_marker_point
        )
        remove_point_btn.grid(row=0, column=2, padx=5, pady=2)

        register_btn = ttk.Button(
            control_frame,
            text="配准",
            command=self.register_points
        )
        register_btn.grid(row=0, column=3, padx=5, pady=2)

        close_hl_btn = ttk.Button(
            control_frame,
            text="关闭HoloLens",
            command=self.close_hololens_app
        )
        close_hl_btn.grid(row=0, column=4, padx=5, pady=2)

        test_control_btn = ttk.Button(
            control_frame,
            text="测试控制回包",
            command=self.test_control_roundtrip
        )
        test_control_btn.grid(row=0, column=5, padx=5, pady=2)

        sync_points_btn = ttk.Button(
            control_frame,
            text="同步控制点",
            command=self.request_points_snapshot
        )
        sync_points_btn.grid(row=0, column=6, padx=5, pady=2)

        ttk.Label(control_frame, text="X:").grid(row=1, column=0, padx=(5, 2), pady=2, sticky="e")
        self.point_x_entry = ttk.Entry(control_frame, width=10)
        self.point_x_entry.insert(0, "0.0")
        self.point_x_entry.grid(row=1, column=1, padx=2, pady=2, sticky="w")

        ttk.Label(control_frame, text="Y:").grid(row=1, column=2, padx=(5, 2), pady=2, sticky="e")
        self.point_y_entry = ttk.Entry(control_frame, width=10)
        self.point_y_entry.insert(0, "0.0")
        self.point_y_entry.grid(row=1, column=3, padx=2, pady=2, sticky="w")

        ttk.Label(control_frame, text="Z:").grid(row=1, column=4, padx=(5, 2), pady=2, sticky="e")
        self.point_z_entry = ttk.Entry(control_frame, width=10)
        self.point_z_entry.insert(0, "0.0")
        self.point_z_entry.grid(row=1, column=5, padx=2, pady=2, sticky="w")

        points_frame = ttk.LabelFrame(self.root, text="控制点列表(HoloLens真实坐标)", padding=10)
        points_frame.pack(fill="both", expand=False, padx=10, pady=5)

        self.points_tree = ttk.Treeview(
            points_frame,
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

        points_scrollbar = ttk.Scrollbar(points_frame, orient="vertical", command=self.points_tree.yview)
        self.points_tree.configure(yscrollcommand=points_scrollbar.set)

        self.points_tree.pack(side="left", fill="both", expand=True)
        points_scrollbar.pack(side="right", fill="y")

        # 状态栏
        self.status_label = ttk.Label(
            self.root,
            text="就绪",
            relief="sunken",
            anchor="w"
        )
        self.status_label.pack(fill="x", padx=10, pady=(0, 5))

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

        # 扫描 .obj 和 .txt 文件
        for file_path in Path(folder).iterdir():
            if file_path.is_file() and file_path.suffix.lower() in ['.obj', '.txt']:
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
            self.log("未找到 .obj 或 .txt 文件")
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

    def close_hololens_app(self):
        # 当前 Unity 服务端默认不一定实现 close/quit 指令；仍发送尝试
        self.send_control_command("close")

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
            self.log("ℹ️ add_point 已发送，但服务端未返回坐标。请确认HoloLens已部署新版服务端。")
            self.request_points_snapshot()
            return
        if not response.get("ok", False):
            self.log("⚠️ add_point 服务端返回失败")
            return
        self.request_points_snapshot()

    def on_remove_point_success(self, response=None):
        if not response:
            self.log("ℹ️ remove_point 已发送，但服务端未返回回包。")
            self.request_points_snapshot()
            return
        if not response.get("ok", False):
            self.log("⚠️ remove_point 服务端返回失败")
            return
        self.request_points_snapshot()

    def request_points_snapshot(self):
        self.send_control_command("get_points", success_callback=self.on_get_points_success)

    def on_get_points_success(self, response=None):
        if not response:
            self.log("⚠️ get_points 未收到回包")
            return
        if not response.get("ok", False):
            self.log(f"⚠️ get_points 失败: {response.get('error', 'unknown')}")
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
        self.log(f"📍 已同步控制点: {len(parsed_points)} 个")

    def refresh_points_tree(self):
        for item in self.points_tree.get_children():
            self.points_tree.delete(item)

        for idx, (x, y, z) in enumerate(self.control_points, 1):
            self.points_tree.insert("", "end", values=(idx, f"{x:.4f}", f"{y:.4f}", f"{z:.4f}"))

    def send_control_command(self, command_type, success_callback=None):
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
            args=(ip, control_port, command_type, success_callback),
            daemon=True
        )
        thread.start()

    def send_control_command_thread(self, ip, control_port, command_type, success_callback=None):
        try:
            payload = {"type": command_type}
            data = (json.dumps(payload, ensure_ascii=False) + "\n").encode("utf-8")
            self.log(f"📨 控制命令payload: {json.dumps(payload, ensure_ascii=False)}")

            with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
                # 控制命令可能需要等待 Unity 主线程调度，给足回包时间
                sock.settimeout(20)
                sock.connect((ip, control_port))
                sock.sendall(data)
                response_line = b""
                try:
                    while True:
                        chunk = sock.recv(4096)
                        if not chunk:
                            break
                        response_line += chunk
                        if b"\n" in response_line:
                            break
                except socket.timeout:
                    # 旧版服务端可能不回包，或网络延迟导致超时
                    self.log(f"⏱️ 等待控制回包超时: {ip}:{control_port}")
                    # 保留已接收的部分数据，后续尝试解析
                    pass

            response = {}
            if response_line:
                raw = response_line.decode("utf-8", errors="replace").strip()
                raw = raw.lstrip("\ufeff")
                if "\n" in raw:
                    raw = raw.splitlines()[0].strip()
                self.log(f"📥 控制回包原文: {raw}")
                try:
                    response = json.loads(raw)
                except Exception:
                    self.log("⚠️ 控制回包不是合法JSON")
                    response = {}

            self.log(f"✅ 控制命令已发送: {command_type} -> {ip}:{control_port}")
            if not response:
                self.log("ℹ️ 未收到HoloLens回包（可能是旧版服务端），命令已发送。")
            self.status_label["text"] = f"控制命令发送成功: {command_type}"

            if success_callback:
                self.root.after(0, lambda r=response: success_callback(r))
        except Exception as e:
            self.log(f"❌ 控制命令发送失败({command_type}): {str(e)}")
            self.status_label["text"] = f"控制命令发送失败: {command_type}"

    def log(self, message):
        """添加日志"""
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

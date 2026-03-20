import traceback
import tkinter as tk
from pathlib import Path
from tkinter import messagebox, scrolledtext

from app_protocol import SenderAppProtocol


DEBUG_INFO_TEXT = """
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


class FileInspectionService:
    def __init__(self, app: SenderAppProtocol):
        self.app = app

    def refresh_files(self):
        app = self.app
        folder = app.folder_path.get()

        if not folder or not Path(folder).exists():
            messagebox.showwarning("警告", "请选择有效的文件夹")
            return

        for item in app.file_tree.get_children():
            app.file_tree.delete(item)

        app.files_to_send = []

        for file_path in Path(folder).iterdir():
            if file_path.is_file() and file_path.suffix.lower() in [".obj", ".txt", ".csv", ".json"]:
                app.files_to_send.append(file_path)
                size = file_path.stat().st_size
                size_str = app.format_size(size)
                app.file_tree.insert("", "end", values=(file_path.name, size_str, file_path.suffix.upper()))

        if app.files_to_send:
            app.send_btn["state"] = "normal"
            app.log(f"找到 {len(app.files_to_send)} 个文件")
            app._set_status_text(f"找到 {len(app.files_to_send)} 个文件")
        else:
            app.send_btn["state"] = "disabled"
            app.log("未找到可发送文件(.obj/.txt/.csv/.json)")
            app._set_status_text("未找到文件")

    def show_model_debug_info(self):
        app = self.app
        debug_window = tk.Toplevel(app.root)
        debug_window.title("模型加载诊断")
        debug_window.geometry("600x500")
        debug_window.resizable(True, True)

        text = scrolledtext.ScrolledText(debug_window, wrap="word", font=("Consolas", 10))
        text.pack(fill="both", expand=True, padx=10, pady=10)
        text.insert("1.0", DEBUG_INFO_TEXT)
        text.config(state="disabled")

    def check_files(self):
        app = self.app
        if not app.files_to_send:
            messagebox.showinfo("提示", "请先选择文件夹并刷新文件列表")
            return

        self._log_and_print("\n" + "=" * 60)
        self._log_and_print("📋 开始检查文件...")
        print("文件检查报告")
        print("=" * 60)

        for file_path in app.files_to_send:
            self._log_and_print(f"\n📄 文件: {file_path.name}")
            print("-" * 60)
            try:
                size = file_path.stat().st_size
                self._log_and_print(f"   大小: {app.format_size(size)} ({size} 字节)")

                suffix = file_path.suffix.lower()
                if suffix == ".txt":
                    with open(file_path, "r", encoding="utf-8") as f:
                        lines = f.readlines()
                    self._preview_lines(lines, "TXT")
                elif suffix in [".csv", ".json"]:
                    with open(file_path, "r", encoding="utf-8") as f:
                        lines = f.read().splitlines()
                    self._preview_lines(lines, suffix.upper().lstrip("."))
                elif suffix == ".obj":
                    with open(file_path, "r", encoding="utf-8") as f:
                        lines = f.readlines()
                    self._check_obj(lines)
            except Exception as ex:
                app.log(f"   ❌ 检查失败: {str(ex)}")
                print(f"❌ 检查失败: {str(ex)}")
                traceback.print_exc()

        app.log("\n" + "=" * 60)
        app.log("✅ 文件检查完成")
        print("\n" + "=" * 60)

        messagebox.showinfo("检查完成", f"已检查 {len(app.files_to_send)} 个文件\n详细信息请查看日志和控制台")

    def _preview_lines(self, lines, label):
        app = self.app
        app.log(f"   行数: {len(lines)}")
        app.log("   内容预览:")
        print(f"{label} 行数: {len(lines)}")
        for i, line in enumerate(lines[:10], 1):
            preview = line.strip()
            app.log(f"      {i}. {preview[:120]}")
            print(f"  {i}. {preview[:120]}")
        if len(lines) > 10:
            app.log(f"      ... (还有 {len(lines) - 10} 行)")
            print(f"... (还有 {len(lines) - 10} 行)")

    def _check_obj(self, lines):
        app = self.app
        app.log(f"   总行数: {len(lines)}")

        v_count = sum(1 for line in lines if line.startswith("v "))
        vt_count = sum(1 for line in lines if line.startswith("vt "))
        vn_count = sum(1 for line in lines if line.startswith("vn "))
        f_count = sum(1 for line in lines if line.startswith("f "))
        mtllib_count = sum(1 for line in lines if line.startswith("mtllib "))
        usemtl_count = sum(1 for line in lines if line.startswith("usemtl "))

        app.log(f"   顶点 (v): {v_count}")
        app.log(f"   纹理坐标 (vt): {vt_count}")
        app.log(f"   法线 (vn): {vn_count}")
        app.log(f"   面 (f): {f_count}")
        app.log(f"   材质库 (mtllib): {mtllib_count}")
        app.log(f"   材质引用 (usemtl): {usemtl_count}")

        print(f"顶点 (v): {v_count}")
        print(f"纹理坐标 (vt): {vt_count}")
        print(f"法线 (vn): {vn_count}")
        print(f"面 (f): {f_count}")
        print(f"材质库 (mtllib): {mtllib_count}")
        print(f"材质引用 (usemtl): {usemtl_count}")

        app.log("   文件头预览:")
        print("\n文件头预览:")
        for i, line in enumerate(lines[:5], 1):
            content = line.strip()
            app.log(f"      {i}. {content[:80]}")
            print(f"  {i}. {content[:80]}")

        if v_count == 0:
            app.log("   ⚠️ 警告: 没有顶点数据!")
            print("⚠️ 警告: 没有顶点数据!")
        if f_count == 0:
            app.log("   ⚠️ 警告: 没有面数据!")
            print("⚠️ 警告: 没有面数据!")

    def _log_and_print(self, message):
        self.app.log(message)
        print(message)

import socket
import struct
import threading
import time
import traceback
from tkinter import messagebox
from app_protocol import SenderAppProtocol
from ui_messages import ERR_ENTER_IP, ERR_PORT_NUMERIC, WARN_NO_FILES


class UploadService:
    def __init__(self, app: SenderAppProtocol):
        self.app = app

    def test_connection(self):
        app = self.app
        ip = app.ip_entry.get().strip()
        port_str = app.port_entry.get().strip()

        if not ip:
            messagebox.showerror("错误", ERR_ENTER_IP)
            return

        try:
            port = int(port_str)
        except ValueError:
            messagebox.showerror("错误", ERR_PORT_NUMERIC)
            return

        thread = threading.Thread(
            target=self.test_connection_thread,
            args=(ip, port),
            daemon=True,
        )
        thread.start()

    def test_connection_thread(self, ip, port):
        app = self.app
        app.log(f"🔍 测试连接 {ip}:{port}...")
        app._set_status_text(f"正在测试连接 {ip}:{port}...")

        try:
            sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            sock.settimeout(5)
            sock.connect((ip, port))
            sock.close()

            app.log("✅ 连接成功！HoloLens 设备在线。")
            app._set_status_text("连接成功")

            app.root.after(
                0,
                lambda: messagebox.showinfo(
                    "连接成功",
                    f"成功连接到 HoloLens 设备！\n\nIP: {ip}\n端口: {port}\n\n可以开始发送文件了。",
                ),
            )
        except Exception as ex:
            error_msg = f"无法连接到 HoloLens:\n{str(ex)}"
            app.log(f"❌ 连接失败: {str(ex)}")
            app._set_status_text("连接失败")

            print("\n" + "=" * 60)
            print("测试连接失败:")
            print(error_msg)
            traceback.print_exc()
            print("=" * 60 + "\n")

            app.root.after(
                0,
                lambda: messagebox.showerror("连接失败", error_msg),
            )

    def send_all_files(self):
        app = self.app
        if not app.files_to_send:
            messagebox.showwarning("警告", WARN_NO_FILES)
            return

        ip = app.ip_entry.get().strip()
        port_str = app.port_entry.get().strip()

        if not ip:
            messagebox.showerror("错误", ERR_ENTER_IP)
            return

        try:
            port = int(port_str)
        except ValueError:
            messagebox.showerror("错误", ERR_PORT_NUMERIC)
            return

        app.send_btn["state"] = "disabled"
        app.progress["maximum"] = len(app.files_to_send)
        app.progress["value"] = 0

        thread = threading.Thread(
            target=self.send_files_thread,
            args=(ip, port),
            daemon=True,
        )
        thread.start()

    def send_files_thread(self, ip, port):
        app = self.app
        sock = None
        try:
            try:
                delay = float(app.delay_entry.get().strip())
            except ValueError:
                delay = 0.5

            app.log(f"🔗 连接到 {ip}:{port}...")
            app.log("📦 将在单个连接中发送所有文件")
            if delay > 0:
                app.log(f"⏱️ 文件间延迟: {delay} 秒")
            app._set_status_text(f"正在连接 {ip}:{port}...")

            sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            sock.settimeout(60)
            sock.connect((ip, port))
            app.log("✅ 连接成功！")

            success_count = 0
            failed_files = []

            for idx, file_path in enumerate(app.files_to_send):
                try:
                    app.log(f"[{idx + 1}/{len(app.files_to_send)}] 发送: {file_path.name}")
                    self.send_file_single_connection(sock, file_path)
                    success_count += 1

                    app.root.after(0, lambda v=idx + 1: app.progress.configure(value=v))

                    if idx < len(app.files_to_send) - 1 and delay > 0:
                        app.log(f"   ⏳ 等待 {delay} 秒...")
                        time.sleep(delay)
                except Exception as ex:
                    app.log(f"❌ 发送失败: {file_path.name} - {str(ex)}")
                    failed_files.append((file_path.name, str(ex)))
                    print(f"\n❌ 发送文件失败: {file_path.name}")
                    print(f"   错误: {str(ex)}")
                    traceback.print_exc()

            app.log("📋 所有文件发送完毕，关闭连接")
            sock.close()
            app.root.after(0, lambda: app.progress.configure(value=len(app.files_to_send)))

            if failed_files:
                error_msg = f"发送完成！\n成功: {success_count}/{len(app.files_to_send)}\n\n失败文件:\n"
                for name, err in failed_files[:5]:
                    error_msg += f"• {name}: {err}\n"
                if len(failed_files) > 5:
                    error_msg += f"... 还有 {len(failed_files) - 5} 个文件失败"

                print("\n" + "=" * 60)
                print("发送失败详情:")
                print(error_msg)
                print("=" * 60 + "\n")
                app.log("\n" + "=" * 50)
                app.log("发送失败详情:")
                for name, err in failed_files:
                    app.log(f"  • {name}: {err}")
                app.log("=" * 50)

                app.root.after(0, lambda msg=error_msg: messagebox.showwarning("部分失败", msg))
            else:
                app.root.after(
                    0,
                    lambda: messagebox.showinfo(
                        "成功",
                        f"所有文件发送成功！\n共 {success_count} 个文件\n\n请在 HoloLens 上查看模型",
                    ),
                )

            app.log(f"✅ 发送完成: {success_count}/{len(app.files_to_send)} 成功")
            app._set_status_text(f"发送完成: {success_count}/{len(app.files_to_send)}")
        except Exception as ex:
            error_msg = f"无法连接到 HoloLens:\n{str(ex)}"
            app.log(f"❌ 连接错误: {str(ex)}")

            print("\n" + "=" * 60)
            print("连接错误:")
            print(error_msg)
            print("=" * 60 + "\n")
            traceback.print_exc()

            app.root.after(
                0,
                lambda msg=error_msg: messagebox.showerror("错误", msg),
            )
            app._set_status_text("连接失败")
        finally:
            if sock:
                try:
                    sock.close()
                except Exception:
                    pass
            app.root.after(0, lambda: app.send_btn.configure(state="normal"))

    def send_file_single_connection(self, sock, file_path):
        app = self.app
        with open(file_path, "rb") as f:
            file_data = f.read()

        file_name = file_path.name
        file_name_bytes = file_name.encode("utf-8")

        size_bytes = struct.pack(">Q", len(file_data))
        sock.sendall(size_bytes)

        name_len_bytes = struct.pack(">H", len(file_name_bytes))
        sock.sendall(name_len_bytes)

        sock.sendall(file_name_bytes)
        sock.sendall(file_data)

        app.log(f"   ✓ {file_path.name} ({app.format_size(len(file_data))})")

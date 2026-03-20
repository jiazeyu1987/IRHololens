import json
import threading
import time
from typing import Optional
from tkinter import messagebox

from app_protocol import SenderAppProtocol
from ui_messages import ERR_CONTROL_PORT_NUMERIC, ERR_ENTER_IP


class ControlOrchestratorService:
    def __init__(self, app: SenderAppProtocol):
        object.__setattr__(self, "app", app)

    def __getattr__(self, name):
        return getattr(self.app, name)

    def __setattr__(self, name, value):
        if name == "app":
            object.__setattr__(self, name, value)
            return
        setattr(self.app, name, value)

    def _read_control_target(self, show_error=True):
        ip = self.ip_entry.get().strip()
        port_str = self.control_port_entry.get().strip()
        if not ip:
            if show_error:
                messagebox.showerror("错误", ERR_ENTER_IP)
            return None
        try:
            control_port = int(port_str)
        except ValueError:
            if show_error:
                messagebox.showerror("错误", ERR_CONTROL_PORT_NUMERIC)
            return None
        return ip, control_port

    def connect_control(self):
        target = self._read_control_target(show_error=True)
        if target is None:
            return
        ip, control_port = target

        self.set_control_status("连接中...")

        def _work():
            try:
                self.control_log("尝试建立控制长连接...")
                self.control_client.ensure_connected(ip, control_port)
                self.set_control_status(f"已连接 {ip}:{control_port}")
                self.control_log(f"✅ 控制端已连接: {ip}:{control_port}")
                self.root.after(0, lambda: self.send_control_command("get_capabilities", success_callback=self.on_get_capabilities_success))
                self.root.after(0, lambda: self.send_control_command("get_error_codes", success_callback=self.on_get_error_codes_success))
                self.root.after(
                    0,
                    lambda: self.send_control_command(
                        "set_log_enabled",
                        success_callback=self.on_set_log_enabled_success,
                        extra_payload={"log_enabled": bool(self.client_log_enabled_var.get())},
                    ),
                )
                self.root.after(0, self.start_health_polling)
            except Exception as e:
                self.control_client.close()
                self.set_control_status("连接失败")
                self.control_log(f"❌ 控制端连接失败: {e}")

        threading.Thread(target=_work, daemon=True).start()

    def disconnect_control(self):
        def _work():
            self.stop_health_polling()
            self.control_client.close()
            self.set_control_status("未连接")
            self._set_health_text("健康状态: 未连接")
            self.control_log("🔌 控制端已断开")

        threading.Thread(target=_work, daemon=True).start()

    def send_control_command(self, command_type, success_callback=None, extra_payload: Optional[dict] = None):
        target = self._read_control_target(show_error=True)
        if target is None:
            return
        ip, control_port = target

        thread = threading.Thread(
            target=self.send_control_command_thread,
            args=(ip, control_port, command_type, success_callback, extra_payload),
            daemon=True,
        )
        thread.start()

    def send_control_command_thread(self, ip, control_port, command_type, success_callback=None, extra_payload=None):
        req_id = self.control_client.next_request_id()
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
            if not self.control_client.is_connected_to(ip, control_port):
                raise RuntimeError("控制端未连接，请先点击“连接控制端”")
            response = self.control_client.send_request(ip, control_port, payload)
            if response and response.get("status") == "queued":
                action_id = response.get("action_id", req_id)
                self.control_log(f"⏳ action[{action_id}] 已排队，等待执行完成")
                response = self.control_client.poll_action_status(ip, control_port, action_id)
            elapsed_ms = int((time.perf_counter() - t0) * 1000)

            self.control_log(f"✅ 控制命令已发送[{req_id}]: {command_type} -> {ip}:{control_port}, elapsed={elapsed_ms}ms")
            if not response:
                self.control_log(f"ℹ️ 未收到控制回包[{req_id}]")
            if response and not response.get("ok", False):
                self._set_status_text(f"控制命令失败: {command_type}")
            else:
                self._set_status_text(f"控制命令发送成功: {command_type}")

            if success_callback:
                self.root.after(0, lambda r=response: success_callback(r))
        except Exception as e:
            self.control_log(f"❌ 控制命令发送失败[{req_id}]({command_type}): {str(e)}")
            self._set_status_text(f"控制命令发送失败: {command_type}")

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
        self.control_client.close()
        self.root.destroy()

import tkinter as tk
from tkinter import ttk, colorchooser
from app_protocol import SenderAppProtocol


class ModelPanelService:
    def __init__(self, app: SenderAppProtocol):
        self.app = app

    def refresh_models_panel(self):
        app = self.app
        for child in app.models_rows_frame.winfo_children():
            child.destroy()

        for idx, item in enumerate(app.model_items):
            name = item["name"]
            model_name = item.get("model_name", "")
            child_name = item.get("child_name", "")
            r, g, b = item["r"], item["g"], item["b"]
            opacity_percent = int(item.get("opacity_percent", self.alpha_to_percent(float(item.get("a", 1.0)))))

            row = ttk.Frame(app.models_rows_frame)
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
                command=lambda n=name, mn=model_name, cn=child_name, cr=r, cg=g, cb=b: self.change_model_color(n, mn, cn, cr, cg, cb),
            ).pack(side="left", padx=(0, 4))
            ttk.Button(
                row,
                text=f"{opacity_percent}%",
                command=lambda n=name, mn=model_name, cn=child_name: self.cycle_model_opacity(n, mn, cn),
            ).pack(side="left")

    def change_model_color(self, display_name, model_name, child_name, cur_r, cur_g, cur_b):
        app = self.app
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
            app.control_log("⚠️ 颜色解析失败")
            return

        for item in app.model_items:
            if item["name"] == display_name:
                item["r"] = r
                item["g"] = g
                item["b"] = b
                break
        self.refresh_models_panel()

        if model_name and child_name:
            app.send_control_command(
                "set_child_color",
                extra_payload={"model_name": model_name, "child_name": child_name, "colorR": r, "colorG": g, "colorB": b},
                success_callback=lambda resp: self.on_model_action_done("set_child_color", display_name, resp),
            )
        else:
            app.send_control_command(
                "set_model_color",
                extra_payload={"model_name": display_name, "colorR": r, "colorG": g, "colorB": b},
                success_callback=lambda resp: self.on_model_action_done("set_model_color", display_name, resp),
            )

    def cycle_model_opacity(self, display_name, model_name, child_name):
        app = self.app
        for item in app.model_items:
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
            app.send_control_command(
                "cycle_child_opacity",
                extra_payload={"model_name": model_name, "child_name": child_name},
                success_callback=lambda resp: self.on_model_action_done("cycle_child_opacity", display_name, resp),
            )
        else:
            app.send_control_command(
                "cycle_model_opacity",
                extra_payload={"model_name": display_name},
                success_callback=lambda resp: self.on_model_action_done("cycle_model_opacity", display_name, resp),
            )

    def on_model_action_done(self, action, model_name, response=None):
        app = self.app
        if not response:
            app.control_log(f"⚠️ {action} 未收到回包: {model_name}")
            return
        if not response.get("ok", False):
            app.control_log(f"⚠️ {action} 失败: {model_name}, error={response.get('error', 'unknown')}")
            return
        app.control_log(f"✅ {action} 已发送: {model_name}（模型列表仅在手动“读取模型列表”时刷新）")

    @staticmethod
    def alpha_to_percent(alpha):
        if alpha >= 0.65:
            return 100
        if alpha > 0.05:
            return 30
        return 0

    @staticmethod
    def percent_to_alpha(percent):
        if percent >= 100:
            return 1.0
        if percent >= 30:
            return 0.3
        return 0.0

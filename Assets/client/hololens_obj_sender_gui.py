#!/usr/bin/env python3
"""
Single-file HoloLens uploader GUI.
- Select a folder
- Send all .obj files and name.txt to HoloLens (TCP, default port 9000)
- Show progress and logs

Protocol (matches Unity ModelReceiverServer):
[8 bytes file size][2 bytes file name length][UTF-8 file name][file bytes]
"""

from __future__ import annotations

import socket
import struct
import threading
import time
from dataclasses import dataclass
from pathlib import Path
from typing import List, Tuple

import tkinter as tk
from tkinter import filedialog, messagebox, ttk
from tkinter.scrolledtext import ScrolledText


@dataclass
class FileItem:
    path: Path
    size: int


class HoloLensUploaderApp:
    def __init__(self, root: tk.Tk) -> None:
        self.root = root
        self.root.title("HoloLens OBJ Sender")
        self.root.geometry("760x560")

        self.ip_var = tk.StringVar(value="127.0.0.1")
        self.port_var = tk.StringVar(value="9000")
        self.folder_var = tk.StringVar(value="")
        self.delay_var = tk.StringVar(value="1.0")
        self.status_var = tk.StringVar(value="Ready")
        self.current_var = tk.StringVar(value="")
        self.total_var = tk.StringVar(value="Total: 0 files, 0 B")

        self.files: List[FileItem] = []
        self._sending = False

        self._build_ui()

    def _build_ui(self) -> None:
        top = ttk.Frame(self.root, padding=10)
        top.pack(fill="x")

        ttk.Label(top, text="IP:").grid(row=0, column=0, sticky="w", padx=(0, 6))
        ttk.Entry(top, textvariable=self.ip_var, width=18).grid(row=0, column=1, sticky="w")

        ttk.Label(top, text="Port:").grid(row=0, column=2, sticky="w", padx=(12, 6))
        ttk.Entry(top, textvariable=self.port_var, width=8).grid(row=0, column=3, sticky="w")

        ttk.Label(top, text="Delay(s):").grid(row=0, column=4, sticky="w", padx=(12, 6))
        ttk.Entry(top, textvariable=self.delay_var, width=7).grid(row=0, column=5, sticky="w")

        ttk.Button(top, text="Test", command=self.test_connection).grid(row=0, column=6, padx=(12, 0))

        folder = ttk.Frame(self.root, padding=(10, 0, 10, 10))
        folder.pack(fill="x")

        ttk.Label(folder, text="Folder:").grid(row=0, column=0, sticky="w", padx=(0, 6))
        ttk.Entry(folder, textvariable=self.folder_var).grid(row=0, column=1, sticky="ew")
        ttk.Button(folder, text="Browse", command=self.choose_folder).grid(row=0, column=2, padx=(8, 0))
        ttk.Button(folder, text="Refresh", command=self.scan_files).grid(row=0, column=3, padx=(8, 0))
        folder.columnconfigure(1, weight=1)

        list_frame = ttk.LabelFrame(self.root, text="Files to send", padding=10)
        list_frame.pack(fill="both", expand=True, padx=10)

        self.tree = ttk.Treeview(list_frame, columns=("name", "size", "type"), show="headings", height=10)
        self.tree.heading("name", text="Name")
        self.tree.heading("size", text="Size")
        self.tree.heading("type", text="Type")
        self.tree.column("name", width=430)
        self.tree.column("size", width=120, anchor="e")
        self.tree.column("type", width=100, anchor="center")

        sb = ttk.Scrollbar(list_frame, orient="vertical", command=self.tree.yview)
        self.tree.configure(yscrollcommand=sb.set)
        self.tree.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")

        progress = ttk.Frame(self.root, padding=10)
        progress.pack(fill="x")

        self.progress = ttk.Progressbar(progress, mode="determinate")
        self.progress.pack(fill="x")
        ttk.Label(progress, textvariable=self.current_var).pack(anchor="w", pady=(6, 0))
        ttk.Label(progress, textvariable=self.total_var).pack(anchor="w")

        log_frame = ttk.LabelFrame(self.root, text="Log", padding=10)
        log_frame.pack(fill="both", expand=True, padx=10, pady=(0, 10))

        self.log_box = ScrolledText(log_frame, height=9, state="disabled")
        self.log_box.pack(fill="both", expand=True)

        bottom = ttk.Frame(self.root, padding=(10, 0, 10, 10))
        bottom.pack(fill="x")

        self.send_btn = ttk.Button(bottom, text="Send", command=self.send_files, state="disabled")
        self.send_btn.pack(side="left")
        ttk.Button(bottom, text="Clear Log", command=self.clear_log).pack(side="left", padx=(8, 0))
        ttk.Label(bottom, textvariable=self.status_var).pack(side="right")

    def choose_folder(self) -> None:
        folder = filedialog.askdirectory(title="Select folder with OBJ and name.txt")
        if not folder:
            return
        self.folder_var.set(folder)
        self.scan_files()

    def scan_files(self) -> None:
        folder = self.folder_var.get().strip()
        self.tree.delete(*self.tree.get_children())
        self.files = []

        if not folder:
            self.status_var.set("Please select a folder")
            self.send_btn.configure(state="disabled")
            return

        base = Path(folder)
        if not base.exists() or not base.is_dir():
            messagebox.showerror("Invalid folder", "Folder does not exist.")
            self.status_var.set("Invalid folder")
            self.send_btn.configure(state="disabled")
            return

        candidates: List[Path] = []

        for p in sorted(base.iterdir(), key=lambda x: x.name.lower()):
            if not p.is_file():
                continue
            name_lower = p.name.lower()
            if name_lower == "name.txt":
                candidates.append(p)
            elif p.suffix.lower() == ".obj":
                candidates.append(p)

        for p in candidates:
            size = p.stat().st_size
            item = FileItem(path=p, size=size)
            self.files.append(item)
            ext = p.suffix.lower() if p.suffix else "-"
            self.tree.insert("", "end", values=(p.name, format_bytes(size), ext))

        total = sum(x.size for x in self.files)
        self.total_var.set(f"Total: {len(self.files)} files, {format_bytes(total)}")

        if self.files:
            if not any(item.path.suffix.lower() == ".obj" for item in self.files):
                self.send_btn.configure(state="disabled")
                self.status_var.set("No OBJ found")
                self.log("No OBJ file found, sending disabled.")
                return
            self.send_btn.configure(state="normal")
            self.status_var.set(f"Found {len(self.files)} files")
            self.log(f"Found {len(self.files)} files in {base}")
        else:
            self.send_btn.configure(state="disabled")
            self.status_var.set("No .obj or name.txt found")
            self.log("No .obj or name.txt found")

    def test_connection(self) -> None:
        try:
            host, port = self._get_target()
        except ValueError as exc:
            messagebox.showerror("Input error", str(exc))
            return

        self.status_var.set("Testing connection...")
        self.log(f"Testing {host}:{port} ...")

        def work() -> None:
            try:
                with socket.create_connection((host, port), timeout=5):
                    self._ui(lambda: self._on_test_result(True, f"Connected to {host}:{port}"))
            except Exception as exc:  # noqa: BLE001
                self._ui(lambda: self._on_test_result(False, f"Connect failed: {exc}"))

        threading.Thread(target=work, daemon=True).start()

    def _on_test_result(self, ok: bool, msg: str) -> None:
        self.log(msg)
        self.status_var.set("Connection OK" if ok else "Connection failed")
        if ok:
            messagebox.showinfo("Connection", msg)
        else:
            messagebox.showwarning("Connection", msg)

    def send_files(self) -> None:
        if self._sending:
            return
        if not self.files:
            messagebox.showwarning("No files", "Please select a valid folder first.")
            return

        try:
            host, port = self._get_target()
        except ValueError as exc:
            messagebox.showerror("Input error", str(exc))
            return
        try:
            delay_seconds = float(self.delay_var.get().strip())
            if delay_seconds < 0:
                raise ValueError
        except ValueError:
            messagebox.showerror("Input error", "Delay must be a non-negative number.")
            return

        self._sending = True
        self.send_btn.configure(state="disabled")
        total_size = max(sum(f.size for f in self.files), 1)
        self.progress.configure(maximum=total_size, value=0)
        self.current_var.set("")
        self.status_var.set("Sending...")

        threading.Thread(target=self._send_worker, args=(host, port, delay_seconds), daemon=True).start()

    def _send_worker(self, host: str, port: int, delay_seconds: float) -> None:
        total_bytes_sent = 0
        total_size = sum(f.size for f in self.files)

        try:
            self._ui(lambda: self.log(f"Sending with per-file reconnect to {host}:{port}, delay={delay_seconds:.2f}s"))

            for idx, item in enumerate(self.files, start=1):
                self._ui(lambda i=idx, n=item.path.name: self.current_var.set(f"[{i}/{len(self.files)}] {n}"))
                with socket.create_connection((host, port), timeout=10) as sock:
                    sock.settimeout(60)
                    total_bytes_sent = self._send_one_file(sock, item, total_bytes_sent)
                self._ui(lambda b=total_bytes_sent: self.progress.configure(value=b))
                self._ui(lambda n=item.path.name: self.log(f"Sent: {n}"))
                if idx < len(self.files) and delay_seconds > 0:
                    time.sleep(delay_seconds)

            self._ui(lambda: self._send_done(True, f"Done. {len(self.files)} files, {format_bytes(total_size)} sent."))
        except Exception as exc:  # noqa: BLE001
            self._ui(lambda: self._send_done(False, f"Send failed: {exc}"))

    def _send_one_file(self, sock: socket.socket, item: FileItem, total_sent: int) -> int:
        name_bytes = item.path.name.encode("utf-8")
        if len(name_bytes) > 65535:
            raise ValueError(f"File name too long: {item.path.name}")

        sock.sendall(struct.pack(">Q", item.size))
        sock.sendall(struct.pack(">H", len(name_bytes)))
        sock.sendall(name_bytes)

        with item.path.open("rb") as f:
            while True:
                chunk = f.read(64 * 1024)
                if not chunk:
                    break
                sock.sendall(chunk)
                total_sent += len(chunk)
                self._ui(lambda b=total_sent: self.progress.configure(value=b))
        return total_sent

    def _send_done(self, ok: bool, msg: str) -> None:
        self._sending = False
        self.send_btn.configure(state="normal" if self.files else "disabled")
        self.status_var.set("Done" if ok else "Error")
        self.log(msg)
        self.current_var.set("")
        if ok:
            messagebox.showinfo("Send", msg)
        else:
            messagebox.showerror("Send", msg)

    def _get_target(self) -> Tuple[str, int]:
        host = self.ip_var.get().strip()
        if not host:
            raise ValueError("IP is required")
        try:
            port = int(self.port_var.get().strip())
        except Exception as exc:  # noqa: BLE001
            raise ValueError("Port must be an integer") from exc
        if port < 1 or port > 65535:
            raise ValueError("Port out of range")
        return host, port

    def clear_log(self) -> None:
        self.log_box.configure(state="normal")
        self.log_box.delete("1.0", "end")
        self.log_box.configure(state="disabled")

    def log(self, text: str) -> None:
        self.log_box.configure(state="normal")
        self.log_box.insert("end", text + "\n")
        self.log_box.see("end")
        self.log_box.configure(state="disabled")

    def _ui(self, fn) -> None:
        self.root.after(0, fn)


def format_bytes(size: int) -> str:
    value = float(size)
    for unit in ("B", "KB", "MB", "GB", "TB"):
        if value < 1024.0 or unit == "TB":
            return f"{value:.2f} {unit}"
        value /= 1024.0
    return f"{size} B"


def main() -> None:
    root = tk.Tk()
    app = HoloLensUploaderApp(root)
    root.mainloop()


if __name__ == "__main__":
    main()

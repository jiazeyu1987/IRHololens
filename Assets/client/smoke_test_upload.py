#!/usr/bin/env python3
import os
import socket
import struct
import tempfile


def send_file(ip, port, file_path):
    with open(file_path, "rb") as f:
        data = f.read()
    name = os.path.basename(file_path).encode("utf-8")
    header = struct.pack(">Q", len(data)) + struct.pack(">H", len(name)) + name

    with socket.create_connection((ip, port), timeout=10) as s:
        s.sendall(header)
        s.sendall(data)


def main():
    ip = "127.0.0.1"
    port = 9000
    with tempfile.TemporaryDirectory() as td:
        txt = os.path.join(td, "smoke_test.txt")
        with open(txt, "w", encoding="utf-8") as f:
            f.write("smoke upload test\n")
        send_file(ip, port, txt)
        print(f"upload ok: {ip}:{port} -> {os.path.basename(txt)}")


if __name__ == "__main__":
    main()

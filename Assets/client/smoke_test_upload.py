#!/usr/bin/env python3
import argparse
import json
import os
import socket
import struct
import sys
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
    parser = argparse.ArgumentParser(description="HoloLens upload smoke test (obj/txt/csv/json)")
    parser.add_argument("--ip", default="127.0.0.1", help="Server IP")
    parser.add_argument("--port", type=int, default=9000, help="File upload port")
    args = parser.parse_args()

    ip = args.ip
    port = args.port
    with tempfile.TemporaryDirectory() as td:
        txt = os.path.join(td, "name.txt")
        with open(txt, "w", encoding="utf-8", newline="\n") as f:
            f.write("F3\n")
            f.write("left_eye\n")
            f.write("right_eye\n")
            f.write("nose_tip\n")
            f.write("mouth_corner\n")

        obj = os.path.join(td, "skin.obj")
        with open(obj, "w", encoding="utf-8", newline="\n") as f:
            f.write("# minimal obj for upload smoke test\n")
            f.write("o smoke_skin\n")
            f.write("v 0 0 0\n")
            f.write("v 1 0 0\n")
            f.write("v 0 1 0\n")
            f.write("f 1 2 3\n")

        csv_path = os.path.join(td, "mark_points.csv")
        with open(csv_path, "w", encoding="utf-8", newline="\n") as f:
            f.write("name,x,y,z\n")
            f.write("F3,12.0,34.0,56.0\n")
            f.write("left_eye,20.0,30.0,40.0\n")
            f.write("right_eye,22.0,30.0,40.0\n")
            f.write("nose_tip,21.0,28.0,44.0\n")
            f.write("mouth_corner,21.0,24.0,42.0\n")

        json_path = os.path.join(td, "mark_points.json")
        with open(json_path, "w", encoding="utf-8", newline="\n") as f:
            json.dump(
                [
                    {"name": "F3", "x": 12.0, "y": 34.0, "z": 56.0},
                    {"name": "left_eye", "x": 20.0, "y": 30.0, "z": 40.0},
                    {"name": "right_eye", "x": 22.0, "y": 30.0, "z": 40.0},
                    {"name": "nose_tip", "x": 21.0, "y": 28.0, "z": 44.0},
                    {"name": "mouth_corner", "x": 21.0, "y": 24.0, "z": 42.0},
                ],
                f,
                ensure_ascii=False,
            )

        files = [txt, obj, csv_path, json_path]
        for path in files:
            send_file(ip, port, path)
            print(f"upload ok: {ip}:{port} -> {os.path.basename(path)}")

        # 保留一个最简文本上传回归点
        extra_txt = os.path.join(td, "smoke_test.txt")
        with open(extra_txt, "w", encoding="utf-8", newline="\n") as f:
            f.write("smoke upload test\n")
        send_file(ip, port, extra_txt)
        print(f"upload ok: {ip}:{port} -> {os.path.basename(extra_txt)}")


if __name__ == "__main__":
    try:
        main()
    except ConnectionRefusedError:
        print("upload failed: connection refused. Please start Unity ModelReceiverServer and verify --ip/--port.")
        sys.exit(2)
    except OSError as ex:
        print(f"upload failed: {ex}")
        sys.exit(2)

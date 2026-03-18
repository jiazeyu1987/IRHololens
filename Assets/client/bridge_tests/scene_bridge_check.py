#!/usr/bin/env python3
import argparse
import os
import re
import sys
from typing import Dict, List, Tuple


HEADER_RE = re.compile(r"^--- !u!(\d+) &(-?\d+)\s*$")
GUID_RE = re.compile(r"guid:\s*([0-9a-fA-F]+)")


def read_guid(meta_path: str) -> str:
    if not os.path.exists(meta_path):
        raise FileNotFoundError(f"meta file not found: {meta_path}")
    with open(meta_path, "r", encoding="utf-8") as f:
        for line in f:
            m = GUID_RE.search(line)
            if m:
                return m.group(1).lower()
    raise RuntimeError(f"guid not found in: {meta_path}")


def split_blocks(lines: List[str]) -> List[Tuple[int, int, List[str]]]:
    blocks: List[Tuple[int, int, List[str]]] = []
    i = 0
    while i < len(lines):
        m = HEADER_RE.match(lines[i])
        if not m:
            i += 1
            continue
        t = int(m.group(1))
        fid = int(m.group(2))
        j = i + 1
        while j < len(lines) and not HEADER_RE.match(lines[j]):
            j += 1
        blocks.append((t, fid, lines[i:j]))
        i = j
    return blocks


def parse_scene(scene_path: str):
    with open(scene_path, "r", encoding="utf-8") as f:
        lines = f.read().splitlines()

    blocks = split_blocks(lines)
    go_by_id: Dict[int, Dict] = {}
    transform_by_id: Dict[int, Dict] = {}
    mono_by_id: Dict[int, Dict] = {}
    scene_roots: List[int] = []

    for t, fid, b in blocks:
        text = "\n".join(b)
        if t == 1:
            name = ""
            m_name = re.search(r"^\s*m_Name:\s*(.*)$", text, re.M)
            if m_name:
                name = m_name.group(1).strip()
            components = [int(x) for x in re.findall(r"- component: \{fileID: (-?\d+)\}", text)]
            go_by_id[fid] = {"id": fid, "name": name, "components": components, "text": text}
        elif t == 4:
            m_go = re.search(r"^\s*m_GameObject: \{fileID: (-?\d+)\}", text, re.M)
            go_id = int(m_go.group(1)) if m_go else 0
            m_father = re.search(r"^\s*m_Father: \{fileID: (-?\d+)\}", text, re.M)
            father = int(m_father.group(1)) if m_father else 0
            children = [int(x) for x in re.findall(r"^\s*-\s+\{fileID:\s*(-?\d+)\}", text, re.M)]
            transform_by_id[fid] = {
                "id": fid,
                "go_id": go_id,
                "father": father,
                "children": children,
                "text": text,
            }
        elif t == 114:
            m_go = re.search(r"^\s*m_GameObject: \{fileID: (-?\d+)\}", text, re.M)
            go_id = int(m_go.group(1)) if m_go else 0
            m_script = re.search(r"m_Script: \{fileID: 11500000, guid: ([0-9a-fA-F]+), type: 3\}", text)
            script_guid = m_script.group(1).lower() if m_script else ""
            mono_by_id[fid] = {"id": fid, "go_id": go_id, "script_guid": script_guid, "text": text}
        elif t == 1660057539:
            scene_roots = [int(x) for x in re.findall(r"^\s*-\s+\{fileID:\s*(-?\d+)\}", text, re.M)]

    return {
        "go_by_id": go_by_id,
        "transform_by_id": transform_by_id,
        "mono_by_id": mono_by_id,
        "scene_roots": scene_roots,
    }


def fail(msg: str):
    print(f"[FAIL] {msg}")
    raise AssertionError(msg)


def assert_true(cond: bool, msg: str):
    if not cond:
        fail(msg)


def find_go_by_name(go_by_id: Dict[int, Dict], name: str) -> Dict:
    for go in go_by_id.values():
        if go["name"] == name:
            return go
    fail(f"GameObject not found: {name}")
    return {}


def find_transform_by_go(transform_by_id: Dict[int, Dict], go_id: int) -> Dict:
    for t in transform_by_id.values():
        if t["go_id"] == go_id:
            return t
    fail(f"Transform not found for gameObject id={go_id}")
    return {}


def find_mono_by_go_and_guid(mono_by_id: Dict[int, Dict], go_id: int, guid: str) -> Dict:
    for m in mono_by_id.values():
        if m["go_id"] == go_id and m["script_guid"] == guid:
            return m
    fail(f"MonoBehaviour not found for go_id={go_id}, guid={guid}")
    return {}


def require_in_text(text: str, pattern: str, label: str):
    if re.search(pattern, text, re.M) is None:
        fail(f"{label}: missing pattern `{pattern}`")


def main():
    parser = argparse.ArgumentParser(description="Static checker for TrackingSample MRBridge wiring.")
    parser.add_argument("--scene", default=r"Scenes\TrackingSample.unity", help="Path to scene file.")
    parser.add_argument("--assets-root", default=".", help="Assets root path.")
    args = parser.parse_args()

    scene_path = os.path.abspath(args.scene)
    assets_root = os.path.abspath(args.assets_root)

    # Script GUIDs from meta files
    g_client = read_guid(os.path.join(assets_root, r"HoloLensIRTracking\Scripts\MRRegisterBridge\MRRegisterBridgeClient.cs.meta"))
    g_pose = read_guid(os.path.join(assets_root, r"HoloLensIRTracking\Scripts\MRRegisterBridge\MRBridgePoseDriver.cs.meta"))
    g_status = read_guid(os.path.join(assets_root, r"HoloLensIRTracking\Scripts\MRRegisterBridge\MRBridgeRuntimeStatus.cs.meta"))
    g_logger = read_guid(os.path.join(assets_root, r"HoloLensIRTracking\Scripts\MRRegisterBridge\MRBridgeRuntimeLogger.cs.meta"))
    g_integration = read_guid(os.path.join(assets_root, r"HoloLensIRTracking\Scripts\MRRegisterBridge\MRBridgeIntegrationController.cs.meta"))

    g_model_server = read_guid(os.path.join(assets_root, r"HoloLensIRTracking\Scripts\IRToolTrack\ModelReceiverServer.cs.meta"))
    g_voice = read_guid(os.path.join(assets_root, r"HoloLensIRTracking\Scripts\IRToolTrack\VoiceCommandRelay.cs.meta"))
    g_video = read_guid(os.path.join(assets_root, r"HoloLensIRTracking\Scripts\IRToolTrack\VideoReceiver.cs.meta"))
    g_startup = read_guid(os.path.join(assets_root, r"HoloLensIRTracking\Scripts\IRToolTrack\StartupSpeech.cs.meta"))

    scene = parse_scene(scene_path)
    go_by_id = scene["go_by_id"]
    transform_by_id = scene["transform_by_id"]
    mono_by_id = scene["mono_by_id"]
    scene_roots = scene["scene_roots"]

    # Required objects
    go_client = find_go_by_name(go_by_id, "MRBridgeClient")
    go_target = find_go_by_name(go_by_id, "MRBridgeTarget")
    go_status = find_go_by_name(go_by_id, "MRBridgeStatus")
    go_logger = find_go_by_name(go_by_id, "MRBridgeLogger")
    go_integ = find_go_by_name(go_by_id, "MRBridgeIntegration")
    go_main_camera = find_go_by_name(go_by_id, "Main Camera")
    go_play_space = find_go_by_name(go_by_id, "MixedRealityPlayspace")
    go_server = find_go_by_name(go_by_id, "Server")
    go_video_panel = find_go_by_name(go_by_id, "VideoPanel")

    t_client = find_transform_by_go(transform_by_id, go_client["id"])
    t_target = find_transform_by_go(transform_by_id, go_target["id"])
    t_status = find_transform_by_go(transform_by_id, go_status["id"])
    t_logger = find_transform_by_go(transform_by_id, go_logger["id"])
    t_integ = find_transform_by_go(transform_by_id, go_integ["id"])
    t_main_camera = find_transform_by_go(transform_by_id, go_main_camera["id"])
    t_play_space = find_transform_by_go(transform_by_id, go_play_space["id"])

    m_client = find_mono_by_go_and_guid(mono_by_id, go_client["id"], g_client)
    m_pose = find_mono_by_go_and_guid(mono_by_id, go_target["id"], g_pose)
    m_status = find_mono_by_go_and_guid(mono_by_id, go_status["id"], g_status)
    m_logger = find_mono_by_go_and_guid(mono_by_id, go_logger["id"], g_logger)
    m_integ = find_mono_by_go_and_guid(mono_by_id, go_integ["id"], g_integration)

    m_model_server = find_mono_by_go_and_guid(mono_by_id, go_server["id"], g_model_server)
    m_voice = find_mono_by_go_and_guid(mono_by_id, go_server["id"], g_voice)
    m_video = find_mono_by_go_and_guid(mono_by_id, go_video_panel["id"], g_video)
    m_startup = find_mono_by_go_and_guid(mono_by_id, go_server["id"], g_startup)

    # Core reference checks
    require_in_text(m_client["text"], rf"devicePoseTransform: \{{fileID: {t_main_camera['id']}\}}", "MRBridgeClient.devicePoseTransform")
    require_in_text(m_client["text"], r"port:\s*18944", "MRBridgeClient.port")
    require_in_text(m_pose["text"], rf"bridgeClient: \{{fileID: {m_client['id']}\}}", "MRBridgePoseDriver.bridgeClient")
    require_in_text(m_pose["text"], rf"targetTransform: \{{fileID: {t_target['id']}\}}", "MRBridgePoseDriver.targetTransform")
    require_in_text(m_status["text"], rf"bridgeClient: \{{fileID: {m_client['id']}\}}", "MRBridgeRuntimeStatus.bridgeClient")
    require_in_text(m_logger["text"], rf"bridgeClient: \{{fileID: {m_client['id']}\}}", "MRBridgeRuntimeLogger.bridgeClient")
    require_in_text(m_integ["text"], rf"bridgeClient: \{{fileID: {m_client['id']}\}}", "MRBridgeIntegration.bridgeClient")

    # Integration legacy components
    for mono, label in [
        (m_model_server, "ModelReceiverServer"),
        (m_voice, "VoiceCommandRelay"),
        (m_video, "VideoReceiver"),
        (m_startup, "StartupSpeech"),
    ]:
        require_in_text(m_integ["text"], rf"\{{fileID: {mono['id']}\}}", f"MRBridgeIntegration.legacyComponents/{label}")

    # Hierarchy checks
    assert_true(t_target["id"] in t_play_space["children"], "MRBridgeTarget is not parented under MixedRealityPlayspace")
    for t in (t_client, t_status, t_logger, t_integ):
        assert_true(t["id"] in scene_roots, f"{go_by_id[t['go_id']]['name']} transform is not in SceneRoots")

    print("[PASS] Scene bridge wiring check passed.")
    print(f"       scene: {scene_path}")
    print(f"       bridge client go id: {go_client['id']}, mono id: {m_client['id']}")


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print(f"[ERROR] {exc}")
        sys.exit(1)

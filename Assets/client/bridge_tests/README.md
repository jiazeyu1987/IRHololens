# Bridge Auto Tests

## Files
- `scene_bridge_check.py`: static checker for `Scenes/TrackingSample.unity` MRBridge wiring.
- `mock_mrregister_server.py`: mock MRRegister TCP JSON server (`18944`) for protocol smoke test.
- `run_bridge_auto_tests.ps1`: one-command launcher (static + smoke).

## 1) Fast sanity check (without Unity Play mode)
From `Assets` directory:

```powershell
powershell -ExecutionPolicy Bypass -File client\bridge_tests\run_bridge_auto_tests.ps1 -AllowNoClient -DurationSec 3
```

Expected:
- static wiring check should pass;
- smoke test may show zero messages, but still passes because `-AllowNoClient` is set.

## 2) Full end-to-end check (recommended)
1. Open Unity scene `Scenes/TrackingSample.unity`.
2. Ensure `MRBridgeClient` is active and `Auto Connect = true`.
3. Enter Play mode.
4. In another terminal (still in `Assets`), run:

```powershell
powershell -ExecutionPolicy Bypass -File client\bridge_tests\run_bridge_auto_tests.ps1 -DurationSec 10
```

Expected pass signals:
- `scene_bridge_check.py` prints `[PASS]`.
- mock server summary shows:
  - `connections > 0`
  - `devicepose > 0`
  - `heartbeat > 0`
- final line prints `[PASS] bridge smoke test passed.`

`command` can be `0` in some flows; script reports warning only (not fail).

## 3) Individual commands (optional)
```powershell
python client\bridge_tests\scene_bridge_check.py --scene Scenes\TrackingSample.unity --assets-root .
python client\bridge_tests\mock_mrregister_server.py --host 127.0.0.1 --port 18944 --duration 10
```

## 4) Generate test report (json + md)
```powershell
python client\bridge_tests\run_bridge_with_report.py --allow-no-client --duration-sec 3
```

For strict end-to-end report (Unity Play mode required):
```powershell
python client\bridge_tests\run_bridge_with_report.py --duration-sec 10
```

Reports are written to:
- `client\bridge_tests\reports\bridge_test_report_YYYYMMDD_HHMMSS.json`
- `client\bridge_tests\reports\bridge_test_report_YYYYMMDD_HHMMSS.md`

## Troubleshooting
- `[FAIL] no Unity client connected within timeout`
  - Unity is not in Play mode, or bridge host/port mismatch.
- `[FAIL] no DevicePose received from Unity`
  - `MRRegisterBridgeClient.devicePoseTransform` is not assigned.
- Port bind error on `18944`
  - another process is using the port; stop it or change `-Port` in launcher.

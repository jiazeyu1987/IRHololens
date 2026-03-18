# MRRegister桥接接入说明（Unity侧）

## 1. 新增脚本位置
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRMiniJson.cs`
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRRegisterBridgeClient.cs`
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRBridgePoseDriver.cs`
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRBridgeDemoControls.cs`
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRBridgeRuntimeStatus.cs`
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRBridgeIntegrationController.cs`
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRBridgeRuntimeLogger.cs`

## 2. 最小联调搭建
1. 在场景中创建 `MRBridgeClient` 对象，挂 `MRRegisterBridgeClient`。
2. 配置连接：
   - `host`: Slicer 所在机器 IP
   - `port`: `18944`（MRRegister 默认监听端口）
3. 指定 `devicePoseTransform`（通常是 XR Camera 或追踪根节点）。
4. 再创建对象挂 `MRBridgePoseDriver`，并绑定：
   - `bridgeClient`: 上一步 `MRRegisterBridgeClient`
   - `targetTransform`: 需要被 `TransformFrame` 驱动的目标
5. 可选挂 `MRBridgeRuntimeStatus` 用于屏幕显示状态。
6. 可选挂 `MRBridgeRuntimeLogger` 用于导出 JSONL/CSV 运行日志。

## 3. 与现有旧链路并存（9000/9100/9200）
1. 在场景中创建 `MRBridgeIntegration` 对象并挂 `MRBridgeIntegrationController`。
2. `legacyComponents` 填入旧链路组件（如 `ModelReceiverServer`、`VideoReceiver` 等）。
3. `mode` 推荐：
   - `Auto`: bridge 连上时自动禁用 legacy；断开后恢复。
   - `ForceBridge`: 始终桥接模式（可自动尝试连接）。
   - `ForceLegacy`: 始终旧链路模式。

## 4. 日志导出
- `MRBridgeRuntimeLogger` 支持：
  - 运行时事件缓存
  - 导出 `JSONL + CSV`
- 可调用 `ExportToPersistentDataPath(out jsonl, out csv)`，或在组件右键 ContextMenu 导出。

## 5. 坐标与单位说明
- `MRRegister` 的 `TransformFrame` 平移默认单位为毫米（mm）。
- `MRBridgePoseDriver` 默认执行 `mm -> m`（`scaleMillimeterToMeter = true`）。
- 若方向不一致，可通过 `axisSign` 做轴向翻转调试。


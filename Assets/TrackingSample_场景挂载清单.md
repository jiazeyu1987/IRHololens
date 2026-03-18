# TrackingSample.unity 场景具体挂载清单

> 目标：在不破坏现有 IR 业务链路前提下，接入 MRRegister 桥接链路（Slicer <-> Unity）。

## 1. 场景现状（已存在对象）
- `Server`：已挂 `ModelReceiverServer`、`VoiceCommandRelay`、`StartupSpeech`
- `TrackingController`：已挂 `IRToolTracking`
- `V2`：已挂 `IRToolController`
- `Plane`：已挂 `IRTrackingUIManager`
- `VideoPanel`：已挂 `VideoReceiver`
- `Main Camera`：MRTK/OpenXR 摄像机对象

## 2. 需要新建的对象与组件

## 2.1 `MRBridgeClient`（新建空对象）
挂载组件：`MRRegisterBridgeClient`

推荐参数：
- `host`：`<Slicer主机IP>`
- `port`：`18944`
- `autoConnect`：`true`
- `reconnectIntervalSeconds`：`2`
- `connectTimeoutSeconds`：`3`
- `autoRequestStartStreamAfterConnect`：`true`
- `startStreamDelaySeconds`：`0.2`
- `autoSendDevicePose`：`true`
- `devicePoseTransform`：拖 `Main Camera`
- `devicePoseHz`：`20`
- `devicePoseCoordFrom`：`HMD_WORLD`
- `devicePoseCoordTo`：`MAIN_WORLD`
- `trackingState`：`Tracked`
- `convertPositionMetersToMillimeters`：`true`
- `autoHeartbeat`：`true`
- `heartbeatIntervalSeconds`：`1`

## 2.2 `MRBridgeTarget`（新建空对象，建议放到 `MixedRealityPlayspace` 下）
用途：承接来自 Slicer 的 `TransformFrame`，先不要直接覆盖现有业务对象。

Transform 初始化建议：
- Position: `(0,0,0)`
- Rotation: `(0,0,0)`
- Scale: `(1,1,1)`

## 2.3 `MRBridgePoseDriver`（可挂在 `MRBridgeTarget` 同对象）
挂载组件：`MRBridgePoseDriver`

字段绑定：
- `bridgeClient`：拖 `MRBridgeClient` 对象上的 `MRRegisterBridgeClient`
- `targetTransform`：拖 `MRBridgeTarget` 的 Transform

推荐参数：
- `applyOnTransformFrame`：`true`
- `scaleMillimeterToMeter`：`true`
- `axisSign`：`(1,1,1)`（若方向不对再改）
- `applyRotation`：`true`
- `applyPosition`：`true`
- `positionLerpFactor`：`1`
- `rotationSlerpFactor`：`1`
- `freezeWhenSystemPaused`：`true`
- `staleFrameTimeoutSeconds`：`1`

## 2.4 `MRBridgeStatus`（新建空对象）
挂载组件：`MRBridgeRuntimeStatus`

字段绑定：
- `bridgeClient`：拖 `MRBridgeClient` 的 `MRRegisterBridgeClient`

推荐参数：
- `showOverlay`：`true`
- `offset`：`(12,12)`
- `fontSize`：`14`

## 2.5 `MRBridgeLogger`（新建空对象）
挂载组件：`MRBridgeRuntimeLogger`

字段绑定：
- `bridgeClient`：拖 `MRBridgeClient` 的 `MRRegisterBridgeClient`

推荐参数：
- `captureRawMessages`：`false`
- `capturePeriodicClientStats`：`true`
- `clientStatsIntervalSeconds`：`1`
- `maxEntries`：`50000`

## 2.6 `MRBridgeIntegration`（新建空对象）
挂载组件：`MRBridgeIntegrationController`

字段绑定：
- `bridgeClient`：拖 `MRBridgeClient` 的 `MRRegisterBridgeClient`
- `legacyComponents`（建议先放这些）：
  - `Server` 上的 `ModelReceiverServer`
  - `Server` 上的 `VoiceCommandRelay`
  - `VideoPanel` 上的 `VideoReceiver`
  - （可选）`Server` 上的 `StartupSpeech`

推荐参数：
- `mode`：`Auto`
- `autoConnectWhenForceBridge`：`true`
- `disableLegacyWhenBridgeActive`：`true`
- `restoreOriginalStateWhenLegacyActive`：`true`
- `verboseLog`：`true`

说明：
- `Auto` 模式：Bridge 连上时自动禁用上面的 legacy 组件，断开后恢复。
- 如需完全桥接联调：改成 `ForceBridge`。
- 如需回到旧链路：改成 `ForceLegacy`。

## 3. 可选对象（调试按钮）
新建 `MRBridgeDemo` 对象并挂 `MRBridgeDemoControls`：
- `bridgeClient`：拖 `MRBridgeClient`
- 用于手动触发 `Connect/StartStream/Pause/Resume` 等。

## 4. 联调顺序（建议）
1. 先启动 Slicer 的 MRRegister 通信监听（默认 `18944`）。
2. 进入 Unity Play，观察 `MRBridgeRuntimeStatus`：
   - `Connected: true`
   - `State` 有效（如 `RUNNING/IDLE`）
3. 确认 `MRBridgeTarget` 的位姿随 `TransformFrame` 变化。
4. 需要导出日志时，在 `MRBridgeRuntimeLogger` 组件右键：
   - `Export Runtime Logs To PersistentDataPath`

## 5. 当前脚本路径
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRRegisterBridgeClient.cs`
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRBridgePoseDriver.cs`
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRBridgeRuntimeStatus.cs`
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRBridgeRuntimeLogger.cs`
- `Assets/HoloLensIRTracking/Scripts/MRRegisterBridge/MRBridgeIntegrationController.cs`


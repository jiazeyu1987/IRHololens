# Unity侧缺失功能清单（仅Unity范围）

## 1. 范围与判定依据
- 仅评估 Unity 侧功能缺口，不再纳入 3D Slicer 侧功能（Slicer 由 `MRRegister.py` 负责）。
- 对照依据：
  - `D:\ProjectPackage\BrainSlicer\Latest\GLPyModule\JExtension\MRRegister\MRRegister.py`
  - `D:\ProjectPackage\BrainSlicer\Latest\GLPyModule\JExtension\MRRegister\UnityClient\README.md`
  - `D:\ProjectPackage\BrainSlicer\Latest\GLPyModule\JExtension\MRRegister\UnityClient\Assets\Scripts\MRRegisterBridge\*`
- 当前Unity项目：`D:\ProjectPackage\HoloLens2-IRTracking\Assets`

## 2. 当前Unity已具备（与本次结论相关）
- 已有本项目自定义通信链路：文件/控制/心跳端口 `9000/9100/9200`，以及视频端口 `9300`。
- 已有工具追踪、模型加载、配准、探针偏移控制等业务逻辑。
- 结论重点：上述能力并不等价于 `MRRegister` 的 Unity 通信协议能力。

## 3. Unity侧缺失功能（必须补齐，P0）

| 编号 | 缺失功能 | 说明 | 当前状态 |
|---|---|---|---|
| U-01 | **MRRegister JSON Bridge客户端** | `MRRegister` 要求 Slicer 监听、Unity 作为 TCP 客户端连接（默认 18944）。当前项目只有 Unity 作为服务端监听模式。 | 缺失 |
| U-02 | **DevicePose 上报协议** | Unity需周期发送 `DevicePose`（含 `matrix4x4`、时间戳、坐标标签等）给 Slicer。 | 缺失 |
| U-03 | **Heartbeat 协议** | Unity需发送 `Heartbeat`，并处理 Slicer 的心跳回包。 | 缺失 |
| U-04 | **TransformFrame 入站解析与应用** | Unity需接收 `TransformFrame`（4x4矩阵）并驱动目标 Transform（含 mm->m 处理）。 | 缺失 |
| U-05 | **SystemState / Ack 入站处理** | Unity需解析 `SystemState` 和 `Ack`，用于暂停态、状态反馈和命令确认。 | 缺失 |
| U-06 | **远程流控命令通道** | Unity侧需支持向 Slicer 发送 `Command`：`start_stream/stop_stream/pause/resume`。 | 缺失 |
| U-07 | **断线重连与队列保护** | 参考实现包含自动重连、接收队列上限、错误状态缓存。当前项目没有 MRRegister 这套连接管理。 | 缺失 |
| U-08 | **协议并存/切换策略** | 需要明确与现有 `9000/9100/9200` 自定义协议并存，或提供模式切换（“MRRegister桥接模式”）。 | 缺失 |

## 4. Unity侧缺失功能（建议补齐，P1）

| 编号 | 缺失功能 | 说明 | 当前状态 |
|---|---|---|---|
| U-09 | **丢跟踪保护阈值对齐** | 现有 `IRToolController` 默认是丢失后约 3 秒隐藏；与“>800ms触发暂停、300ms内反应”的系统口径不一致。建议增加更严格的暂停状态机。 | 不满足 |
| U-10 | **Unity侧实时指标面板** | 建议显示连接状态、有效频率、P95时延、watchdog反应时间，便于联调和现场验收。 | 缺失 |
| U-11 | **统一结构化日志导出（Unity侧）** | 建议补 JSONL/CSV 导出接口，便于和 Slicer 端日志对账。 | 缺失 |
| U-12 | **矩阵应用防抖与轴向适配参数** | 参考实现含 axisSign、位置/旋转平滑、暂停冻结、陈旧帧保护。当前项目未提供这套面向桥接的通用参数。 | 缺失 |

## 5. 可直接复用的现成参考（建议）
- 可直接参考或迁移以下脚本到当前Unity项目：
  - `...\\UnityClient\\Assets\\Scripts\\MRRegisterBridge\\MRMiniJson.cs`
  - `...\\UnityClient\\Assets\\Scripts\\MRRegisterBridge\\MRRegisterBridgeClient.cs`
  - `...\\UnityClient\\Assets\\Scripts\\MRRegisterBridge\\MRBridgePoseDriver.cs`
  - `...\\UnityClient\\Assets\\Scripts\\MRRegisterBridge\\MRBridgeDemoControls.cs`
  - `...\\UnityClient\\Assets\\Scripts\\MRRegisterBridge\\MRBridgeRuntimeStatus.cs`

## 6. 最小可联调补齐顺序
1. U-01 + U-02 + U-04：先打通“连上Slicer + 收发位姿”主链路。
2. U-03 + U-05 + U-06：补齐心跳、系统状态、命令闭环。
3. U-07 + U-08：做工程化稳定运行（重连、模式切换）。
4. U-09 ~ U-12：对齐验收和现场可观测性。


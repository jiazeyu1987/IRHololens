# MRRegister Unity桥接开发计划

## 1. 目标
- 在当前 Unity 项目中补齐与 `MRRegister.py` 对接所需的 Unity 侧能力。
- 不改动 Slicer 插件逻辑，只实现/接入 Unity 端桥接功能。

## 2. 范围

### 2.1 本次开发范围（实施）
1. MRRegister TCP JSON Bridge 客户端（Unity 作为客户端连接 Slicer 18944）。
2. 协议收发：
   - 出站：`DevicePose` / `Heartbeat` / `Command(start_stream/stop_stream/pause/resume)`。
   - 入站：`TransformFrame` / `SystemState` / `Ack` / `Heartbeat`。
3. 入站位姿应用驱动（4x4矩阵应用到 Unity Transform，支持 mm->m）。
4. 运行时状态面板（连接状态、有效频率、P95 时延、watchdog 反应时间等）。
5. 模式切换控制器：支持“MRRegister桥接模式”与现有服务并存管理。
6. Unity 侧结构化日志导出（JSONL + CSV）。

### 2.2 本次不改动范围（排除）
- 3D Slicer 侧配准算法、坐标链配置、验收评估逻辑（由 `MRRegister.py` 负责）。
- 现有 IR 工具追踪业务逻辑（除模式切换启停外不改核心算法）。

## 3. 分阶段计划

### 阶段A：桥接主链路打通（P0）
- 任务A1：引入桥接核心脚本（JSON、客户端、Pose驱动、Demo控制、状态面板）。
- 任务A2：完成与 Slicer 端消息协议字段对齐。
- 验收A：
  - Unity 能成功连接 `host:18944`。
  - 能发送 `DevicePose/Heartbeat`。
  - 能接收并应用 `TransformFrame` 到目标 Transform。

### 阶段B：工程化接入（P0）
- 任务B1：实现桥接模式总控（切换时可禁用现有 9000/9100/9200 服务组件，避免端口/语义冲突）。
- 任务B2：提供常见场景下的组件启停策略（Auto / ForceBridge / ForceLegacy）。
- 验收B：
  - 切换到 Bridge 模式时，指定 Legacy 组件自动关闭。
  - 回到 Legacy 模式时，组件可恢复。

### 阶段C：可观测性与导出（P1）
- 任务C1：补 Unity 侧运行日志采集（Rx/Tx、SystemState、TransformFrame关键指标）。
- 任务C2：实现 JSONL+CSV 导出。
- 验收C：
  - 可导出两种格式；
  - 文件包含时间戳、事件类型、关键 payload 字段。

## 4. 交付物
1. `HoloLensIRTracking/Scripts/MRRegisterBridge/` 下桥接脚本。
2. `HoloLensIRTracking/Scripts/MRRegisterBridge/MRBridgeIntegrationController.cs`（模式切换）。
3. `HoloLensIRTracking/Scripts/MRRegisterBridge/MRBridgeRuntimeLogger.cs`（结构化导出）。
4. 本计划文档与简要接入说明。

## 5. 风险与缓解
- 风险：坐标轴方向/单位差异导致位姿方向不一致。
  - 缓解：通过 `axisSign` 和 `mm->m` 开关快速校准。
- 风险：与现有控制端口逻辑并存时行为冲突。
  - 缓解：统一由 IntegrationController 管理启停策略。
- 风险：网络抖动导致瞬断。
  - 缓解：启用自动重连、接收队列限流和错误状态缓存。

## 6. 实施顺序（本次）
1. 先完成 阶段A。
2. 紧接完成 阶段B。
3. 最后完成 阶段C 并输出接入说明。

## 7. 本次执行状态
- 已完成：阶段A（桥接主链路脚本接入）
- 已完成：阶段B（桥接/旧链路模式切换控制器）
- 已完成：阶段C（Unity侧结构化日志采集与 JSONL+CSV 导出）
- 已产出：`MRRegister桥接接入说明.md`（场景挂载与联调步骤）

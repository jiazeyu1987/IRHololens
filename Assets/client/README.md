# HoloLens 2 模型发送器

用于将 OBJ 模型和标记点数据文件发送到 HoloLens 2 IR 追踪系统的 Python GUI 客户端。

## 功能特性

- 📁 批量选择文件夹中的 OBJ/TXT/CSV/JSON 文件
- 📤 一键发送所有文件到 HoloLens 设备
- 📊 实时显示发送进度和日志
- 🧭 控制端支持世界/局部坐标移动与步长预设（1/5/10mm）
- 📏 配准质量显示 RMS / Max / 每点残差
- 🔧 支持步骤14 ICP精配准控制命令（`icp_refine/get_icp_quality`）
- ⚡ 支持步骤18 TMS阈值触发控制命令（`tms_treat/get_tms_state`）
- 💾 运行状态保存/恢复（控制点、探针偏移、模型可视参数）
- 🧠 头带参考绑定与头动跟踪控制（步骤15/16）
- 📄 探针三套坐标（raw/offset/display）可导出 CSV
- 🔌 可配置 IP 地址和端口
- 📈 显示文件列表和大小信息

## 系统要求

- Python 3.7 或更高版本
- Windows / macOS / Linux
- tkinter（Python 标准库，通常已包含）

在某些 Linux 发行版上可能需要单独安装 tkinter：
```bash
sudo apt-get install python3-tk
```

## 使用方法

### 1. 运行程序

**统一入口（推荐）**
```bash
python model_sender.py
```

`hololens_obj_sender_gui.py` 现已作为兼容启动器，内部会自动转到 `model_sender.py`，建议后续统一使用 `model_sender.py`。

**Windows (推荐)**
```bash
双击运行: 启动发送器.bat
```

### 2. 配置 HoloLens IP 地址

- 在"IP 地址"输入框中输入 HoloLens 设备的 IP 地址
- 默认端口为 9000（通常无需修改）
- **文件延迟**：设置文件发送间隔（默认2秒，给HoloLens处理时间）

### 3. 测试连接（推荐）

- 点击 **"测试连接"** 按钮验证 HoloLens 是否在线
- 连接成功后会提示"可以开始发送文件了"

### 4. 选择模型文件夹

- 点击"浏览..."按钮选择包含 OBJ/TXT/CSV/JSON 文件的文件夹
- 点击"刷新文件列表"扫描文件夹

### 5. 检查文件内容（可选）

- 点击 **"📋 检查文件"** 按钮查看文件详细信息
- OBJ 文件：显示顶点数、面数、材质等
- TXT 文件：显示行数和内容预览
- 帮助诊断文件格式问题

### 6. 发送文件

- 确认文件列表后，点击"发送全部文件"
- 程序会自动重试失败的连接（最多3次）
- 等待发送完成，查看日志和进度条

### 7. 查看诊断信息（如果看不到模型）

- 点击 **"💡 模型加载诊断"** 按钮
- 查看详细的排查步骤和解决方案

## 支持的文件类型

| 文件类型 | 用途 |
|---------|------|
| `.obj` | 3D 模型文件（如：skin.obj, mark.obj, drill.obj） |
| `.txt` | 名称列表文件（如：name.txt，用于重命名模型子对象） |
| `.csv` | Mark 点坐标文件（如：F3/左眼/右眼/鼻尖/嘴角） |
| `.json` | Mark 点坐标文件（支持数组或对象结构） |

## 网络协议

**目标端口**: 9000

**数据格式**:
```
[8字节 - 文件大小][2字节 - 文件名长度][文件名 UTF-8][文件数据]
```

- 文件大小：Big-endian 64位整数
- 文件名长度：Big-endian 16位整数
- 文件名：UTF-8 编码字符串
- 文件数据：原始字节流

## HoloLens 端配置

确保 HoloLens 应用中的 `ModelReceiverServer` 正在运行：
- 端口 9000：文件接收服务
- 端口 9100：控制命令服务
- 端口 9200：心跳服务
- 控制协议版本日志：`Control API v2`（Unity Console 启动时可见）

## 联调建议流程（避免跑错入口）

1. 启动 Unity 场景并确认 Console 出现：
   - `Control listener thread started on port 9100`
   - `Control API v2`
2. 在 PC 端运行：
   - `python model_sender.py`
3. 在“设备与连接”点击“连接控制端”，确认状态为“已连接”。
4. 先在“控制与配准”页点击“读取所需点数/读取模型列表”确认控制链路可用。
5. 再去“模型上传”页发送 OBJ/TXT。

说明：控制命令是异步 action 模型，客户端日志里“已发送”仅表示入队成功，最终结果以后续 `done/failed` 状态为准。
控制回包统一字段：`action_id`、`status`、`error_code`、`server_ms`。

## 回归测试脚本

提供最小联调脚本：
```bash
python smoke_test_control.py
```

默认连 `127.0.0.1:9100`，会依次测试 capabilities/health/points/models/move/probe_state 等控制命令。
若服务端支持，还会自动测试 `bind_head_reference/start_head_tracking/stop_head_tracking/get_head_tracking_state`。

步骤14/18（ICP/TMS）命令联调（建议配合 Mock）：
```bash
python smoke_test_control.py --ip 192.168.1.10 --port 9100 --run-icp-tms --enable-mock
```
可选参数：
- `--icp-iterations 20`
- `--icp-max-corr-mm 20`
- `--target-name F3`
- `--position-threshold-mm 5`
- `--angle-threshold-deg 10`

指定头带工具 ID 的示例：
```bash
python smoke_test_control.py --ip 192.168.1.10 --port 9100 --head-tool-id HeadBand_01
```

文件上传链路（9000端口）最小测试：
```bash
python smoke_test_upload.py
```
该脚本会发送 `name.txt`、最小 `skin.obj`、`mark_points.csv`、`mark_points.json`，用于覆盖步骤11的“模型+点数据”链路。
指定目标地址示例：
```bash
python smoke_test_upload.py --ip 192.168.1.10 --port 9000
```

## 获取 HoloLens IP 地址

1. 查看 HoloLens 应用中的 IP 显示（IPMessage GameObject）
2. 或通过 Windows 设备门户查看
3. 确保电脑和 HoloLens 在同一网络

## 故障排查

### 无法连接到 HoloLens

- 确认 IP 地址正确
- 确认 HoloLens 应用已启动
- 确认防火墙未阻止连接
- 尝试 ping HoloLens IP 地址

### 文件发送失败

- 检查文件名是否包含特殊字符
- 确认文件大小不超过系统限制
- 查看日志获取详细错误信息

### 文件未在 HoloLens 显示

**首先检查是否听到语音提示 "模型接收完成"：**

❌ **没听到语音 → 模型未加载**
- 使用 "📋 检查文件" 按钮验证文件格式
- 确认 OBJ 文件包含顶点(v)和面(f)数据
- 检查文件编码是否为 UTF-8

✅ **听到语音但看不到模型 → 模型已加载**

可能原因：
1. **模型在视野外**
   - 转身查看身后
   - 上下左右移动头部
   - 走动几步改变视角

2. **模型太小或太大**
   - 模型缩放为 0.001 倍
   - 尝试靠近或远离查看

3. **模型被遮挡**
   - 检查是否有其他物体遮挡
   - 使用语音命令切换透明度

**快速测试方法：**
- 说 "皮肤" - 切换皮肤层透明度
- 说 "血肿" - 切换血肿层透明度
- 说 "通道" - 切换通道层透明度
- 如果透明度有变化，说明模型已加载

**查看详细诊断：**
- 点击 "💡 模型加载诊断" 按钮
- 查看完整的排查指南

## 示例工作流程

```
1. 准备模型文件
   └── models/
       ├── skin.obj       (皮肤模型)
       ├── mark.obj       (标记点模型)
       └── name.txt       (名称列表)

2. 启动 HoloLens 应用
   └── 查看 IP 地址显示

3. 运行 model_sender.py（统一入口）
   └── 输入 HoloLens IP
   └── 选择 models/ 文件夹
   └── 点击"发送全部文件"

4. HoloLens 接收并显示模型
   └── 听到"模型接收完成"语音提示
   └── 模型出现在视野中
```

## 技术细节

### 线程安全

文件发送在独立线程中执行，避免阻塞 GUI。

### 超时处理

每个文件连接超时为 30 秒。

### 文件编码

文件名使用 UTF-8 编码，支持中英文文件名。

## 许可证

与主项目保持一致。

## 作者

HoloLens 2 IR 追踪系统开发团队

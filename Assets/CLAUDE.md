# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

This is a Unity project for **infrared retro-reflector tracking on HoloLens 2**. It uses the HoloLens 2 AHAT (Advanced Human Awareness Time-of-Flight) sensor to track passive IR sphere marker arrays, primarily for surgical tool tracking applications.

**Technology Stack:**
- Unity 2022.3.44f1
- Microsoft Mixed Reality Toolkit (MRTK) 2.8.2
- OpenXR for XR management
- UWP (Universal Windows Platform) targeting ARM64
- Native C++/WinRT DLL (`HL2IRToolTracking.dll`) for sensor integration

## Build and Deployment

### Unity Build Settings
- **Target Platform**: UWP (Universal Windows Platform)
- **Architecture**: ARM64 (HoloLens 2 device)
- **Scripting Backend**: IL2CPP
- **XR Plugin**: OpenXR with Microsoft Mixed Reality OpenXR extension

### Building the Project
1. Open `Assets/Scenes/TrackingSample.unity` in Unity
2. File → Build Settings → Select "Universal Windows Platform"
3. Set Target Device to "HoloLens 2"
4. Build to generate UWP solution (typically in `App/` or build artifacts folders)

### Deployment
- Deploy the built UWP package to HoloLens 2 via Device Portal or Visual Studio
- Requires Release configuration for optimal performance on device
- The app requires Research Mode capability for AHAT sensor access

## Architecture

### Core Tracking Flow

```
IRToolTracking (Manager)
    ↓
HL2IRToolTracking.dll (Native Library)
    ↓
AHAT Sensor (HoloLens 2 Hardware)
    ↓
IRToolController[] (Individual Tool Controllers)
    ↓
Unity GameObject Transform Updates
```

### Key Components

**IRToolTracking** (`Assets/HoloLensIRTracking/Scripts/IRToolTrack/IRToolTracking.cs`)
- Central tracking manager and orchestrator
- Initializes native `HL2IRTracking` library
- Manages spatial coordinate system alignment with Unity world space
- Registers tool definitions from `IRToolController` components
- Retrieves pose data from native layer and distributes to controllers
- Uses a 1.5 second delayed start to ensure spatial coordinate system initialization

**IRToolController** (`Assets/HoloLensIRTracking/Scripts/IRToolTrack/IRToolController.cs`)
- Represents a single tracked tool with IR sphere markers
- Configurable sphere positions (local coordinates relative to tool origin)
- Applies low-pass filtering for position (default 0.6) and rotation (default 0.3) to reduce jitter
- Implements stable tracking state filter (0.5s hysteresis) to prevent rapid visibility toggling
- Supports automatic tool hiding until detection or when tracking is lost
- Exposes `isTracking` (raw) and `StableTracking` (filtered) properties

**HL2IRToolTracking.dll** (`Assets/HoloLensIRTracking/Plugins/WSA/ARM64/`)
- Native C++/WinRT component that interfaces with HoloLens 2 sensors
- Implements sphere marker detection and 6DOF pose estimation
- Provides WinRT metadata for C# interop
- Must be compiled for ARM64 architecture

### Supporting Systems

**VideoReceiver** (`Assets/HoloLensIRTracking/Scripts/IRToolTrack/VideoReceiver.cs`)
- Receives JPEG video frames over TCP on port 9300
- Protocol: 8-byte big-endian length prefix + JPEG data
- Decodes images on main thread and renders to `VideoPanel` RawImage
- Uses threading with `UnityMainThreadDispatcher` for UI updates

**VoiceCommandRelay** (`Assets/HoloLensIRTracking/Scripts/IRToolTrack/VoiceCommandRelay.cs`)
- MRTK speech handler implementing `IMixedRealitySpeechHandler`
- Chinese voice commands: "添加" (add), "删除" (remove), "配准" (register), "皮肤/血肿/通道" (toggle layers), "关闭" (quit)
- Delegates to `ModelReceiverServer` for model manipulation

**ModelReceiverServer**
- Loads and manages 3D models (OBJ format)
- Handles point collection for registration workflows
- Controls model opacity for layer visibility (skin, hematoma, channel)
- Integrates with Kabsch algorithm for point cloud registration

**KabschSolver** (`Assets/HoloLensIRTracking/Scripts/IRToolTrack/KabschSolver.cs`)
- Implements Kabsch algorithm for optimal point cloud alignment
- Used for registration between tracked tool points and model points

**UnityMainThreadDispatcher** (`Assets/HoloLensIRTracking/Scripts/IRToolTrack/UnityMainThreadDispatcher.cs`)
- Singleton for executing actions on Unity main thread from background threads
- Required for UI operations from network/video threads

## Platform-Specific Code

The codebase uses conditional compilation extensively:

```csharp
#if ENABLE_WINMD_SUPPORT
    // Windows Runtime / UWP-specific code
    // Native DLL interop, WinRT types, spatial coordinate systems
#else
    // Editor / fallback behavior
#endif
```

Key areas:
- `IRToolTracking.cs`: All native tracking calls are wrapped in `ENABLE_WINMD_SUPPORT`
- `IRToolController.cs`: Has `#if !UNITY_EDITOR` block for device-only visibility behavior

## Spatial Coordinate System

The project uses Unity's spatial coordinate system aligned with HoloLens world space:
- Coordinate system alignment happens in `IRToolTracking.SetReferenceWorldCoordinateSystem()`
- Uses `Microsoft.MixedReality.OpenXR` for spatial perception
- Tracking data from native DLL is automatically transformed to Unity world coordinates

## Scene Structure

**TrackingSample.unity** is the main scene containing:
- `IRToolTracking` - Central tracking manager
- `IRToolController` instances - Individual tracked tools (configure sphere positions in inspector)
- `VideoPanel` - RawImage for TCP video stream display
- `MixedRealityToolkit` - MRTK central configuration
- `MixedRealityPlayspace` - XR transform origin

### Tool GameObject Hierarchy
```
ToolGameObject (IRToolController)
├── Sphere1 (Transform - local position defines marker)
├── Sphere2 (Transform - local position defines marker)
├── Sphere3 (Transform - local position defines marker)
└── ...
```

## Tool Configuration

Tools are configured in Unity Editor:
1. Create GameObject with `IRToolController` component
2. Set `identifier` (unique string for this tool)
3. Add child GameObjects representing IR sphere positions
4. Assign spheres array in inspector (local positions define marker geometry)
5. Configure:
   - `sphere_radius`: Size of IR markers (default 7.3mm)
   - `max_occluded_spheres`: How many spheres can be occluded (0 = all must be visible)
   - `lowpass_factor_rotation/position`: Smoothing factors (0-1, lower = more smoothing)
   - `disableUntilDetection`: Hide tool until first detection
   - `disableWhenTrackingLost`: Hide tool after tracking is lost for `secondsLostUntilDisable`

## Chinese Language Support

The codebase includes Chinese language elements:
- Debug messages and comments in Chinese
- Voice commands in Chinese ("添加", "删除", "配准", etc.)
- UI labels may include Chinese text
- Mixed English/Chinese codebase - preserve both when editing

## Common Development Patterns

### Native DLL Interop Pattern
The native `HL2IRToolTracking.dll` is only available on UWP builds. Use this pattern for all native calls:
```csharp
#if ENABLE_WINMD_SUPPORT
    // Native library calls, WinRT types, spatial operations
    using HL2IRToolTracking;
    using Windows.Perception.Spatial;
#else
    // Editor fallback or stub implementation
#endif
```

### Spatial System Initialization Pattern
The HoloLens spatial coordinate system requires time to initialize. Always use a coroutine delay:
```csharp
private IEnumerator DelayedStartTracking()
{
    yield return new WaitForSeconds(1.5f); // 给空间系统初始化时间
    // Now safe to access spatial coordinate systems
}
```

### Adding New Voice Commands
1. Add command to MRTK Input System profile
2. Add case in `VoiceCommandRelay.OnSpeechKeywordRecognized()`
3. Implement handler method (often delegates to `ModelReceiverServer`)

### Debugging Tracking Issues
- Enable Unity console and check for `[Tool Init]` messages showing sphere positions
- Verify `ENABLE_WINMD_SUPPORT` is defined (UWP build)
- Check spatial coordinate system initialization (1.5s delay in `IRToolTracking.Start()`)
- Monitor `isTracking` vs `StableTracking` properties for state filtering

### Thread Safety
- Network operations use background threads
- Always use `UnityMainThreadDispatcher.Instance().Enqueue()` for Unity API calls from threads
- Example: `VideoReceiver.HandleVideoClient()` image decoding pattern

### Debug Log Emoji Convention
The codebase uses emoji prefixes for debug logs:
- `⏳` - Waiting/initialization
- `▶️` - Starting operations
- `❌` - Errors
- `[Tool Init]` - Tool initialization messages

### TCP Video Streaming Protocol
When working with video streaming (port 9300):
1. Read 8-byte big-endian length prefix
2. Read JPEG data (convert from little-endian if needed)
3. Decode on main thread using `UnityMainThreadDispatcher`
4. Render to `VideoPanel` RawImage component

## Project Structure

**Key Directories:**
```
Assets/
├── HoloLensIRTracking/
│   └── Scripts/IRToolTrack/    # Main tracking and UI scripts
│   └── Plugins/WSA/ARM64/      # Native DLL (HL2IRToolTracking.dll)
├── Scenes/
│   └── TrackingSample.unity    # Main scene
├── OBJImport/                   # Dummiesman OBJ loader library
└── client/                      # Python file sender client
```

## Development Workflow

**Testing in Unity Editor:**
- Tracking features require `ENABLE_WINMD_SUPPORT` (UWP build only)
- Network services (VideoReceiver, ModelReceiverServer) work in Editor
- Use Python client (`client/model_sender.py`) to send models during development

**Building for HoloLens 2:**
1. Ensure HoloLens 2 has Research Mode enabled
2. Build Settings → Universal Windows Platform → ARM64
3. Build to generate UWP solution
4. Open in Visual Studio, deploy in Release configuration

**Common Tasks:**

*Configure a new tracked tool:*
1. Create empty GameObject under MixedRealityPlayspace
2. Add `IRToolController` component
3. Set unique `identifier`
4. Add child GameObjects for each IR sphere marker
5. Set sphere local positions to match physical tool geometry
6. Adjust `sphere_radius` (default 7.3mm) and `max_occluded_spheres`

*Add new voice command:*
1. Add keyword in MRTK Input System profile
2. Add case in `VoiceCommandRelay.OnSpeechKeywordRecognized()`
3. Implement handler (often delegates to `ModelReceiverServer`)

*Send models from PC:*
1. Run `python client/model_sender.py`
2. Enter HoloLens IP address (shown in-app)
3. Select folder containing .obj and .txt files
4. Click "发送全部文件"

## Network Services Summary

The application runs multiple TCP servers on HoloLens 2:

| Port | Service | Protocol |
|------|---------|----------|
| 9000 | ModelReceiverServer (file transfer) | 8-byte size + 2-byte name length + filename + data |
| 9100 | ModelReceiverServer (control commands) | JSON lines (Newtonsoft.Json) |
| 9200 | ModelReceiverServer (heartbeat) | JSON lines with model info |
| 9300 | VideoReceiver (video stream) | 8-byte size + JPEG data |

## Command Protocol (Port 9100)

JSON commands sent to control server:
```json
{"type": "add_point"}      // Add tracked point
{"type": "remove_point"}   // Remove last point
{"type": "register"}       // Perform Kabsch registration
{"type": "update_opacity", "model_name": "skin", "child_name": "皮肤", "opacity": 0.3}
{"type": "update_color", "model_name": "skin", "child_name": "血肿", "colorR": 0.6, "colorG": 0.0, "colorB": 0.0}
```

## Voice Commands

Voice commands are handled by `VoiceCommandRelay` using MRTK speech system:
- "添加" (Add) - Spawn green sphere at tracker position
- "删除" (Remove) - Remove last spawned sphere
- "配准" (Register) - Perform point cloud registration
- "皮肤" (Skin) - Toggle skin layer opacity (1.0 → 0.3 → 0.0 → 1.0)
- "血肿" (Hematoma) - Toggle hematoma layer opacity
- "通道" (Channel) - Toggle channel layer opacity
- "关闭" (Close) - Quit application

## OBJ Model Loading

The project uses the Dummiesman OBJLoader library:
- Models are loaded from `Application.persistentDataPath`
- Loaded models are cached in `ModelReceiverServer.loadedModels` dictionary
- The "skin" model children are renamed using `name.txt` entries
- Models are auto-scaled (0.001x) and positioned 1.5m in front of camera

## Kabsch Registration

Registration workflow (`KabschSolver.cs`):
1. Collect 4+ points by clicking "添加" after positioning tool at mark positions
2. On "配准", computes optimal rigid transform using SVD
3. Applies transform to "mark" and "skin" model children
4. Aligns virtual models with physical tracker coordinates

**Note:** The SVD implementation in `KabschSolver` contains a placeholder - ensure a proper SVD library is integrated for production use.

## Python Client

A Python GUI client (`client/model_sender.py`) is available for:
- Bulk sending OBJ models and TXT files to HoloLens
- Testing connection and diagnosing model loading issues
- See `client/README.md` for usage instructions

## Additional Components

**IRTrackingUIManager** (`Assets/HoloLensIRTracking/Scripts/IRToolTrack/IRTrackingUIManager.cs`)
- Manages UI display including IP address, system status, and tracking info
- Auto-creates dark green background panel for better visibility
- Updates tracking statistics at configurable intervals (default 1s)
- Displays model loading status and tool tracking counts

**StartupSpeech** (`Assets/HoloLensIRTracking/Scripts/IRToolTrack/StartupSpeech.cs`)
- Handles initial speech synthesis on application start
- Uses Windows SpeechSynthesizer for Chinese voice feedback

## Source Attribution

This project is based on:
- [HoloLens2-ResearchMode-Unity](https://github.com/petergu684/HoloLens2-ResearchMode-Unity) by Wenhao Gu
- [HoloLens2-IRTracking](https://github.com/andreaskeller96/HoloLens2-IRTracking) by Andreas Keller

Third-party libraries:
- [OpenCV](https://github.com/opencv/opencv) - Computer vision
- [LibTIFF](https://gitlab.com/libtiff/libtiff) - TIFF image handling
- [Zlib](https://github.com/madler/zlib) - Compression

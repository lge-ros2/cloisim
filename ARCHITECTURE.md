# CLOiSim Architecture Reference

Single source of truth for AI coding assistants (Claude Code, Gemini CLI, GPT/Codex, etc.) working in this repo. When project documentation and checked-in code disagree, this file follows the code. Tool-specific files (`CLAUDE.md`, `GEMINI.md`, `GPT.md`) are thin wrappers that point here and add only tool-specific behavior.

## 1. What this project is

CLOiSim is a Unity-based multi-robot simulator. It reads SDF (Simulation Description Format) world and model files, dynamically builds a Unity scene from them, and exposes simulated sensor data and control endpoints over a NetMQ-based transport layer. An external ROS 2 bridge package (`cloisim_ros`) connects these endpoints to ROS topics.

## 2. Verified Unity version and package state

Source of truth: `ProjectSettings/ProjectVersion.txt` and `Packages/manifest.json` (re-verify these two files if this section looks stale — this project upgrades Unity versions frequently, see git log).

```
m_EditorVersion: 6000.7.1f1
```

This is a **Unity 6** project. Key packages from `Packages/manifest.json`:

| Package | Version |
|---------|---------|
| `com.unity.render-pipelines.universal` | 17.7.0 |
| `com.unity.inputsystem` | 6.7.0 (core package) |
| `com.unity.ai.navigation` | 2.0.17 |
| `com.unity.mathematics` | 1.4.0 |
| `com.unity.splines` | 2.9.2 |
| `com.unity.terrain-tools` | 5.3.4 |
| `com.unity.nuget.newtonsoft-json` | 3.2.2 |
| `com.lge-ros2.vhacd` | GitHub (lge-ros2/unity-vhacd, `#upm/v0.1.2`) — V-HACD 4.1 convex decomposition with a disk cache |
| `com.lge-ros2.sdformat` | GitHub (lge-ros2/sdformat-sharp, `#upm/16.1.0`) — external SDF parser package |
| `com.lge-ros2.physics-backend.physx5` | `upm/v0.4.0` (Unity 6000.7.1f1+, side channel v5). The package installs prebuilt Linux and Windows libraries. Restart Unity after initial installation or replacement. |

Third-party libraries in `Assets/Plugins/` (versioned in the directory name — check there directly, this drifts):

| Library | Purpose |
|---------|---------|
| AssimpNetter 6.0.5 | Mesh import (OBJ, DAE, STL) via native Assimp |
| NetMQ 4.0.4.3 + AsyncIO | ZeroMQ transport for sensor/control data |
| protobuf-net 3.2.56 | Protocol Buffers serialization for messages |
| WebSocketSharp 1.0.3-rc11 | WebSocket server for external simulation control |
| PhysX5Backend | Native PhysX 5 backend library, copied here by the `com.lge-ros2.physics-backend.physx5` installer (git-ignored, not versioned) |

## 3. Architectural layers

The simulator is organized into five cooperating layers, all rooted under `Assets/Scripts/`:

### Layer 1: Startup and orchestration — `Main.cs`

`Main` is the singleton `MonoBehaviour` (`[DefaultExecutionOrder(30)]`) that bootstraps everything:

**`Awake()` does:**
- Replaces legacy `StandaloneInputModule` with `InputSystemUIInputModule`
- Redirects `Console.Out`/`Console.Error` to Unity log via `DebugLogWriter`
- Reads resource paths from environment variables (`CLOISIM_FILES_PATH`, `CLOISIM_MODEL_PATH`, `CLOISIM_WORLD_PATH`) — platform path-separator delimited (`:` on Linux/macOS, `;` on Windows), multiple paths supported
- Loads Assimp native library dynamically (platform-conditional paths)
- Forces `AsyncIO.ForceDotNet.Force()` for NetMQ Windows compatibility
- Sets `Application.targetFrameRate = 60`, enables texture streaming (`512MB` budget), reduces shadow distances
- Configures per-layer camera culling distances (Default layer gets 50% of far clip)
- Reads `CLOISIM_QUALITY` env var (0-4, default 3 = "Very High")
- Locates scene root objects by name: `Core`, `Props`, `World`, `Lights`, `Roads`, `UI`
- Creates singletons: `BridgeManager`, `SimulationService`, `SimulationWorld`, `ObjectSpawning`, `ModelImporter`, `Segmentation.Manager`

**`Start()` does:**
- Hard-fails if `AsyncGPUReadback` is not supported
- Parses command-line args: `-world` / `-worldFile`, `-capture`
- Builds `SDF.Root`, populates resource paths, calls `UpdateResourceModelTable()`
- Launches `LoadWorld()` coroutine if a world file was specified

### Layer 2: SDF parsing and import pipeline — `Tools/SDF/`

This layer has three sub-stages:

1. **Parser** (`Tools/SDF/Parser/`, plus the external `com.lge-ros2.sdformat` package) — C# classes mirroring SDF XML elements: `Root`, `World`, `Model`, `Link`, `Joint`, `Visual`, `Collision`, `Sensor`, `Plugin`, `Actor`, `Light`, `Material`, `Physics`, etc. `Root.cs` (via `RootLoader`) handles XML loading, `<include>` model resolution, and path-to-absolute conversion. Supports SDF versions 1.0–1.9. Model include resolution uses `_resourceModelTable` populated from `model.config` files across `CLOISIM_MODEL_PATH` directories. `<include merge="true">` flattens children into parent scope; non-merge adds `is_nested="true"` attribute.

2. **Importer** (`Tools/SDF/Import/`) — Partial class `Loader` with files per element type (`Import.World.cs`, `Import.Model.cs`, `Import.Link.cs`, `Import.Joint.cs`, `Import.Sensor.cs`, `Import.Plugin.cs`, etc.). Converts parsed SDF into Unity GameObjects/components. Sensor import is a type-switch dispatching to extension methods like `AddLidar()`, `AddCamera()`, `AddImu()`, etc. Plugin import uses `Type.GetType(pluginLibraryName)` + `AddComponent` — plugins are resolved by class name derived from the SDF `filename` attribute. **Deferred processing**: joints, grippers, and plugins are stored during model import but applied later (joints need both links to exist; plugins need full articulation hierarchy). Orchestration order in `Base.Start()`: ImportWorld → ImportModels → deferred joints → deferred grippers → ImportActors → SpecifyPose → deferred plugins.

3. **Implementer** (`Tools/SDF/Implement/`) — Static extension methods that create the actual Unity components. `Implement.Sensor`: `Add*()` methods create child GameObjects with `SensorDevices.*` components. `Implement.Joint`: `MakeJoint()` dispatches by `JointType` to `MakeRevoluteJoint()`, `MakePrismaticJoint()`, `MakeFixedJoint()`, `MakeBallJoint()`, `MakeContinuousJoint()`. `Implement.Geometry`: dispatches to `MeshLoader` (Assimp) for external meshes, `ProceduralMesh` for primitives. `Implement.Collision`: VHACD convex decomposition for dynamic, merged mesh colliders for static; prefers native primitive colliders when possible.
   If a filter's shared mesh is replaced or cleared while VHACD is running, the importer warns and skips the stale result for that filter. Other filters sharing the original mesh still receive their colliders.
   Collision cleanup skips objects destroyed during decomposition. Clearing the in-memory VHACD cache isolates pending jobs: they can finish for their original filters without reading or overwriting results from the next cache generation.

**Helper classes** (`Tools/SDF/Helper/`) — `Base`, `Model`, `Link`, `Visual`, `Collision`, `Actor` are MonoBehaviours attached to imported objects, holding SDF pose data and enabling reset. `Helper.Base` stores SDF `Pose`, `PoseRelativeTo`, manages `PoseControl` frame list, provides `ResetPose()`. `Helper.Model` stores `modelNameInPath`, `isStatic`, `isNested`; creates `ArticulationBody`/`Rigidbody` on root. `Helper.Link` stores joint metadata, axis limits, mimic constraints; manages self-collision ignoring.

**Utility** (`Tools/SDF/Util/`) — `SDF2Unity` provides coordinate system conversion, material creation, and mesh utilities. `Unity2SDF` provides the reverse for world saving.

### Layer 3: Simulation runtime — `Core/`

| File | Role |
|------|------|
| `SimulationWorld.cs` | `CLOiSimPlugin`-derived world clock + reset signal broadcaster. Registers a Clock TX and Control client channel |
| `PluginStartTracker.cs` | Collects all `CLOiSimPlugin` instances under a loaded root, monitors their `Started` events, emits progress, fires `AllStartedEvent` when all are ready |
| `ObjectSpawning.cs` | Runtime spawning of primitive props (box, cylinder, sphere) with physics. Supports Ctrl+click placement via Input System |
| `WorldNavMeshBuilder.cs` | NavMesh baking for actor AI navigation |
| `WorldSaver.cs` | Serializes current world state back to the original loaded SDF XML document |
| `SegmentationManager.cs` | Manages semantic segmentation tags (max 256 labels), attaches `Segmentation.Tag` components |
| `Modules/BridgeManager.cs` | Dynamic port allocator for device transport. Range: 49152–65535. Maintains a nested map: `ModelName → PluginType → PartsName → TopicName → Port`. Thread-safe |
| `Modules/SimulationService.cs` | WebSocket server (default port 8080, override via `CLOISIM_SERVICE_PORT`; 사용 중이면 다음 포트로 자동 전환, 최대 100회). Registers `/control` and `/markers` services |
| `Services/SimulationControlService.cs` | Handles JSON commands: `reset`, `device_list`, `port_list`, `fps`, `start_record`, `stop_record`, `teleport`, `get_model_info` |
| `Services/MarkerVisualizerService.cs` | Runtime marker creation (line, text, box, sphere) via WebSocket |
| `Modules/SphericalCoordinates.cs` | GPS coordinate frame for world positioning |
| `Modules/UltraFastWebMRecorder.cs` | Screen capture to WebM |

### Layer 4: Devices and plugins — `Devices/` + `CLOiSimPlugins/`

These are two distinct but tightly coupled subsystems:

**Devices** (`Devices/`) are sensor/actuator implementations as `Device`-derived MonoBehaviours. `Device` (base class in `Devices/Modules/Base/Device.cs`) provides:
- Update rate control, coroutine-based or thread-based TX/RX modes
- `DeviceMessageQueue` for thread-safe data passing
- Synthetic monotonic timestamps for jitter-free publishing
- Event-driven TX wake via `AutoResetEvent`
- Object pooling for `DeviceMessage` to reduce GC
- Diagnostic profiling (Hz measurement, bandwidth in editor)

Concrete devices: `Lidar` (+ `Lidar.Livox`, `Lidar.Visualize`), `Camera`, `DepthCamera`, `MultiCamera`, `SegmentationCamera`, `LogicalCamera`, `GPS`, `IMU`, `Sonar`, `Contact`, `Clock`, `JointCommand`, `JointState`, `MicomCommand`, `MicomSensor`.

Micom differential drives sample each attached wheel once before PID correction and reuse the front pair for odometry. The first sample after reset establishes the encoder baseline. Wheel PID gains come from the model's `wheel/PID` settings, not the PhysX substep frequency.

**Plugins** (`CLOiSimPlugins/`) are the transport/control bridge layer. `CLOiSimPlugin` (base in `CLOiSimPlugins/Modules/Base/CLOiSimPlugin.cs`) is an abstract `MonoBehaviour` that:
- Has a typed category via `ICLOiSimPlugin.Type` enum (NONE, WORLD, GROUNDTRUTH, ELEVATOR, ACTOR, MICOM, JOINTCONTROL, SENSOR, GPS, IMU, IR, SONAR, CONTACT, LASER, CAMERA, DEPTHCAMERA, MULTICAMERA, REALSENSE, SEGMENTCAMERA, LOGICALCAMERA)
- Manages a `Transporter` (NetMQ socket collection) and a `CLOiSimPluginThread` (background thread pool)
- Registers TX/RX/Service/Client device ports via `BridgeManager`
- Uses a delayed startup pattern: `Awake()` → `OnAwake()` abstract, then coroutine-based `OnStart()`
- Raises `Started` event for `PluginStartTracker` coordination
- Properly tears down threads, transport, and deallocates ports in `OnDestroy()`

Concrete plugins include `LaserPlugin`, `CameraPlugin`, `RealSensePlugin`, `SegmentationCameraPlugin`, `MultiCameraPlugin`, `LogicalCameraPlugin`, `ImuPlugin`, `GpsPlugin`, `SonarPlugin`, `IRPlugin`, `RangePlugin`, `ContactPlugins`, `JointControlPlugin`, `MicomPlugin`, `ActorPlugin`, `ActorControlPlugin`, `GroundTruthPlugin`, `ElevatorSystem`, `MowingPlugin`, `ParticleSystemPlugin`, `ClothPlugin`, `ClothGrabberPlugin`.

**Transport** (`CLOiSimPlugins/Modules/Connection/`): NetMQ wrappers — `Publisher`, `Subscriber`, `Requestor`, `Responsor`, `Transporter`. All use TCP binding on localhost with hash-based message tagging.

**Messages** (`CLOiSimPlugins/Messages/`): protobuf-net generated C# classes in the `cloisim.msgs` namespace (laser scans, images, IMU, GPS, joint states, poses, etc.). Generated from `.proto` definitions via `.gen_proto_code.sh`.

### Layer 5: UI and visualization — `UI/`

- `UIController.cs` — Unity UI Toolkit-based HUD. Manages camera view switching (perspective/orthographic), prop spawning controls, scale factor, model import UI, and status/error messages
- Standalone startup and Player Settings Preview show the CLOiSim wordmark and CLOiD wireframe together in `CLOiSimSplash.png`. The first world load per session (including after world selection) crossfades a wireframe and a shaded render of a stylized CLOiD in `SimulationDisplay.uxml`. This artwork is independent of the simulation meshes. The three segments indicate preparation, import and plugin startup, not elapsed time. Completion dismisses the splash without waiting for the animation. Subsequent loads and resets use the compact overlay.
- `InfoDisplay.cs` — On-screen FPS and real-time factor (RTF). The read-only RTF field shows elapsed simulation time divided by elapsed real time over roughly one second. `1.00` is real time; `--` appears until the first sample after startup or reset.
- `Camera/CameraControl.cs` — Abstract base for fly-cam controls (WASD + mouse). Subclasses: `PerspectiveCameraControl`, `OrthographicCameraControl`
- `FollowingTargetList.cs` — UI for following/tracking specific models
- `ModelImporter.cs` — Runtime model import from file browser
- `RuntimeGizmo/TransformGizmo.cs` — In-scene transform manipulation gizmos
- `MarkerVisualizer/` — Runtime marker rendering (add, modify, remove, list)

## 4. World/model loading lifecycle

Both `LoadWorld()` and `LoadModel()` in `Main.cs` follow the same pattern:

1. Parse SDF via `SDF.Root.DoParse()` — resolves `<include>` references, converts paths to absolute
2. Switch physics to `SimulationMode.Script` (prevents physics during construction)
3. Run `SDF.Import.Loader.Start()` coroutine — creates GameObjects for all parsed elements
4. `PluginStartTracker.Bind()` — discovers all CLOiSimPlugin components, subscribes to their `Started` events
5. `Physics.SyncTransforms()` then restore `SimulationMode.FixedUpdate`
6. Wait until `PluginStartTracker.AllStarted` is true
7. `BridgeManager.PrintAllocatedHistory()` — logs all port assignments
8. UI status updated

Reset flow: `Ctrl+R` triggers `ResetSimulation()` coroutine (resets all `SDF.Helper.Base`, `Device`, and `CLOiSimPlugin` components). `Ctrl+Shift+R` triggers full scene reload.

## 5. Physics configuration

From `ProjectSettings/DynamicsManager.asset`:
- Gravity: (0, -9.807, 0); a world's SDF `<gravity>` replaces it at import (`Import.World.cs`)
- Solver type: 1 (TGS — Temporal Gauss Seidel)
- Enhanced determinism: enabled
- Default contact offset: 0.001
- Solver iterations: 10 / velocity iterations: 5 (project defaults). For PhysX 5, a model can override its articulation roots with `<plugin name="physics" filename="Physx5Plugin"><solver><position_iterations>30</position_iterations><velocity_iterations>15</velocity_iterations></solver></plugin>` as in CLOiD_B7. Each field accepts 1–255; omitted fields retain the imported setting. No ROS ports are used.
- After `SpecifyPose`, PhysX 5 maps explicit `collision/surface/contact/ode/kp` (> 0) and `kd` (>= 0, default 1) to a force spring and damper on each generated collider. The implicit SDF stiffness does not opt in. Invalid values or `kd` alone warn and leave rigid contact intact. This preserves friction but does not emulate the ODE solver or map `min_depth`. Set `CLOISIM_PHYSX_COMPLIANT_CONTACT=0` before import to disable. Built-in PhysX 4 is unaffected.
- PhysX 5 scales articulation iterations by default at world/model import, before explicit plugin overrides. Set `CLOISIM_PHYSX_AUTO_ITERATIONS=0` to disable scaling. For each project default `D`, use `clamp(round(D * (100 / N)^0.4), 1, 255)`. `N` is the native substep count divided by Unity's fixed timestep in seconds (one step if unspecified; otherwise `ceil(fixedDeltaTime / max_step_size)` limited to 1–64). At 100/200/500/1000 Hz the defaults yield 10/5, 8/4, 5/3 and 4/2. This empirical curve is not a per-model stability guarantee. It does not react to FPS or change project settings.
- PhysX 5 SDF collision cylinders use a 96-sided unit mesh scaled to SDF dimensions by the geometry transform. This keeps small wheel facets above the convex cooking tolerance. Visuals and the built-in backend retain their original geometry.
- During import and plugin startup, `LoadLog.ForModel` groups messages by root model and category. Each batch retains the highest severity and marks identical lines with `(xN)`. Outside capture, messages print immediately. `[PhysX5 Iterations]` lists final iteration values for each active articulation root, including detached islands, before any benchmark overrides.
- PhysX 5 only: the default SDF physics profile (otherwise first) can explicitly set `<max_step_size>0.005</max_step_size>` in seconds. Neither `name` nor `type` selects the backend. Missing values restore one step, not SDFormat's implicit 0.001. This subdivides only the native scene, not Unity callbacks or ROS control. At 0.01 s, 0.005 gives two 5 ms steps. A maximum of 64 substeps applies per outer tick.
  A disabled articulation does not prevent scene configuration. If no native actor is found, the importer uses a temporary rigidbody in the target scene and removes it after setting the step size.
- Reproduce trial C separately: `./scripts/run-physics-benchmark.sh --backends physx5 --max-step-size 0.005 --out Logs/Benchmark/Substeps-C -- -benchDts 0.01 -benchIterations 12x3 -benchScenarios stand,stand_centered,drop`. For baseline omit `--max-step-size 0.005`, change `12x3` to `30x15` and use a separate output directory.
- Auto sync transforms: disabled (manual `Physics.SyncTransforms()` calls)
- Improved patch friction: enabled
- Broadphase: default (sweep-and-prune)
- World bounds: 250m extent
- Adaptive force: enabled (PhysX 4 only, ignored by PhysX 5)

From `ProjectSettings/TimeManager.asset`: fixed timestep 0.01 s (100 Hz), maximum allowed timestep 0.1 s. SDF `<physics>` step settings are not applied.

### Physics backend

Unity 6.7 lets the GameObject physics engine (`Rigidbody`, `ArticulationBody`, `Collider`) run on a backend plugin. CLOiSim uses **PhysX 5** by default, provided by the external UPM package `com.lge-ros2.physics-backend.physx5` ([unity-physics-backends](https://github.com/lge-ros2/unity-physics-backends), Linux and Windows x86_64). Unity's built-in **PhysX 4** stays available.

After joint assembly and fixed-leaf reduction, the importer counts `ArticulationBody` nodes per connected root, including the root. Up to 64 nodes stay physically coupled. Above that PhysX limit, only SDF fixed joints are eligible for separation. Within each oversized branch, mounts at equal articulation depth with matching joint-type trees are treated together, regardless of names or child order. This preserves structural symmetry, not necessarily geometric symmetry. The importer fits nested branches first and prefers the smallest group that frees enough nodes, otherwise the largest available group. Detached islands follow their parent kinematically and do not transmit reaction forces back to it. If no valid split exists, the importer logs an error and leaves that articulation disabled.

Loading another model preserves the detached islands of existing models. Model deletion removes its own registrations; loading a world clears the registry. The physics benchmark discovers nested islands through their parent links and updates them parent-first during stance capture and simulation. Before each scenario it overrides and checks the solver iterations on the robot root and all its detached island roots, regardless of import settings.

| Backend | Where it comes from | `m_CurrentBackendId` |
|---|---|---|
| PhysX 5 (default) | `Assets/Plugins/PhysX5Backend/{linux,windows}/`, copied there by the package's editor installer (both libraries, so either player can be built from either OS) | `1280329781` (`0x4C504835`) |
| PhysX 4 (built-in) | Unity's own integration, listed as `PhysX` | `4072204805` |

- The selection is the single value `m_CurrentBackendId` in `ProjectSettings/DynamicsManager.asset`. `Project Settings > Physics > GameObject SDK` (Unity's dropdown) and the package menu `Tools/Physics Backend/PhysX 4 (Built-in)` / `PhysX 5` both write it; the menu adds a check mark on the current backend and a restart prompt. Restart the editor after switching: the backend is selected at startup.
- The same menu also has `Log Backend Info` (all registered integrations and the current selection), `Reinstall Native Plugin` and `Restart Editor`.
- `Tools/Physics Backend/PhysX 4 Ref (dev)` is a development backend of the package (the same glue built against PhysX 4.1), not Unity's built-in PhysX 4. It is not shipped and stays disabled unless its library was copied in manually.
- `scripts/run-physics-benchmark.sh` compares backends on an articulated robot (default CLOiD_B7); see [scripts/README.md](scripts/README.md).
- Player builds use the committed selection; `-physicsBackend physx4|physx5` overrides it for a batch build. When PhysX 5 is not selected the native library is left out of the player.
- First clone: the installer copies the native library on the first editor start, then the editor must be restarted once so the library is loaded. Until then the fallback (null) backend is active and nothing is simulated; `PhysicsBackend.LogCurrent()` logs the active backend at startup and logs an error in that case. Batch builds on a fresh clone run `-executeMethod Lge.PhysicsBackend.PhysX5.Editor.NativePluginInstaller.Reinstall` once before the build.
- Differences with PhysX 5 that matter for CLOiSim:
  - Unity does not forward `Physics.IgnoreCollision` pairs to custom backends. The backend makes the links of one articulation never collide with each other instead, independent of SDF `<self_collide>`; `IgnoreCollision` between other colliders has no effect. Islands the SDF import splits off a model (oversized fixed-joint subtrees such as hands, see `KinematicIslandFollower`) join the collision group of the articulation they came from through the package's side channel (`PhysX5Native.ShareCollisionGroup`, called in `Import.Util` `SpecifyPose`), so they do not collide with the model either.
  - Joint positions of wheel-type joints (revolute/continuous, implemented as a 1-DOF `SphericalJoint`) are continuous and accumulate past ±π, so odometry from `jointPosition` does not need unwrapping.
  - `frictionType` other than patch and `enableAdaptiveForce` do not exist in PhysX 5 and are ignored.
  - The Windows library is built by CI but has not been run in a Windows editor yet.
- Deleting an articulated model at runtime does not destroy its `ArticulationBody` hierarchy. `Main.SafeDestroyModelRoot` quarantines it: plugins and devices are destroyed (spread over frames), renderers and colliders are disabled, the root is made immovable and the model is parked under a hidden `DontDestroyOnLoad` root until the next full scene reload. Destroying or deactivating a live articulation crashed on a later delete with built-in PhysX 4; this has not been re-checked with PhysX 5, so keep the quarantine.

Custom Unity tags used: `Model`, `Link`, `Visual`, `Collision`, `Sensor`, `Light`, `Actor`, `Marker`, `Props`, `Geometry`, `Road`

Custom layers: `Plane` (3), `Visualization` (6), `Cloth` (7)

## 6. GPU/rendering pipeline details

- URP (Universal Render Pipeline), see current version in section 2
- Custom shaders in `Assets/Resources/Shader/`:
  - `DepthBufferScaling.compute` — GPU-side depth processing (rasterization-based; DepthCamera uses `DepthRangeRendererFeature` + `DepthRange.shader` to encode scene depth, not URT ray tracing)
  - `LidarRayTrace.compute`, `LivoxLidarRayTrace.compute` — GPU-side lidar ray tracing (URT)
  - `ComputeRaygenShaderLocal.hlsl` — Shared ray generation helper (Lidar URT only)
  - `VCSELPrepass.compute` — IR depth camera emulation
  - `AddGaussianNoise.shader` — GPU noise injection for cameras
  - `Segmentation.shader` — Semantic segmentation rendering
  - `GeometryGrass.shader` — Grass rendering for mowing simulation
  - `URPSimpleLit.shader` — Custom simplified URP lit shader
  - `UnlitVideoTexture.shader` — Unlit video texture display
  - `Rotate180.shader` — Sensor utility
- `AsyncGPUReadback` is mandatory — startup fails without it
- `SensorRenderManager` singleton centrally schedules render timing for all `ISensorRenderable` sensors

## 7. Noise model subsystem

`Devices/Modules/Noise.cs` + `Devices/Modules/NoiseModel/`:

- `GaussianNoiseModel` — Standard Gaussian with optional quantization
- `CustomNoiseModel` — Extensible noise from XML parameters
- Noise is applied in parallel via `Parallel.For` with adaptive thread count (`ProcessorCount / 4`)
- Supports per-element clamping (min/max)
- Applied to LiDAR ranges, camera images, IMU, GPS

## 8. Coordinate system conversion

SDF uses right-handed (X-forward, Y-left, Z-up). Unity uses left-handed (X-right, Y-up, Z-forward).

The `SDF2Unity` class in `Tools/SDF/Util/SDF2Unity.cs` applies the mapping:
```
Unity.X = -SDF.Y
Unity.Y =  SDF.Z
Unity.Z =  SDF.X
```

Quaternion conversion follows a corresponding transformation. `Unity2SDF` provides the inverse for world saving. Never manually swap axes outside these utilities.

## 9. Environment variables and command-line arguments

Resource paths (read in player builds only; the editor uses built-in defaults):

| Variable | Purpose | Notes |
|----------|---------|-------|
| `CLOISIM_FILES_PATH` | Media/texture resource paths | `:`-separated on Linux/macOS, `;`-separated on Windows (`Path.PathSeparator`) |
| `CLOISIM_MODEL_PATH` | SDF model search paths | `:`-separated on Linux/macOS, `;`-separated on Windows (`Path.PathSeparator`) |
| `CLOISIM_WORLD_PATH` | SDF world file search paths | `:`-separated on Linux/macOS, `;`-separated on Windows (`Path.PathSeparator`) |

Optional settings (`Release/run.sh` / `run.bat` list them commented out):

| Variable | Default | Purpose |
|----------|---------|---------|
| `CLOISIM_SERVICE_PORT` | `8080` | WebSocket service port. If busy, the next free port is used (up to 100 tries). |
| `CLOISIM_QUALITY` | `3` | Graphics quality preset, `0`-`4` (3 = Very High). |
| `CLOISIM_URT_BACKEND` | `compute` on Linux/Vulkan, otherwise `auto` | Unified Ray Tracing backend: `compute`, `hardware` or `auto`. |
| `CLOISIM_LOAD_FRAME_BUDGET_MS` | `33` | Main-thread time per frame while loading (ms). |
| `CLOISIM_MESH_PARSE_JOBS` | CPU cores / 2 | Mesh parse worker threads. |
| `PHYSX_BACKEND_THREADS` | Unity request, limited by CPU availability | PhysX dispatcher workers. `0` runs on the simulation thread only. In the editor, set before Play; uncheck to restore the launch value. |
| `CLOISIM_VHACD_JOBS` | CPU cores / 2, clamped to 2-4 | Concurrent V-HACD collision decompositions. |
| `CLOISIM_VHACD_RESOLUTION` | `100000` | V-HACD voxel resolution. Changing it invalidates the cache. |
| `CLOISIM_VHACD_MAX_HULLS` | `32` | Max convex hulls per mesh. Changing it invalidates the cache. |
| `CLOISIM_VHACD_CACHE` | enabled | Set `0` to disable the V-HACD disk cache. |
| `CLOISIM_VHACD_CACHE_DIR` | `${XDG_CACHE_HOME:-~/.cache}/cloisim/vhacd` (Windows: `%LOCALAPPDATA%\cloisim\vhacd`) | V-HACD disk cache directory. |
| `CLOISIM_AB_DEBUG` | off | `1` logs every ArticulationBody during import, to locate a native crash. |

Editor-only diagnostics:

| Variable | Default | Purpose |
|----------|---------|---------|
| `CLOISIM_DEVICE_HZ_LOG` | off | `1` logs every per-device `publishHz` and `[PROF]` report. Otherwise only devices publishing below 90% of their target rate are logged (as warnings). |

System variables read: `XDG_CACHE_HOME` (V-HACD cache base), `XDG_CONFIG_HOME` (CrashReporter log lookup).

In the editor, `CLOiSim > Environment Variables...` (`Assets/Editor/CLOiSimEnvironmentWindow.cs`) overrides the optional variables without relaunching: values are stored per project in EditorPrefs, applied to the editor process on every domain reload, and take effect on the next Play.

Command-line args: `-world <file>`, `-worldFile <file>`, `-capture <filename>`

## 10. Key patterns to preserve when making changes

### Plugin lifecycle
Every `CLOiSimPlugin` must:
- Set `_type` in `OnAwake()`
- Register device ports and add threads in `OnStart()` coroutine
- Signal completion (automatic via base class `Started` event)
- Clean up in `OnDestroy()` (thread join, transport dispose, port deregistration)
- Support `Reset()` → `OnReset()`

### Startup coordination
`PluginStartTracker` watches all plugins under a loaded root. New plugins automatically participate if they follow the base class contract. The world is not considered "loaded" until all plugins report started.

### Transport registration
Plugins call `RegisterTxDevice()`, `RegisterRxDevice()`, `RegisterServiceDevice()`, or `RegisterClientDevice()`. These allocate ports via `BridgeManager`, create NetMQ sockets, and return port numbers for thread binding. Port deregistration is automatic on destroy.

### Scene object naming
`Main.cs` uses `GameObject.Find()` for: `Core`, `Props`, `World`, `Lights`, `Roads`, `UI`. `UI` contains a child `Main Canvas`. Renaming these breaks initialization.

### SDF pipeline
Changes to world/model semantics should flow through the SDF parse → import → implement pipeline rather than bypassing it with scene-only logic.

### Thread safety
`BridgeManager` uses `lock(_deviceMapTable)` and `lock(_haskKeyPortMapTable)`. Device message passing uses `ConcurrentQueue<>`. Plugin threads are background threads managed by `CLOiSimPluginThread`.

## 11. Directory reference

```
Assets/Scripts/
├── Main.cs                          # Singleton bootstrap, world loading, reset, CLI args
├── Core/
│   ├── SimulationWorld.cs           # World clock + reset signal (CLOiSimPlugin)
│   ├── PluginStartTracker.cs        # Plugin readiness coordination
│   ├── ObjectSpawning.cs            # Runtime prop creation
│   ├── WorldNavMeshBuilder.cs       # NavMesh baking
│   ├── WorldSaver.cs               # SDF world persistence
│   ├── SegmentationManager.cs       # Semantic label management
│   ├── Modules/
│   │   ├── BridgeManager.cs         # Device port registry (49152–65535)
│   │   ├── SimulationService.cs     # WebSocket server host
│   │   ├── SphericalCoordinates.cs  # GPS coordinate frame
│   │   └── UltraFastWebMRecorder.cs # Screen recording
│   └── Services/
│       ├── SimulationControlService.cs  # /control endpoint
│       └── MarkerVisualizerService.cs   # /markers endpoint
├── Devices/
│   ├── Lidar.cs, Camera.cs, DepthCamera.cs, LogicalCamera.cs, GPS.cs, IMU.cs, ...
│   └── Modules/
│       ├── Base/Device.cs           # Abstract sensor base class
│       ├── Noise.cs                 # Noise application
│       ├── Motor/                   # Differential drive, PID, self-balance
│       └── NoiseModel/              # Gaussian, custom noise models
├── CLOiSimPlugins/
│   ├── LaserPlugin.cs, CameraPlugin.cs, MicomPlugin.cs, LogicalCameraPlugin.cs, ...
│   ├── Modules/
│   │   ├── Base/
│   │   │   ├── CLOiSimPlugin.cs            # Abstract plugin base
│   │   │   ├── CLOiSimPlugin.Transport.cs  # Port registration
│   │   │   ├── CLOiSimPlugin.Thread.cs     # Thread management
│   │   │   ├── CLOiSimPluginThread.cs      # Thread pool + sender/receiver/service loops
│   │   │   └── CLOiSimMultiPlugin.cs       # Multi-device variant
│   │   └── Connection/
│   │       ├── Publisher.cs, Subscriber.cs  # NetMQ pub/sub
│   │       ├── Requestor.cs, Responsor.cs   # NetMQ req/rep
│   │       └── Transporter.cs               # Socket collection manager
│   └── Messages/                    # protobuf-net generated message types
├── Tools/
│   ├── SDF/
│   │   ├── Parser/                  # SDF XML → C# object model
│   │   ├── Import/                  # C# objects → Unity GameObjects
│   │   ├── Implement/               # Extension methods for component creation
│   │   ├── Helper/                  # MonoBehaviours for SDF pose/reset
│   │   └── Util/                    # SDF↔Unity conversion (coordinates, materials)
│   ├── Mesh/                        # Assimp wrappers, procedural mesh, heightmap, VHACD
│   └── StdHash/                     # Hashing utilities
└── UI/
    ├── UIController.cs              # Main HUD (UI Toolkit)
    ├── InfoDisplay.cs               # FPS + info overlay
    ├── ModelImporter.cs             # Runtime model import UI
    ├── Camera/CameraControl.cs      # Fly-cam base (perspective/ortho)
    ├── RuntimeGizmo/                # In-scene transform gizmos
    └── MarkerVisualizer/            # Runtime marker management
```

## 12. CI/CD

GitHub Actions runs CodeQL analysis on `main`, `develop`, `develop-2` branches for C# and C++ code (`.github/workflows/codeql-analysis.yml`).

## 13. Docker

`Docker/Dockerfile` builds an Ubuntu 24.04 image with Vulkan support. It auto-downloads the latest CLOiSim release binary. Entrypoint is `run.sh`. Resource paths are set via environment variables inside the container.

## 14. Related documents

- `.github/copilot-instructions.md` — GitHub Copilot's own convention file (separate loading mechanism from this file). Covers coding style/naming/formatting per file type, license headers, commit message rules, and test validation commands. Not duplicated here; consult it directly for style questions.
- `.github/instructions/*.instructions.md` — deeper per-subsystem instructions (core, plugins, devices, SDF pipeline, shaders, UI, scripts-validation). Referenced from `CLAUDE.md` via `@`-includes.

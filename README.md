# CLOiSim: Unity 6 based Multi-Robot Simulator for ROS 2

CLOiSim is a high-performance robotics simulator built with Unity 6 for ROS 2 based multi-robot simulation, SDFormat/SDF world loading, LiDAR, camera, depth camera, IMU, GPS, and sensor-rich robot environments.

It is designed for scalable robot simulation, autonomous robot development, AMR scenarios, virtual testing, and robotics system integration with cloisim_ros.

[![Unity](https://img.shields.io/badge/Unity-6-black.svg?style=flat&logo=unity)](https://unity.com/) [![ROS 2 Humble](https://img.shields.io/badge/ROS%202-Humble-blue.svg?style=flat&logo=ros)](https://docs.ros.org/en/humble/) [![ROS 2 Jazzy](https://img.shields.io/badge/ROS%202-Jazzy-green.svg?style=flat&logo=ros)](https://docs.ros.org/en/jazzy/) [![PhysX 5](https://img.shields.io/badge/PhysX-5-76B900.svg?style=flat&logo=nvidia)](https://github.com/lge-ros2/unity-physics-backends) [![License](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE) [![Release](https://img.shields.io/github/v/release/lge-ros2/cloisim)](https://github.com/lge-ros2/cloisim/releases)

![multi-type-of-robots](https://github.com/lge-ros2/cloisim/assets/21001946/499fc995-0a29-454b-902f-3df77d00c7de)

![CLOiSim simulating humanoid robots, a wheeled robot and a robot vacuum in an apartment scene](https://lge-ros2.github.io/assets/img/cloisim-home.jpg)

## 🚀 Overview

CLOiSim was developed to address performance bottlenecks encountered when simulating multiple robots with complex sensor suites. It dynamically builds 3D environments and robot models from [SDFormat (SDF)](http://sdformat.org/) files, allowing users to configure worlds, robots, sensors, and plugins through standard simulation descriptions.

By combining Unity's rendering and physics pipelines with ROS 2 integration through cloisim_ros, CLOiSim provides a scalable simulation environment for multi-robot systems, AMR scenarios, sensor validation, and robotics software development.

### Key Components
- **SDF Parser**: Utilizes [sdformat-sharp](https://github.com/lge-ros2/sdformat-sharp) as a Unity package for robust and comprehensive SDF 1.6+ specification parsing.
- **Unity Implementer**: Automated mapping of SDF elements to Unity's Visual, Collision, and Physics (ArticulationBody) components.
- **Physics Backend**: NVIDIA PhysX 5 (default) through [unity-physics-backends](https://github.com/lge-ros2/unity-physics-backends); `Rigidbody`, `ArticulationBody` and `Collider` stay as they are.
- **Collision Decomposition**: Convex hulls of dynamic models are built with V-HACD 4.1 via [unity-vhacd](https://github.com/lge-ros2/unity-vhacd), with an on-disk cache of the decompositions.
- **Transport Layer**: High-performance transport of sensor data and control signals via ZeroMQ (NetMQ).
- **Web Service**: JSON-based simulation control and monitoring through a web interface.

[[CLOiSim:CLOID_ON_SMALL_HOUSE]](https://github.com/user-attachments/assets/c75c2dbd-604d-49c1-b4ec-4a9c4eaf26d3)

---

## 📢 Notices

> [!IMPORTANT]
> 🚨 CLOiSim has been upgraded to **Unity 6.7 LTS** (currently 6000.7.1f1). Legacy versions based on Unity 2022.3 LTS are no longer maintained.

> [!WARNING]
> ⚠️🔥 **5.4.x or later is recommended over 5.3.x.** Through 5.3.0–5.3.14, several fixes were attempted for a recurring freeze in the Unified Ray Tracing (URT) path (TLAS in-flight disposal, BVH rebuild races, GPU fence gating, TDR recovery, etc.), but the freeze kept resurfacing under load. Starting with 5.4.x, Depth Camera sensors (Depth / RealSense IR / VCSEL) have been switched from URT back to **rasterization**, which resolves this class of freeze. LiDAR remains URT-based. If you're currently on 5.3.x, upgrading to 5.4.x or later is recommended.

> [!WARNING]
> ⚠️ **From 5.4.0 onward, `Ubuntu 24.04 LTS` is required on Linux.** The bundled `AssimpNetter 6.0.5` native library requires newer GLIBC/libstdc++ and may fail to load on older distributions such as Ubuntu 20.04/22.04.

> [!IMPORTANT]
> 🚨 On `develop` (the release after 5.4.4), **NVIDIA PhysX 5 is the default physics engine**, so results of existing worlds may differ from PhysX 4. To switch back, select `Tools/Physics Backend` → `PhysX 4 (Built-in)` and restart the editor. Key limitations: `Physics.IgnoreCollision` is not forwarded to the backend (articulation islands are handled by CLOiSim with `ShareCollisionGroup`), and wheel joint positions accumulate past ±π instead of wrapping. See [Limitations](https://github.com/lge-ros2/unity-physics-backends#limitations).

### Version History
| Branch | CLOiSim Version | Unity Version | Status |
| :--- | :--- | :--- | :--- |
| `main` | **5.4.x (Latest Release)** | **Unity 6** | Active — release snapshots |
| `develop` | 5.4.x+ (Rolling) | Unity 6 | Active — ongoing development toward the next release (PhysX 5 default, V-HACD 4.1) |
| `release-5.4.4` | 5.4.x | Unity 6 | Stable — last release with PhysX 4 default |
| `release-5.3.14` | 5.3.x | Unity 6 | Not recommended (URT freeze) |
| `release-4.14.6` | 4.x.x | Unity 2022.3 LTS | Maintenance |
| `release-3.2.0` | 3.x.x | Unity 2021 | Legacy |
| `release-2.7.7` | 2.x.x | Unity 2020 | Legacy |

---

## ✨ Features

### 🛠 Sensors & Actuators
| Category | Feature | Status | Notes |
| :--- | :--- | :---: | :--- |
| **Joints** | Joint Control / Pose | ✅ | ArticulationBody based |
| **LiDAR** | 2D / 3D (URT ray tracing) | ✅ | Pattern-based (e.g., Livox) supported |
| **Camera** | Color / Multi / Segmentation | ✅ | Rasterization-based |
| **Depth Camera** | Depth / RealSense (IR1, IR2, VCSEL dot pattern) | ✅ | Rasterization-based |
| **Inertial** | IMU / GPS | ✅ | Gaussian noise models included |
| **Other** | Sonar / IR / Contact | ✅ | |
| **Noise** | Gaussian / Custom | 🚧 | Gaussian is fully supported |

### 🌍 World & Physics
- **Physics Engine**: NVIDIA **PhysX 5** by default through the [unity-physics-backends](https://github.com/lge-ros2/unity-physics-backends) package, with Unity's built-in PhysX 4 selectable (`Tools/Physics Backend`), using the **Temporal Gauss Seidel (TGS)** solver for enhanced stability.
- **Collision Decomposition**: V-HACD 4.1 convex decomposition for dynamic model collisions, cached on disk (options: see [Release/README.md](Release/README.md#optional-environment-variables)).
- **World Elements**: Actors (animated characters), Lights, Heightmaps (DEM), Roads.
- **Coordinates**: Support for Spherical Coordinates.
- **Rendering**: URP-based high-quality visuals with specialized shaders for sensors.

[[CLOiD:rviz2]](https://github.com/user-attachments/assets/cd4f0e81-5e39-42b1-a4da-ace702eb2253)

---

## 🔌 Plugin System

CLOiSim uses a flexible plugin architecture to extend robot and world functionalities via SDF `<plugin>` tags. Plugin names are case-sensitive and should be specified in the `filename` attribute (e.g., `<plugin name="actor_plugin" filename="libActorPlugin.so" />`).

### Model Plugins
- `LaserPlugin`: Publishes 2D or 3D LiDAR data.
- `CameraPlugin`: Publishes 2D color or depth image data.
- `SegmentationCameraPlugin`: Publishes semantic segmentation images and label info.
- `MultiCameraPlugin`: Publishes data from multiple color cameras.
- `RealSensePlugin`: Handles IR1, IR2, depth, and color data for RealSense sensors.
- `MicomPlugin`: Controls differential drive (2/4-wheeled) and self-balancing robots.
- `JointControlPlugin`: Controls joints and publishes joint status.
- `GpsPlugin`: Provides GPS position data in the world.
- `ImuPlugin`: Publishes IMU sensor data.
- `SonarPlugin` / `IRPlugin`: Publishes range data from Sonar or IR sensors.
- `LogicalCameraPlugin`: Publishes object detection and info within the camera view.
- `ContactPlugin`: Publishes contact sensor data.
- `ActorPlugin`: Adds character control functionality using Unity AI components.
- `ParticleSystemPlugin`: Enables Unity's particle systems.
- `ClothPlugin` / `ClothGrabberPlugin`: Handles cloth simulation and fingertip grabbers.

### World Plugins
- `ElevatorSystemPlugin`: Controls lifting and calling logic for elevator systems.
- `GroundTruthPlugin`: Retrieves precise information (position, size, velocity) for all objects.
- `ActorControlPlugin`: Centrally controls actors that have the `ActorPlugin` attached.
- `MowingPlugin`: Handles grass and mowing simulation.

---

## 🏁 Getting Started

### Prerequisites
- **OS**: Ubuntu 24.04 LTS or Windows 10+ (older Ubuntu 20.04/22.04 not supported). The PhysX 5 Windows library is built by CI but has not been verified in a Windows editor yet.
- **Graphics**: Vulkan-capable GPU (NVIDIA RTX 20-series recommended)
- **Unity**: Unity Editor 6000.7.1f1 (if building from source). After the first clone, start the editor, wait until the PhysX 5 backend library is installed into `Assets/Plugins/PhysX5Backend/`, then restart the editor once. A batch build on a fresh clone has no editor start before it, so run `-executeMethod Lge.PhysicsBackend.PhysX5.Editor.NativePluginInstaller.Reinstall` first.

### Installation
1. **Release Binary**: [Download the latest Linux version](https://github.com/lge-ros2/cloisim/releases).
2. **From Source**: Refer to the [Build Guide](https://github.com/lge-ros2/cloisim/wiki/Build-Guide) for detailed instructions.

---

## 📖 Usage

### 1. Environment Setup

Set the paths to your resources (models, worlds, media):
```bash
export CLOISIM_FILES_PATH="/path/to/sample_resources/media"
export CLOISIM_MODEL_PATH="/path/to/sample_resources/models"
export CLOISIM_WORLD_PATH="/path/to/sample_resources/worlds"
```

Optional settings such as the WebSocket port (`CLOISIM_SERVICE_PORT`), graphics quality (`CLOISIM_QUALITY`) and V-HACD cache options are listed in [Release/README.md](Release/README.md#optional-environment-variables) and, commented out, at the top of `run.sh` / `run.bat`.

### 2. Running the Simulator

```bash
# Standard mode
./run.sh cloisim.world

# Headless mode (Linux only)
./run.sh --headless --world cloisim.world
```

### 3. ROS 2 Integration

To bridge simulation data to ROS 2, use the [cloisim_ros](https://github.com/lge-ros2/cloisim_ros) package:
- Supports **ROS 2 Humble & Jazzy**.
- Launch the bringup node to start publishing sensor topics.

### 4. Running EditMode Unit Tests
See [scripts/README.md](scripts/README.md) for detailed EditMode test runner usage and configuration.

### 5. Running the Physics Benchmark
`scripts/run-physics-benchmark.sh` measures an articulated robot (default `CLOiD_B7`) on PhysX 5 and PhysX 4 in editor batch mode and writes one CSV per backend. The editor must be closed. See [Physics Benchmark in scripts/README.md](scripts/README.md#physics-benchmark) for options and scenarios.

```bash
./scripts/run-physics-benchmark.sh --backends physx5 --robots 1,4
```

---

## Use Cases

CLOiSim can be used for:

- ROS 2 robot simulation
- Multi-robot simulation
- AMR simulation
- LiDAR and camera sensor simulation
- SDFormat/SDF based world and robot loading
- Digital twin style robot environment testing
- Large-scale robotics simulation with Unity
- Autonomous robot development and validation

---

## 🛠 Advanced Features

### External UI & Control
CLOiSim provides a WebSocket interface for runtime interaction:
- **Path**: `ws://127.0.0.1:8080/{service-name}`
- **Capabilities**: Marker placement (lines, boxes, text), simulation reset, and more.
- [Detailed Guide](https://github.com/lge-ros2/cloisim/wiki/Usage#control-service)

---

## 🗺 Roadmap
- [ ] Full SDF specification compatibility.
- [ ] Programmable C++ plugin interface.
- [ ] Advanced sensor performance optimizations.
- [ ] Enhanced graphical fidelity and material support.

## 🤝 Support
If you encounter any issues or have feature requests, please open an [Issue](https://github.com/lge-ros2/cloisim/issues).

---

감사합니다. Thank you!

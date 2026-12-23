# Scripts for Release

## Environment Setup

Before running CLOiSim, export the required environment variables:

```bash
export CLOISIM_FILES_PATH=/path/to/cloisim/materials
export CLOISIM_MODEL_PATH=/path/to/models:/other/models
export CLOISIM_WORLD_PATH=/path/to/worlds
```

Each of the three accepts multiple paths separated by `:` on Linux/macOS and `;` on Windows (`Path.PathSeparator`).

### Optional Environment Variables

All of these have built-in defaults. `run.sh` and `run.bat` list them, commented out, at the top of the file; uncomment a line (or export the variable before running) to override it. When set, they are printed under `[Environments for CLOiSim]` at startup.

| Variable | Default | Purpose |
|----------|---------|---------|
| `CLOISIM_SERVICE_PORT` | `8080` | WebSocket service port. If busy, the next free port is used (up to 100 tries). |
| `CLOISIM_QUALITY` | `3` | Graphics quality preset, `0`-`4` (3 = Very High). |
| `CLOISIM_URT_BACKEND` | `compute` on Linux/Vulkan, otherwise `auto` | Unified Ray Tracing backend: `compute`, `hardware` or `auto`. |
| `CLOISIM_LOAD_FRAME_BUDGET_MS` | `33` | Main-thread time per frame while loading (ms). |
| `CLOISIM_MESH_PARSE_JOBS` | CPU cores / 2 | Mesh parse worker threads. |
| `PHYSX_BACKEND_THREADS` | Unity request, limited by CPU availability | PhysX dispatcher workers. `0` runs on the simulation thread only. Set before launching the player. |
| `CLOISIM_PHYSX_AUTO_ITERATIONS` | `1` | PhysX 5 scales articulation iterations at import by `(100 / effective physics Hz)^0.4`. Set `0` to disable scaling. Explicit model solver fields take precedence. |
| `CLOISIM_PHYSX_COMPLIANT_CONTACT` | `1` | PhysX 5 (side channel v5+) uses compliant contact only for collisions with explicit `surface/contact/ode/kp` (positive stiffness in N/m). Optional `kd` is nonnegative damping in N·s/m (default `1`). Set `0` before import to retain rigid contacts. |
| `CLOISIM_VHACD_JOBS` | CPU cores / 2, clamped to 2-4 | Concurrent V-HACD collision decompositions. |
| `CLOISIM_VHACD_RESOLUTION` | `100000` | V-HACD voxel resolution. Changing it invalidates the cache. |
| `CLOISIM_VHACD_MAX_HULLS` | `32` | Max convex hulls per mesh. Changing it invalidates the cache. |
| `CLOISIM_VHACD_CACHE` | enabled | Set `0` to disable the V-HACD disk cache. |
| `CLOISIM_VHACD_CACHE_DIR` | `${XDG_CACHE_HOME:-~/.cache}/cloisim/vhacd` (Windows: `%LOCALAPPDATA%\cloisim\vhacd`) | V-HACD disk cache directory. |
| `CLOISIM_AB_DEBUG` | off | `1` logs every ArticulationBody during import, to locate a native crash. |

Example:

```bash
CLOISIM_SERVICE_PORT=9090 CLOISIM_QUALITY=2 ./run.sh lg_seocho.world
```

```bat
SET CLOISIM_SERVICE_PORT=9090
run.bat lg_seocho.world
```

## Auto-Completion (Optional)

### Linux (Bash)

Install tab-completion for `./run.sh` options and world file names (one-time):

```bash
./run.sh --install-completion
```

Open a new terminal and Tab will auto-complete options and `.world` file names.

#### example

```bash
$ ./run.sh -- (tab)
--capture-screen      --install-completion  
--headless            --world               

$ ./run.sh --world (tab)
empty.world                    slg.world
house.world                    small_house_with_actors.world
hump.world                     small_house_with_nr.world
lawn_ground.world              small_house_with_r7.world
lg_seocho_with_actors.world    small_house.world
lg_seocho.world                woorizip.world
logistics_multi.world          yangjae.world
mini_logistics.world
```

### Windows (PowerShell)

Install tab-completion for `run.bat` in PowerShell (one-time):

```bat
run.bat --install-completion
```

Open a new PowerShell terminal and Tab will auto-complete options and `.world` file names.
Note: Auto-completion is not supported in cmd.exe.

## Running the Simulator

### Linux

```bash
./run.sh lg_seocho.world
./run.sh --world lg_seocho.world --headless
```

### Windows

```bat
run.bat lg_seocho.world
run.bat --world lg_seocho.world --headless
```



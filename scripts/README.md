# EditMode Test Runner

Use [run-editmode-tests.sh](run-editmode-tests.sh) to execute deterministic Unity EditMode unit tests for this repository.

## What It Does

The runner resolves the project root automatically, locates the Unity editor, executes Unity in batchmode automation, writes the XML result file and editor log, and prints a short summary after the run completes.

## How To Run

Run from the repository root:

```bash
./scripts/run-editmode-tests.sh
```

Run from inside the `scripts` directory:

```bash
./run-editmode-tests.sh
```

## Optional Test Filter

Pass a namespace, fixture, or test name as the first argument to narrow the run:

```bash
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.SDF2UnityTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.CameraDataTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.CustomNoiseModelTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.GroundTruthPluginTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.CameraPluginTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.MultiCameraPluginTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.GpsPluginTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.RangePluginTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.LaserPluginTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.ImuPluginTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.ContactPluginTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.ClothGrabberPluginTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.ObjectTrackingTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.ClothPluginTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.LogicalCameraPluginTests"
./scripts/run-editmode-tests.sh "CLOiSim.Tests.EditMode.JointControlPluginTests"
```

## Test File Layout

The EditMode tests are currently split by concern under `Assets/Editor/Tests/`.

- `EditModeUnitTests.cs`: general deterministic utility tests such as `SDF2Unity`, `ColorEncoding`, `Battery`, and `PID`
- `SensorEditModeUnitTests.cs`: sensor-related pure logic tests such as `RandomNumberGenerator`, `CameraData`, `LaserFilter`, `GaussianNoiseModel`, and `CustomNoiseModel`
- `PluginEditModeUnitTests.cs`: plugin and tracking helper tests such as `GroundTruthPlugin`, `CameraPlugin`, `MultiCameraPlugin`, `GpsPlugin`, `RangePlugin`, `LaserPlugin`, `ImuPlugin`, `ContactPlugin`, `ClothGrabberPlugin`, `ObjectTracking`, `ClothPlugin`, `LogicalCameraPlugin`, and `JointControlPlugin`

The runner filter is based on namespace, fixture, or test name, not file path. Splitting tests by concern improves maintainability, but you still target the fixture name when you want a narrow run.

## UNITY_EDITOR Override

The script reads the Unity version from `ProjectSettings/ProjectVersion.txt` and first looks for the editor under the default Unity Hub install path. If you want to use a different Unity executable, set `UNITY_EDITOR` explicitly:

```bash
export UNITY_EDITOR="/path/to/Unity"
./scripts/run-editmode-tests.sh
```

If `UNITY_EDITOR` is not set and the default Hub path is unavailable, the script falls back to `unity-editor` or `unity` from `PATH`.

## Output Files

- XML results: `Logs/TestResults/editmode-results.xml`
- Unity editor log: `Logs/EditModeTests.log`

## Summary Line

After the run, the script prints a summary line like this:

```text
Summary: result=Passed, total=18, passed=18, failed=0, skipped=0, inconclusive=0
```

- `result`: overall run result
- `total`: total executed tests
- `passed`: passing tests
- `failed`: failing tests
- `skipped`: skipped tests
- `inconclusive`: inconclusive tests

## Exit Status

- `0`: all tests passed
- `2`: one or more tests failed
- `3`: test run error, including setup or compilation problems

## Caveats

- The runner uses Unity batchmode automation and does not use `-nographics`.
- For headless CI later, run Unity under a virtual display such as Xvfb.
- Unity test execution requires exclusive project access. Close other Unity editor or background import processes before running tests.
- The current scope is pure EditMode unit tests only. PlayMode, GPU sensor, transport, plugin integration, and scene lifecycle coverage are outside this first phase.

## Running Tests Inside Unity Editor (Recommended for Development)

When actively developing or debugging tests, it is recommended to run EditMode tests directly from the Unity Editor instead of using the batchmode script.

Unity does **not allow multiple instances of the same project**, so `run-editmode-tests.sh` cannot be executed while the Editor is already open.

### How to run inside Editor

1. Open the project in Unity Editor
2. Go to:
   Window > General > Test Runner
3. Select the **EditMode** tab
4. Click **Run All** or run individual tests

### Advantages

- Faster iteration during development
- Easy debugging with breakpoints
- Immediate access to logs and stack traces
- No need to close the current Editor session

### When to use which

- Use **Editor Test Runner**
  - During development and debugging

- Use **run-editmode-tests.sh**
  - For CI / automation
  - When running tests in batchmode (Editor must be closed)

# Physics Benchmark

[run-physics-benchmark.sh](run-physics-benchmark.sh) measures an articulated robot (default `CLOiD_B7`) on one or more physics backends. For each backend it switches `ProjectSettings/DynamicsManager.asset`, generates a world with a floor and N robots, starts the editor in batch mode (`CLOiSim.Benchmarks.PhysicsBenchmarkRunner.Run`) and lets `PhysicsBenchmark` (`Assets/Scripts/Tools/Benchmark/`) write one CSV per backend. `DynamicsManager.asset` is restored when the script exits.

```bash
./scripts/run-physics-benchmark.sh                                   # physx5 and physx4, 1 robot, default scenarios
./scripts/run-physics-benchmark.sh --backends physx5 --robots 1,4 -- -benchScenarios stand -benchDts 0.01,0.002
./scripts/run-physics-benchmark.sh --set SolverType=0 --out Logs/Benchmark/pgs   # override a DynamicsManager setting
```

- Backends: `physx5` (this project's default), `physx4` (Unity built-in), `physx4ref` (PhysX 4.1 build of the PhysX 5 backend glue, development only; needs `Assets/Plugins/PhysX4RefBackend/`).
- Scenarios: default runs `stand` (PD hold of the model pose on the floor), `drop` (5 cm drop), `hang_step` (fixed base, 0.5 rad knee step), and `gain_sweep` (`hang_step` with drive gains x1 to x16). `stand_centered` (ankle pitch moved so the centre of mass is over the soles) is opt-in via `-benchScenarios`.
- In every scenario, `-benchIterations` overrides the imported settings on the body and all detached islands, including nested ones. Older non-drive runs may have retained different settings on detached islands.
- For a single two-wheel Micom differential drive, use `--model CLOi_AMR --max-step-size 0.001 -- -benchScenarios straight,turn -benchDts 0.01 -benchIterations 2x1,2x2,4x2,10x5`. Use the Unity fixed timestep. Both scenarios settle for 2 s, command 0.25 m/s or 0.5 rad/s for 4 s, then command zero for 2 s. Displacement and signed Unity yaw include braking. `brake_path_m` is horizontal path over those last 2 s, not necessarily distance to rest; check `brake_speed_mps` and `end_speed_mps`. `wheel_mismatch_m` averages the two wheels' accumulated absolute differences between joint rotation times configured radius and longitudinal wheel-center travel. This estimates rolling mismatch, not direct contact slip.
- Each run starts from the model's own pose and drive targets after a quiet phase in the air, so runs do not depend on each other; built-in PhysX 4 gives bit-identical rows across runs and processes.
- Columns include step time, falls, maximum pelvis tilt and fall time, pelvis drift, foot slip, joint error, landing acceleration and penetration, and step response (settle time, overshoot, steady-state error).
- Other arguments after `--`: `-benchIterations`, `-benchStandSeconds`, `-benchModel`, `-benchDumpState` (per-body state at the start of `stand` runs, to find where runs diverge) and the diagnostic switches listed at the top of `PhysicsBenchmark.cs`.
- The editor must be closed (exclusive project access); the generated world and the backend switch live only for the duration of the script.

#!/bin/bash
# Copyright (c) 2026 LG Electronics Inc.
#
# SPDX-License-Identifier: MIT
#
# Physics benchmark of an articulated robot (default CLOiD_B7) on every selected physics backend.
# Each run starts the editor in batch mode, loads a generated world through the normal pipeline and lets
# PhysicsBenchmark (Assets/Scripts/Tools/Benchmark) write one CSV per backend into the output directory.
#
# Usage: scripts/run-physics-benchmark.sh [options] [-- extra Unity/benchmark arguments]
#   --backends physx5,physx4[,physx4ref]  backends to run (default physx5,physx4)
#   --robots N[,N...]                     robot counts; one world (and run) per count (default 1)
#   --model NAME                          model to include from CLOISIM_MODEL_PATH (default CLOiD_B7)
#   --max-step-size SECONDS               set SDF physics max_step_size (default: omit)
#   --out DIR                             output directory (default Logs/Benchmark)
#   --set KEY=VALUE                       override m_KEY in DynamicsManager.asset for the runs (repeatable),
#                                         e.g. --set SolverType=0 --set DefaultContactOffset=0.01
# Extra arguments go to PhysicsBenchmark, e.g. -- -benchScenarios stand -benchDts 0.01,0.002
#
# Environment: UNITY_EDITOR, CLOISIM_MODEL_PATH (default: ../cloi_resources next to this repository),
#              BENCH_TIMEOUT (seconds per run, default 3600).

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
UNITY_VERSION="$(sed -n 's/^m_EditorVersion: //p' "${PROJECT_ROOT}/ProjectSettings/ProjectVersion.txt")"
UNITY_EDITOR="${UNITY_EDITOR:-${HOME}/Unity/Hub/Editor/${UNITY_VERSION}/Editor/Unity}"
DYNAMICS_ASSET="${PROJECT_ROOT}/ProjectSettings/DynamicsManager.asset"

BACKENDS="physx5,physx4"
ROBOTS="1"
MODEL="CLOiD_B7"
MAX_STEP_SIZE=""
OUT_DIR="${PROJECT_ROOT}/Logs/Benchmark"
EXTRA_ARGS=()
OVERRIDES=()

while [[ $# -gt 0 ]]; do
  case "$1" in
    --backends) BACKENDS="$2"; shift 2 ;;
    --robots) ROBOTS="$2"; shift 2 ;;
    --model) MODEL="$2"; shift 2 ;;
    --max-step-size)
      MAX_STEP_SIZE="$2"
      if ! [[ "${MAX_STEP_SIZE}" =~ ^[0-9]+([.][0-9]+)?$ && "${MAX_STEP_SIZE}" =~ [1-9] ]]; then
        echo "Expected positive decimal seconds for --max-step-size" >&2
        exit 1
      fi
      shift 2 ;;
    --out) OUT_DIR="$2"; shift 2 ;;
    --set) OVERRIDES+=("$2"); shift 2 ;;
    --) shift; EXTRA_ARGS=("$@"); break ;;
    *) echo "unknown option: $1" >&2; exit 1 ;;
  esac
done

if [[ ! -x "${UNITY_EDITOR}" ]]; then
  echo "Unity editor not found: ${UNITY_EDITOR} (set UNITY_EDITOR)" >&2
  exit 1
fi

backend_id() {
  case "$1" in
    physx5) echo 1280329781 ;;     # 0x4C504835, com.lge-ros2.physics-backend.physx5
    physx4) echo 4072204805 ;;     # Unity built-in PhysX 4
    physx4ref) echo 1280333876 ;;  # 0x4C505834, PhysX 4.1 build of the same backend glue (development only)
    *) echo "unknown backend: $1" >&2; return 1 ;;
  esac
}

MODEL_PATH="${CLOISIM_MODEL_PATH:-$(cd "${PROJECT_ROOT}/.." && pwd)/cloi_resources}"
WORK_DIR="$(mktemp -d "${TMPDIR:-/tmp}/cloisim-bench.XXXXXX")"
mkdir -p "${OUT_DIR}"

ORIGINAL_ID="$(sed -n 's/^\s*m_CurrentBackendId: //p' "${DYNAMICS_ASSET}")"
cp "${DYNAMICS_ASSET}" "${WORK_DIR}/DynamicsManager.asset.orig"
restore() {
  cp "${WORK_DIR}/DynamicsManager.asset.orig" "${DYNAMICS_ASSET}"
  rm -rf "${WORK_DIR}"
}
trap restore EXIT

# A floor plane at z = 0 and N robots 2.5 m apart; PhysicsBenchmark puts every robot onto the floor itself.
write_world() {
  local count="$1" file="$2"
  {
    echo '<?xml version="1.0"?>'
    echo '<sdf version="1.7">'
    echo '  <world name="physics_benchmark">'
    echo '    <gravity>0 0 -9.81</gravity>'
    if [[ -n "${MAX_STEP_SIZE}" ]]; then
      echo "    <physics name=\"bench\" type=\"ode\"><max_step_size>${MAX_STEP_SIZE}</max_step_size></physics>"
    fi
    echo '    <model name="ground_plane"><static>true</static><link name="link"><collision name="collision">'
    echo '      <geometry><plane><normal>0 0 1</normal><size>200 200</size></plane></geometry>'
    echo '      <surface><friction><ode><mu>1.0</mu><mu2>1.0</mu2></ode></friction></surface>'
    echo '    </collision></link></model>'
    for ((i = 0; i < count; i++)); do
      echo "    <include><uri>model://${MODEL}</uri><name>${MODEL}_${i}</name><pose>$((i / 4 * 3)) $((i % 4 * 3)) 1.5 0 0 0</pose></include>"
    done
    echo '  </world>'
    echo '</sdf>'
  } > "${file}"
}

status=0
IFS=',' read -r -a backend_list <<< "${BACKENDS}"
IFS=',' read -r -a robot_list <<< "${ROBOTS}"
for backend in "${backend_list[@]}"; do
  id="$(backend_id "${backend}")"
  if [[ "${backend}" == "physx4ref" && ! -e "${PROJECT_ROOT}/Assets/Plugins/PhysX4RefBackend" ]]; then
    echo "skip physx4ref: Assets/Plugins/PhysX4RefBackend is not installed (see unity-physics-backends README)"
    continue
  fi
  sed -i "s/^\(\s*m_CurrentBackendId: \).*/\1${id}/" "${DYNAMICS_ASSET}"
  for override in "${OVERRIDES[@]}"; do
    key="${override%%=*}"
    if ! grep -q "^\s*m_${key}: " "${DYNAMICS_ASSET}"; then
      echo "unknown DynamicsManager setting: m_${key}" >&2
      exit 1
    fi
    sed -i "s/^\(\s*m_${key}: \).*/\1${override#*=}/" "${DYNAMICS_ASSET}"
  done

  for count in "${robot_list[@]}"; do
    world="bench_${MODEL}_${count}.world"
    write_world "${count}" "${WORK_DIR}/${world}"
    log="${OUT_DIR}/unity_${backend}_${count}.log"
    echo "== ${backend} (id ${id}), ${count} robot(s) -> ${log}"
    set +e
    # No -nographics: Main refuses to load a world without AsyncGPUReadback support.
    CLOISIM_WORLD_PATH="${WORK_DIR}" \
    CLOISIM_MODEL_PATH="${MODEL_PATH}" \
    CLOISIM_SERVICE_PORT="$((20000 + RANDOM % 20000))" \
    timeout "${BENCH_TIMEOUT:-3600}" "${UNITY_EDITOR}" -batchmode -projectPath "${PROJECT_ROOT}" \
      -executeMethod CLOiSim.Benchmarks.PhysicsBenchmarkRunner.Run -logFile "${log}" \
      -world "${world}" -benchWorldDir "${WORK_DIR}" -physicsBenchmark "${OUT_DIR}" -benchModel "${MODEL}" -benchTag "${backend}_n${count}" \
      "${EXTRA_ARGS[@]}"
    code=$?
    set -e
    if [[ ${code} -ne 0 ]]; then
      echo "   failed with exit code ${code} (see ${log})" >&2
      status=1
    fi
  done
done

echo "backend restored to m_CurrentBackendId ${ORIGINAL_ID}; results in ${OUT_DIR}"
exit ${status}

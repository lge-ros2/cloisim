#!/bin/bash

# ---------------------------------------------------------------------------
# Optional environment variables
# Uncomment a line to override; the values shown are the built-in defaults.
# Required resource paths (CLOISIM_FILES_PATH, CLOISIM_MODEL_PATH,
# CLOISIM_WORLD_PATH) must be exported before running this script.
# ---------------------------------------------------------------------------
# WebSocket service port (moves to the next free port if busy)
# export CLOISIM_SERVICE_PORT=8080
# Graphics quality preset 0-4 (3 = Very High)
# export CLOISIM_QUALITY=3
# Unified Ray Tracing backend: compute | hardware | auto (default: compute on Linux/Vulkan)
# export CLOISIM_URT_BACKEND=compute
# Main-thread time per frame while loading, in ms
# export CLOISIM_LOAD_FRAME_BUDGET_MS=33
# Mesh parse worker threads (default: CPU cores / 2)
# export CLOISIM_MESH_PARSE_JOBS=4
# Concurrent V-HACD decompositions (default: CPU cores / 2, clamped to 2-4)
# export CLOISIM_VHACD_JOBS=4
# V-HACD voxel resolution and max hulls per mesh (changing them invalidates the cache)
# export CLOISIM_VHACD_RESOLUTION=100000
# export CLOISIM_VHACD_MAX_HULLS=32
# V-HACD disk cache: set 0 to disable; directory defaults to ${XDG_CACHE_HOME:-~/.cache}/cloisim/vhacd
# export CLOISIM_VHACD_CACHE=1
# export CLOISIM_VHACD_CACHE_DIR=~/.cache/cloisim/vhacd
# Log every ArticulationBody during import (to locate a native crash)
# export CLOISIM_AB_DEBUG=1
# Set 0 to disable frequency-based PhysX 5 articulation iterations.
# export CLOISIM_PHYSX_AUTO_ITERATIONS=0
# Set 0 to ignore explicit SDF contact stiffness and damping on PhysX 5.
# export CLOISIM_PHYSX_COMPLIANT_CONTACT=0

GenerateCompletion()
{
  cat << 'COMPLETION_EOF'
_cloisim_run_completion()
{
  local cur prev opts
  COMPREPLY=()
  cur="${COMP_WORDS[COMP_CWORD]}"
  prev="${COMP_WORDS[COMP_CWORD-1]}"
  opts="--headless --world --capture-screen --install-completion -h -w -c"

  case "${prev}" in
    --world|-w)
      local world_files=""
      IFS=':' read -ra ADDR <<< "${CLOISIM_WORLD_PATH}"
      for dir in "${ADDR[@]}"; do
        if [[ -d "${dir}" ]]; then
          for file in "${dir}"/*.world; do
            if [[ -f "${file}" ]]; then
              world_files+="$(basename "${file}") "
            fi
          done
        fi
      done
      COMPREPLY=( $(compgen -W "${world_files}" -- "${cur}") )
      return 0
      ;;
    *)
      ;;
  esac

  if [[ "${cur}" == -* ]]; then
    COMPREPLY=( $(compgen -W "${opts}" -- "${cur}") )
    return 0
  fi

  local world_files=""
  IFS=':' read -ra ADDR <<< "${CLOISIM_WORLD_PATH}"
  for dir in "${ADDR[@]}"; do
    if [[ -d "${dir}" ]]; then
      for file in "${dir}"/*.world; do
        if [[ -f "${file}" ]]; then
          world_files+="$(basename "${file}") "
        fi
      done
    fi
  done
  COMPREPLY=( $(compgen -W "${world_files}" -- "${cur}") )
}

complete -F _cloisim_run_completion ./run.sh
complete -F _cloisim_run_completion run.sh
COMPLETION_EOF
}

InstallCompletion()
{
  local COMP_DIR="${HOME}/.local/share/bash-completion/completions"
  local COMP_FILE="${COMP_DIR}/run.sh"

  mkdir -p "${COMP_DIR}"
  GenerateCompletion > "${COMP_FILE}"

  echo "Bash completion installed to ${COMP_FILE}"
  echo "Open a new terminal to enable auto-completion."
}

ShowEnvironmentHelp()
{
  echo ""
  echo "Please set environment path before run the simulation."
  echo "  export CLOISIM_FILES_PATH=/home/Unity/cloisim/materials"
  echo "  export CLOISIM_MODEL_PATH=/home/Unity/cloisim/resource/models"
  echo "  export CLOISIM_WORLD_PATH=/home/Unity/cloisim/resource/worlds"
  echo ""
  echo "Multiple paths are separated by ':'"
  echo "  ex) export CLOISIM_MODEL_PATH=/A/B/models:/A/C/models:/models"
  echo ""
  echo "Optional variables are listed at the top of run.sh and in README.md."
  echo ""
}

PrintWorldList()
{
  echo -e "\n\n<Possible all world list in CLOISIM_WORLD_PATH>\n"

  IFS=':'
  read -ra newarr <<< "$CLOISIM_WORLD_PATH"

  for val in "${newarr[@]}";
  do
    echo "[$val]"
    for file in "$val"/*.world; do
      if [ -f "$file" ]; then
        echo " -> `basename $file`"
      fi
    done
  done
}

WorldValidationCheck()
{
  local targetWorldFilename=$1
  # echo "WorldValidationCheck=$1"

  IFS=':'
  read -ra newarr <<< "$CLOISIM_WORLD_PATH"

  for val in "${newarr[@]}";
  do
    for file in "$val"/*.world; do
      # echo $file
      if [[ "$targetWorldFilename" == `basename $file` ]]; then
        # echo " -> $targetWorldFilename exist"
        true
        return
      fi
    done
  done

  # echo " '$targetWorldFilename' NOT exist!! check path or world file name"
  false
  return
}

InstallApps()
{
  local APPS=( "$@" )

  for APP in "${APPS[@]}"; do
    if ! ( dpkg -l | grep -q $APP ); then
      sudo apt update -y -qq
      sudo apt install -y -qq $APP
      if [ $? -eq 0 ]; then
        echo " => $APP has been successfully installed."
      else
        echo "Failed to install [$APP]."
      fi
    # else
    #   echo "$APP is installed."
    fi
  done
}

PreflightCheck()
{
  # Fail fast if the bundled assimp lib is missing any shared library dependency.
  local lib="./CLOiSim_Data/Plugins/x86_64/libassimp.so"
  [[ -f "$lib" ]] || return 0

  local missing
  missing=$(ldd "$lib" 2>/dev/null | grep -i "not found")
  if [[ -n "$missing" ]]; then
    echo ""
    echo "[Preflight] ERROR: missing shared libraries for $lib:"
    echo "$missing" | sed 's/^/            /'
    echo ""
    return 1
  fi

  return 0
}

if [ -z "$CLOISIM_WORLD_PATH" ]; then
  echo "  'CLOISIM_WORLD_PATH' is empty"
  ShowEnvironmentHelp
elif [ -z "$CLOISIM_MODEL_PATH" ]; then
  echo "  'CLOISIM_MODEL_PATH' is empty"
  ShowEnvironmentHelp
elif [ -z "$CLOISIM_FILES_PATH" ]; then
  echo "  'CLOISIM_FILES_PATH' is empty"
  ShowEnvironmentHelp
fi

echo "[Environments for CLOiSim]"
echo " CLOISIM_WORLD_PATH=$CLOISIM_WORLD_PATH"
echo " CLOISIM_MODEL_PATH=$CLOISIM_MODEL_PATH"
echo " CLOISIM_FILES_PATH=$CLOISIM_FILES_PATH"
# Show the optional variables (see the top of this file) that are set.
for name in CLOISIM_SERVICE_PORT CLOISIM_QUALITY CLOISIM_URT_BACKEND \
            CLOISIM_LOAD_FRAME_BUDGET_MS CLOISIM_MESH_PARSE_JOBS \
            CLOISIM_VHACD_JOBS CLOISIM_VHACD_RESOLUTION CLOISIM_VHACD_MAX_HULLS \
            CLOISIM_VHACD_CACHE CLOISIM_VHACD_CACHE_DIR CLOISIM_AB_DEBUG \
            CLOISIM_PHYSX_AUTO_ITERATIONS CLOISIM_PHYSX_COMPLIANT_CONTACT; do
  if [ -n "${!name}" ]; then
    echo " ${name}=${!name}"
  fi
done
echo ""

CollectCrashDump()
{
  local EXIT_CODE=$1
  local TIMESTAMP
  TIMESTAMP=$(date '+%Y%m%d_%H%M%S')
  local DUMP_DIR="./CrashDumps/crash_shell_${TIMESTAMP}"

  echo ""
  echo "========================================"
  echo " CLOiSim exited with code: ${EXIT_CODE}"
  echo " Collecting crash dump..."
  echo "========================================"

  mkdir -p "${DUMP_DIR}"

  # 1. Copy Unity CrashDumps (generated by CrashReporter.cs)
  if [[ -d "./CrashDumps" ]]; then
    for d in ./CrashDumps/crash_2*; do
      if [[ -d "$d" && "$d" != "${DUMP_DIR}" ]]; then
        cp -r "$d" "${DUMP_DIR}/$(basename "$d")"
      fi
    done
  fi

  # 2. Collect core dump if available
  local CORE_FILE
  CORE_FILE=$(find . -maxdepth 1 -name 'core*' -newer ./CLOiSim.x86_64 -type f 2>/dev/null | head -1)
  if [[ -n "${CORE_FILE}" ]]; then
    mv "${CORE_FILE}" "${DUMP_DIR}/"
  fi

  # 3. Copy Player.log — native fatal signals (SIGSEGV etc.) are handled by
  # Unity's own crash handler before any managed code (CrashReporter.cs) can
  # react, so this shell-side copy is the only reliable way to capture the
  # native stack trace Unity prints to the log on those crashes.
  local PLAYER_LOG="${HOME}/.config/unity3d/LGE.RoboticsPlatform/CLOiSim/Player.log"
  if [[ -f "${PLAYER_LOG}" ]]; then
    cp "${PLAYER_LOG}" "${DUMP_DIR}/"
  fi

  # 4. Save environment and system info
  {
    echo "Exit Code         : ${EXIT_CODE}"
    echo "Crash Time        : $(date '+%Y-%m-%d %H:%M:%S')"
    echo "World File        : ${targetWorld}"
    echo "Headless          : ${enableHeadless}"
    echo "OS                : $(uname -a)"
    echo "GPU               : $(lspci 2>/dev/null | grep -i vga || echo 'N/A')"
    echo "CLOISIM_FILES_PATH: ${CLOISIM_FILES_PATH}"
    echo "CLOISIM_MODEL_PATH: ${CLOISIM_MODEL_PATH}"
    echo "CLOISIM_WORLD_PATH: ${CLOISIM_WORLD_PATH}"
    echo ""
    echo "[All CLOISIM_* variables]"
    env | grep '^CLOISIM_' | sort
  } > "${DUMP_DIR}/env_info.txt"

  # 5. Package into tar.gz
  local ARCHIVE="./CrashDumps/crash_${TIMESTAMP}.tar.gz"
  tar -czf "${ARCHIVE}" -C "./CrashDumps" "crash_shell_${TIMESTAMP}"

  echo ""
  echo " Crash dump saved: ${ARCHIVE}"
  echo " Dump directory  : ${DUMP_DIR}"
  echo "========================================"
}

targetWorld=""
enableHeadless=false
captureScreen=false

while [[ $# -gt 0 ]]; do
  case "$1" in
    -h|--headless)
      echo "Option --headless was specified!!"
      enableHeadless=true
      shift ;;
    -w|--world)
      if [[ -n $2 && $2 != -* ]]; then
        echo "Option --world has value: $2"
        targetWorld=$2
        shift 2
      else
        echo "world file required"
        PrintWorldList
        exit 1
      fi ;;
    -c|--capture-screen)
      echo "Option --capture-screen was specified!!"
      captureScreen=true
      shift ;;
    --install-completion)
      InstallCompletion
      exit 0
      ;;
    *)
      if [ -z "$targetWorld" ]; then
        targetWorld=$1
        shift
      else
        echo "Unknown option: $1"
        echo "Possible options: -h|--headless, -w|--world, -c|--capture-screen, --install-completion"
        exit 1
      fi ;;
  esac
done

if [ -n "$targetWorld" ] && ! WorldValidationCheck "$targetWorld" ; then
  echo -e "\n Invalid world file name or World file NOT exist (falling back to world picker).\n"
  PrintWorldList
  targetWorld=""
fi

if [ -z "$targetWorld" ] && $enableHeadless ; then
  echo -e "\n Headless mode requires a valid -world file (no UI world picker available).\n"
  PrintWorldList
  exit 1
fi

if [ -z "$targetWorld" ]; then
  echo -e "\n No world specified - launching CLOiSim world picker...\n"
fi

headlessArgs=()
if $enableHeadless ; then
  headlessArgs=("-batchmode")
fi

worldArgs=()
if [ -n "$targetWorld" ]; then
  worldArgs=("-world" "$targetWorld")
fi

captureArgs=()
if $captureScreen ; then
  captureApps=("ffmpeg")
  InstallApps "${captureApps[@]}"
  captureFileName=simulation_$(date '+%Y%m%d%H%M%S')
  captureArgs=("-capture" "${captureFileName}")
fi

if ! PreflightCheck; then
  echo "Aborting: missing shared library dependencies detected."
  exit 1
fi

# Soft RLIMIT_CORE defaults to 0 on most desktops, which stops the kernel from
# ever invoking core_pattern (even if it pipes to apport) on a crash, so
# CollectCrashDump's local `core*` search below always comes up empty. Raise
# it for this process tree only (no root needed as long as the hard limit
# allows it).
ulimit -c unlimited 2>/dev/null

# VK_LOADER_DEBUG=all \
./CLOiSim.x86_64 "${headlessArgs[@]}" "${worldArgs[@]}" "${captureArgs[@]}"
CLOISIM_EXIT_CODE=$?

# 137 (SIGKILL) is the expected exit code for a normal quit: Main.OnApplicationQuit()
# deliberately calls Process.Kill() on itself for every quit path (window close, Ctrl+C,
# menu quit) to bypass Unity/Mono teardown crashes/hangs. Only treat other non-zero
# codes (e.g. 139 SIGSEGV, 134 SIGABRT) as real crashes worth dumping.
if [[ ${CLOISIM_EXIT_CODE} -eq 137 ]]; then
  echo ""
  echo "CLOiSim exited normally (code 137: expected self-kill on quit)."
elif [[ ${CLOISIM_EXIT_CODE} -ne 0 ]]; then
  CollectCrashDump ${CLOISIM_EXIT_CODE}
fi

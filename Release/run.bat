@ECHO OFF
SETLOCAL EnableDelayedExpansion

REM ---------------------------------------------------------------------------
REM Optional environment variables
REM Remove REM from a line to override; the values shown are the built-in defaults.
REM Required resource paths (CLOISIM_FILES_PATH, CLOISIM_MODEL_PATH,
REM CLOISIM_WORLD_PATH) must be set before running this script.
REM ---------------------------------------------------------------------------
REM WebSocket service port (moves to the next free port if busy)
REM SET CLOISIM_SERVICE_PORT=8080
REM Graphics quality preset 0-4 (3 = Very High)
REM SET CLOISIM_QUALITY=3
REM Unified Ray Tracing backend: compute, hardware or auto (default: auto; compute on Vulkan)
REM SET CLOISIM_URT_BACKEND=auto
REM Main-thread time per frame while loading, in ms
REM SET CLOISIM_LOAD_FRAME_BUDGET_MS=33
REM Mesh parse worker threads (default: CPU cores / 2)
REM SET CLOISIM_MESH_PARSE_JOBS=4
REM Concurrent V-HACD decompositions (default: CPU cores / 2, clamped to 2-4)
REM SET CLOISIM_VHACD_JOBS=4
REM V-HACD voxel resolution and max hulls per mesh (changing them invalidates the cache)
REM SET CLOISIM_VHACD_RESOLUTION=100000
REM SET CLOISIM_VHACD_MAX_HULLS=32
REM V-HACD disk cache: set 0 to disable; directory defaults to %LOCALAPPDATA%\cloisim\vhacd
REM SET CLOISIM_VHACD_CACHE=1
REM SET CLOISIM_VHACD_CACHE_DIR=%LOCALAPPDATA%\cloisim\vhacd
REM Log every ArticulationBody during import (to locate a native crash)
REM SET CLOISIM_AB_DEBUG=1

SET TargetWorld=
SET HeadlessArgs=
SET CaptureScreen=false

:ParseArgs
IF "%~1" == "" GOTO EndParseArgs
IF /I "%~1" == "-h" (
	ECHO Option --headless was specified!!
	SET HeadlessArgs=-batchmode
) ELSE IF /I "%~1" == "--headless" (
	ECHO Option --headless was specified!!
	SET HeadlessArgs=-batchmode
) ELSE IF /I "%~1" == "-w" (
	IF "%~2" == "" (
		ECHO world file required
		CALL :PrintWorldList
		EXIT /B 1
	)
	ECHO Option --world has value: %~2
	SET TargetWorld=%~2
	SHIFT
) ELSE IF /I "%~1" == "--world" (
	IF "%~2" == "" (
		ECHO world file required
		CALL :PrintWorldList
		EXIT /B 1
	)
	ECHO Option --world has value: %~2
	SET TargetWorld=%~2
	SHIFT
) ELSE IF /I "%~1" == "-c" (
	ECHO Option --capture-screen was specified!!
	SET CaptureScreen=true
) ELSE IF /I "%~1" == "--capture-screen" (
	ECHO Option --capture-screen was specified!!
	SET CaptureScreen=true
) ELSE IF /I "%~1" == "--install-completion" (
	CALL :InstallCompletion
	EXIT /B 0
) ELSE IF "%TargetWorld%" == "" (
	SET TargetWorld=%~1
) ELSE (
	ECHO Unknown option: %~1
	ECHO Possible options: -h^|--headless, -w^|--world, -c^|--capture-screen, --install-completion
	EXIT /B 1
)
SHIFT
GOTO ParseArgs

:EndParseArgs

IF NOT DEFINED CLOISIM_WORLD_PATH (
	ECHO.
	ECHO   'CLOISIM_WORLD_PATH' is empty
	CALL :ShowEnvironmentHelp
) ELSE IF NOT DEFINED CLOISIM_MODEL_PATH (
	ECHO.
	ECHO   'CLOISIM_MODEL_PATH' is empty
	CALL :ShowEnvironmentHelp
) ELSE IF NOT DEFINED CLOISIM_FILES_PATH (
	ECHO.
	ECHO   'CLOISIM_FILES_PATH' is empty
	CALL :ShowEnvironmentHelp
)

ECHO [Environments for CLOiSim]
ECHO  CLOISIM_WORLD_PATH=%CLOISIM_WORLD_PATH%
ECHO  CLOISIM_MODEL_PATH=%CLOISIM_MODEL_PATH%
ECHO  CLOISIM_FILES_PATH=%CLOISIM_FILES_PATH%
REM Show the optional variables (see the top of this file) that are set.
FOR %%V IN (CLOISIM_SERVICE_PORT CLOISIM_QUALITY CLOISIM_URT_BACKEND CLOISIM_LOAD_FRAME_BUDGET_MS CLOISIM_MESH_PARSE_JOBS CLOISIM_VHACD_JOBS CLOISIM_VHACD_RESOLUTION CLOISIM_VHACD_MAX_HULLS CLOISIM_VHACD_CACHE CLOISIM_VHACD_CACHE_DIR CLOISIM_AB_DEBUG) DO (
	IF DEFINED %%V ECHO  %%V=!%%V!
)
ECHO.

IF NOT "%TargetWorld%" == "" (
	CALL :WorldValidationCheck "!TargetWorld!"
	IF !ERRORLEVEL! NEQ 0 (
		ECHO.
		ECHO  Invalid world file name or World file NOT exist ^(falling back to world picker^).
		CALL :PrintWorldList
		SET TargetWorld=
	)
)

IF "%TargetWorld%" == "" (
	IF /I "%HeadlessArgs%" == "-batchmode" (
		ECHO.
		ECHO  Headless mode requires a valid -world file ^(no UI world picker available^).
		CALL :PrintWorldList
		EXIT /B 1
	) ELSE (
		ECHO.
		ECHO  No world specified - launching CLOiSim world picker...
		ECHO      ex^) run.bat lg_seocho.world
		ECHO      ex^) run.bat --world lg_seocho.world
		ECHO      ex^) run.bat --headless --world empty.world --capture-screen
		ECHO.
		ECHO  Install PowerShell auto-completion ^(one-time^):
		ECHO      run.bat --install-completion
		CALL :PrintWorldList
	)
)

SET WorldArgs=
IF NOT "%TargetWorld%" == "" SET WorldArgs=-world !TargetWorld!

SET CaptureArgs=
IF "!CaptureScreen!" == "true" (
	WHERE ffmpeg >NUL 2>&1
	IF !ERRORLEVEL! NEQ 0 (
		ECHO WARNING: ffmpeg is not installed. Screen capture may not work.
	)
	FOR /F %%T IN ('powershell -NoProfile -Command "Get-Date -Format yyyyMMddHHmmss"') DO SET CAPTURE_TS=%%T
	SET CaptureArgs=-capture simulation_!CAPTURE_TS!
)

CLOiSim.exe !HeadlessArgs! !WorldArgs! !CaptureArgs!
SET CLOISIM_EXIT_CODE=!ERRORLEVEL!

REM -1 is the expected exit code for a normal quit: Main.OnApplicationQuit() deliberately
REM calls Process.Kill() on itself for every quit path (window close, Ctrl+C, menu quit)
REM to bypass Unity/Mono teardown crashes/hangs. On Windows, Kill() terminates via
REM TerminateProcess(handle, -1), so ERRORLEVEL comes back as -1, not 0.
IF !CLOISIM_EXIT_CODE! EQU -1 (
	ECHO.
	ECHO CLOiSim exited normally ^(code -1: expected self-kill on quit^).
) ELSE IF !CLOISIM_EXIT_CODE! NEQ 0 (
	CALL :CollectCrashDump !CLOISIM_EXIT_CODE!
)

EXIT /B %ERRORLEVEL%

:CollectCrashDump
	SETLOCAL
	SET EXIT_CODE=%~1
	REM Use PowerShell for locale-independent timestamp
	FOR /F %%I IN ('powershell -NoProfile -Command "Get-Date -Format yyyyMMdd_HHmmss"') DO SET TIMESTAMP=%%I
	IF "!TIMESTAMP!"=="" SET TIMESTAMP=unknown
	SET DUMP_DIR=CrashDumps\crash_shell_%TIMESTAMP%

	ECHO.
	ECHO ========================================
	ECHO  CLOiSim exited with code: %EXIT_CODE%
	ECHO  Collecting crash dump...
	ECHO ========================================

	IF NOT EXIST "%DUMP_DIR%" MKDIR "%DUMP_DIR%"

	REM 1. Copy Unity CrashDumps (generated by CrashReporter.cs)
	IF EXIST "CrashDumps" (
		FOR /D %%D IN (CrashDumps\crash_2*) DO (
			IF /I NOT "%%D"=="%DUMP_DIR%" (
				XCOPY "%%D" "%DUMP_DIR%\%%~nxD\" /E /I /Q >NUL 2>&1
			)
		)
	)

	REM 2. Copy Player.log -- native fatal signals are handled by Unity's own crash
	REM handler before any managed code (CrashReporter.cs) can react, so this
	REM shell-side copy is the only reliable way to capture the native stack trace
	REM Unity prints to the log on those crashes.
	SET PLAYER_LOG=%USERPROFILE%\AppData\LocalLow\LGE.RoboticsPlatform\CLOiSim\Player.log
	IF EXIST "%PLAYER_LOG%" (
		COPY /Y "%PLAYER_LOG%" "%DUMP_DIR%\" >NUL 2>&1
	)

	REM 3. Save environment and system info
	(
		ECHO Exit Code         : %EXIT_CODE%
		ECHO Crash Time        : %DATE% %TIME%
		ECHO World File        : %TargetWorld%
		ECHO Headless          : %HeadlessArgs%
		ECHO OS                : %OS%
		ECHO Computer          : %COMPUTERNAME%
		ECHO Processor         : %PROCESSOR_IDENTIFIER%
		ECHO CLOISIM_FILES_PATH: %CLOISIM_FILES_PATH%
		ECHO CLOISIM_MODEL_PATH: %CLOISIM_MODEL_PATH%
		ECHO CLOISIM_WORLD_PATH: %CLOISIM_WORLD_PATH%
		ECHO.
		ECHO [All CLOISIM_* variables]
		SET CLOISIM_ 2>NUL
	) > "%DUMP_DIR%\env_info.txt"

	REM 4. Package into zip if PowerShell available
	WHERE powershell >NUL 2>&1
	IF !ERRORLEVEL! EQU 0 (
		SET ARCHIVE=CrashDumps\crash_%TIMESTAMP%.zip
		powershell -NoProfile -Command "Compress-Archive -Path '%DUMP_DIR%' -DestinationPath '!ARCHIVE!' -Force"
		ECHO.
		ECHO  Crash dump saved: !ARCHIVE!
	)

	ECHO  Dump directory  : %DUMP_DIR%
	ECHO ========================================
	ENDLOCAL
EXIT /B 0

:InstallCompletion
	WHERE powershell >NUL 2>&1
	IF !ERRORLEVEL! NEQ 0 (
		ECHO PowerShell is required for auto-completion support.
		EXIT /B 1
	)

	powershell -NoProfile -ExecutionPolicy Bypass -Command ^
	"$compDir = Join-Path $env:LOCALAPPDATA 'CLOiSim'; " ^
	"New-Item -ItemType Directory -Force -Path $compDir | Out-Null; " ^
	"$compFile = Join-Path $compDir 'completion.ps1'; " ^
	"@'" ^
	"" ^
	"Register-ArgumentCompleter -Native -CommandName 'run.bat' -ScriptBlock {" ^
	"    param($wordToComplete, $commandAst, $cursorPosition)" ^
	"    $opts = @('--headless', '--world', '--capture-screen', '--install-completion', '-h', '-w', '-c')" ^
	"    $tokens = $commandAst.ToString() -split '\s+'" ^
	"    $prev = if ($tokens.Count -ge 2) { $tokens[-1] } else { '' }" ^
	"    if ($prev -eq '--world' -or $prev -eq '-w') {" ^
	"        $worldPath = $env:CLOISIM_WORLD_PATH" ^
	"        if ($worldPath) {" ^
	"            foreach ($dir in $worldPath -split ';') {" ^
	"                if (Test-Path $dir) {" ^
	"                    Get-ChildItem -Path $dir -Filter '*.world' -File | ForEach-Object {" ^
	"                        [System.Management.Automation.CompletionResult]::new($_.Name, $_.Name, 'ParameterValue', $_.Name)" ^
	"                    }" ^
	"                }" ^
	"            }" ^
	"        }" ^
	"    } elseif ($wordToComplete.StartsWith('-')) {" ^
	"        $opts | Where-Object { $_ -like \"$wordToComplete*\" } | ForEach-Object {" ^
	"            [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterName', $_)" ^
	"        }" ^
	"    } else {" ^
	"        $worldPath = $env:CLOISIM_WORLD_PATH" ^
	"        if ($worldPath) {" ^
	"            foreach ($dir in $worldPath -split ';') {" ^
	"                if (Test-Path $dir) {" ^
	"                    Get-ChildItem -Path $dir -Filter '*.world' -File | ForEach-Object {" ^
	"                        [System.Management.Automation.CompletionResult]::new($_.Name, $_.Name, 'ParameterValue', $_.Name)" ^
	"                    }" ^
	"                }" ^
	"            }" ^
	"        }" ^
	"    }" ^
	"}" ^
	"" ^
	"'@ | Set-Content -Path $compFile -Encoding UTF8; " ^
	"$profileDir = Split-Path $PROFILE -Parent; " ^
	"if (!(Test-Path $profileDir)) { New-Item -ItemType Directory -Force -Path $profileDir | Out-Null }; " ^
	"if (!(Test-Path $PROFILE)) { New-Item -ItemType File -Force -Path $PROFILE | Out-Null }; " ^
	"$sourceLine = \". '$compFile'\"; " ^
	"$content = Get-Content $PROFILE -Raw -ErrorAction SilentlyContinue; " ^
	"if (!$content -or !$content.Contains($sourceLine)) { Add-Content -Path $PROFILE -Value \"`n$sourceLine\" }; " ^
	"Write-Host 'PowerShell completion installed to:' $compFile; " ^
	"Write-Host 'Added to PowerShell profile:' $PROFILE; " ^
	"Write-Host 'Open a new PowerShell terminal to enable auto-completion.'"

	ECHO.
	ECHO NOTE: Auto-completion only works in PowerShell, not in cmd.exe.
EXIT /B 0

:ShowEnvironmentHelp
	ECHO.
	ECHO Please set environment path before run the simulation.
	ECHO.
	ECHO   SET CLOISIM_FILES_PATH=C:\Unity\cloisim\materials
	ECHO   SET CLOISIM_MODEL_PATH=C:\Unity\cloisim\resource\models
	ECHO   SET CLOISIM_WORLD_PATH=C:\Unity\cloisim\resource\worlds
	ECHO.
	ECHO Multiple path supports only for 'CLOISIM_MODEL_PATH'
	ECHO   ex^) SET CLOISIM_MODEL_PATH=C:\A\B\models;C:\A\B\models;C:\models
	ECHO.
EXIT /B 0

:PrintWorldList
	ECHO.
	ECHO.
	ECHO ^<Possible all world list in CLOISIM_WORLD_PATH^>
	ECHO.
	IF NOT DEFINED CLOISIM_WORLD_PATH EXIT /B 0
	SET "REMAINING=%CLOISIM_WORLD_PATH%"
:PrintWorldListLoop
	IF "!REMAINING!" == "" EXIT /B 0
	FOR /F "tokens=1* delims=;" %%A IN ("!REMAINING!") DO (
		SET "WORLD_DIR=%%A"
		SET "REMAINING=%%B"
	)
	ECHO [!WORLD_DIR!]
	IF EXIST "!WORLD_DIR!" (
		FOR %%F IN ("!WORLD_DIR!\*.world") DO (
			ECHO  -^> %%~nxF
		)
	)
	IF DEFINED REMAINING GOTO PrintWorldListLoop
EXIT /B 0

:WorldValidationCheck
	SETLOCAL
	SET "CHECK_WORLD=%~1"
	IF NOT DEFINED CLOISIM_WORLD_PATH (
		ENDLOCAL
		EXIT /B 1
	)
	SET "REMAINING=%CLOISIM_WORLD_PATH%"
:WorldValidationLoop
	IF "!REMAINING!" == "" (
		ENDLOCAL
		EXIT /B 1
	)
	FOR /F "tokens=1* delims=;" %%A IN ("!REMAINING!") DO (
		SET "WORLD_DIR=%%A"
		SET "REMAINING=%%B"
	)
	IF EXIST "!WORLD_DIR!\!CHECK_WORLD!" (
		ENDLOCAL
		EXIT /B 0
	)
	GOTO WorldValidationLoop
EXIT /B 0
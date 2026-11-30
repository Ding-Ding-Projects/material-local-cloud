@echo off
setlocal
set "HERE=%~dp0"
cd /d "%HERE%"
rem Options: /s or --silent (also SILENT=1) never waits for a prompt; --run starts the desktop app afterwards.
set "SILENT_MODE="
set "RUN_AFTER="
set "PS_ARGS="
if /i "%SILENT%"=="1" set "SILENT_MODE=1"
:parse
if "%~1"=="" goto parsed
if /i "%~1"=="/s" (set "SILENT_MODE=1") else if /i "%~1"=="--silent" (set "SILENT_MODE=1") else if /i "%~1"=="--run" (set "RUN_AFTER=1") else (set PS_ARGS=%PS_ARGS% %1)
shift
goto parse
:parsed
if defined SILENT_MODE (set "DEP_FLAG=--silent") else (set "DEP_FLAG=")
call "%HERE%download-dependencies.bat" %DEP_FLAG%
if errorlevel 1 exit /b %errorlevel%
set /p BUILD_NODE=<"%HERE%.tools\node-path.txt"
if exist "%HERE%scripts\check-vocabulary.mjs" (
  "%BUILD_NODE%" "%HERE%scripts\check-vocabulary.mjs"
  if errorlevel 1 exit /b %errorlevel%
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%HERE%build\publish.ps1"%PS_ARGS%
if errorlevel 1 exit /b %errorlevel%
if defined RUN_AFTER (
  if exist "%HERE%out\publish\MaterialLocalCloud.exe" (
    start "" "%HERE%out\publish\MaterialLocalCloud.exe"
  ) else (
    echo The desktop app is not part of this source yet, so there is nothing to run. 1>&2
    exit /b 3
  )
)
exit /b 0

@echo off
setlocal enabledelayedexpansion
cd /d "%~dp0"
rem Same options as build.bat. Only -Version is forwarded to the packaging step.
set "PACK_ARGS="
set "PREVIOUS="
for %%A in (%*) do (
  if /i "!PREVIOUS!"=="-Version" set "PACK_ARGS=-Version %%~A"
  set "PREVIOUS=%%~A"
)
call "%~dp0build.bat" %*
if errorlevel 1 exit /b %errorlevel%
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build\package.ps1" %PACK_ARGS%
if errorlevel 1 exit /b %errorlevel%
exit /b 0

@echo off
setlocal
set "FLAGS="
for %%A in (%*) do (
  if /i "%%~A"=="--silent" set "FLAGS=-Silent"
  if /i "%%~A"=="/s" set "FLAGS=-Silent"
  if /i "%%~A"=="-Silent" set "FLAGS=-Silent"
)
if /i "%SILENT%"=="1" set "FLAGS=-Silent"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build\bootstrap.ps1" %FLAGS%
exit /b %errorlevel%

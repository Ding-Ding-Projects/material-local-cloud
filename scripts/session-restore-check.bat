@echo off
rem Proves that a session survives an abrupt end. Run it on a hidden desktop, never the real profile.
rem   scripts\session-restore-check.bat <built folder holding MaterialLocalCloud.exe> <work folder>
rem Phase 1 opens four tabs, saves a draft and kills its own process. Phase 2 starts again on the same profile and compares.
set EXE=%~1\MaterialLocalCloud.exe
set WORK=%~2
if not exist "%EXE%" (echo FAIL: %EXE% not found & exit /b 2)
if exist "%WORK%" rmdir /s /q "%WORK%"
mkdir "%WORK%"
"%EXE%" --profile "%WORK%\profile" --engine-data "%WORK%\engine" --session-check write "%WORK%\result.json"
if not exist "%WORK%\result.json.expected" (echo FAIL: the write phase left no expected state & exit /b 1)
"%EXE%" --profile "%WORK%\profile" --engine-data "%WORK%\engine" --session-check verify "%WORK%\result.json"
set CODE=%ERRORLEVEL%
if "%CODE%"=="0" (echo PASS: tabs, active tab and draft survived a kill) else (echo FAIL: see %WORK%\result.json)
exit /b %CODE%

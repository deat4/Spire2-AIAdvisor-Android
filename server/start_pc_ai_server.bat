@echo off
chcp 65001 >nul
REM Set STS2_AI_MOD_DIR to your PC mods\AlphaDefectAdvisor directory if not running from inside it.
if "%STS2_AI_MOD_DIR%"=="" set "STS2_AI_MOD_DIR=%~dp0"
echo [1/2] Configuring USB adb reverse (if phone connected)...
adb reverse tcp:18765 tcp:18765 2>nul
echo [2/2] Starting Slay the Spire 2 Phone AI Server on port 18765...
python -u "%~dp0pc_ai_server.py" --mod-dir "%STS2_AI_MOD_DIR%" --port 18765
pause

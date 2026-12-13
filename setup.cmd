@echo off
chcp 65001 >nul
cd /d "%~dp0"
where py >nul 2>nul
if %errorlevel% equ 0 (
  py -3.14 scripts\setup_environment.py %*
) else (
  python scripts\setup_environment.py %*
)
if errorlevel 1 (
  echo 环境准备失败，请查看上面的第一处错误。
  pause
  exit /b 1
)
pause

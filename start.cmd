@echo off
chcp 65001 >nul
cd /d "%~dp0"
where py >nul 2>nul
if %errorlevel% equ 0 (
  py -3.14 scripts\start.py %*
) else (
  python scripts\start.py %*
)
if errorlevel 1 (
  echo 启动失败，请查看错误；请确认已完成 setup.cmd。
  pause
  exit /b 1
)

@echo off
chcp 65001 >nul
echo ============================================
echo    HoloLens 2 模型发送器
echo ============================================
echo.
echo 正在启动程序...
echo.

python model_sender.py

if errorlevel 1 (
    echo.
    echo ============================================
    echo 程序异常退出！
    echo ============================================
    echo.
    echo 请检查:
    echo 1. 是否已安装 Python 3.7+
    echo 2. 是否在正确的目录运行此脚本
    echo.
    pause
)

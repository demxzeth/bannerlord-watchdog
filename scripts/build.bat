@echo off
chcp 65001 > nul
title Сборка Bannerlord Watchdog
echo ====================================================================
echo        Сборка проекта Bannerlord Watchdog (C# .NET)
echo ====================================================================

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"

if %ERRORLEVEL% EQU 0 (
    echo.
    echo [УСПЕХ] Сборка успешно завершена! Файлы находятся в папке 'dist'.
) else (
    echo.
    echo [ОШИБКА] Во время сборки произошли ошибки.
)

echo.
pause

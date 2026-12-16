@echo off
pushd "%~dp0" || exit /b 1
where py >nul 2>nul
if errorlevel 1 (
    python -I setup_mod.py
) else (
    py -3 -I setup_mod.py
)
popd
pause

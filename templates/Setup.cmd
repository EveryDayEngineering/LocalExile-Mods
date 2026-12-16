@echo off
setlocal
pushd "%~dp0" || (
    echo Setup stopped: could not open starter folder.
    pause
    exit /b 1
)
where py >nul 2>nul
if errorlevel 1 (
    python -I setup_mod.py
) else (
    py -3 -I setup_mod.py
)
set "rc=%errorlevel%"
if "%rc%"=="9009" (
    echo.
    echo Python 3.12 was not found. Install Python 3.12 or follow the manual steps in START-HERE.txt.
)
popd
pause
exit /b %rc%

@echo off
cd /d "%~dp0" || exit /b 1
py -3 -u packaging\build_v1.py --local-uncompared --installed
set "RC=%errorlevel%"
echo Exit code: %RC%
pause
exit /b %RC%

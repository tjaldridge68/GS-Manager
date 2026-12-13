@echo off
cd /d "%~dp0"
py -3 -u packaging\build_v1.py --installed
set "RC=%errorlevel%"
echo Exit code: %RC%
pause
exit /b %RC%

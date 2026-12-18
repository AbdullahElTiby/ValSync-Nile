@ECHO OFF
REM One-click start with the recommended profile (1).
SETLOCAL
PUSHD "%~dp0"
set _arch=x86
IF "%PROCESSOR_ARCHITECTURE%"=="AMD64" (set _arch=x86_64)
IF DEFINED PROCESSOR_ARCHITEW6432 (set _arch=x86_64)

net session >nul 2>&1
IF ERRORLEVEL 1 (
    echo This script must be run as administrator.
    echo Right click - Run as administrator.
    pause
    goto end
)

CALL profiles.cmd 1
start "VALSYNC Nile" "%_arch%\goodbyedpi.exe" %GDPI_ARGS%

:end
POPD
ENDLOCAL

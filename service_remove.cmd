@ECHO OFF
net session >nul 2>&1
IF ERRORLEVEL 1 (
    echo This script must be run as administrator.
    echo Right click - Run as administrator.
    pause
    goto :eof
)
CALL :remove_service "ValSync"
CALL :remove_service "ValSync-Voice"
CALL :remove_service "WinDivert"
CALL :remove_service "WinDivert1.4"
CALL :remove_service "WinDivert14"
echo.
echo VALSYNC Nile services removed.
pause
goto :eof

:remove_service
sc query "%~1" >nul 2>&1
IF ERRORLEVEL 1 (
    echo   %~1 - not installed
    goto :eof
)
sc stop "%~1" >nul 2>&1
sc delete "%~1" >nul 2>&1
echo   %~1 - removed
goto :eof

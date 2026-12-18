@ECHO OFF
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

echo Install VALSYNC Nile as a Windows service (auto-starts with Windows).
echo Test profiles first with valsync_nile.cmd and pick the one that works on your ISP.
echo.
echo   0  None - voice only (skip website bypass)
echo   1  Recommended - fake packets + DNS
echo   2  Fixed TTL 5 fake packets + DNS
echo   3  Aggressive  - SNI split + extra fake packets + DNS
echo   4  Low TTL, no DNS redirect
echo   5  Legacy compatible mode + DNS
echo   6  Blacklist only (egypt-blacklist.txt)
echo.
set "choice=1"
set /p choice=Website profile [1]:
IF "%choice%"=="0" goto choice_ok
IF "%choice%"=="1" goto choice_ok
IF "%choice%"=="2" goto choice_ok
IF "%choice%"=="3" goto choice_ok
IF "%choice%"=="4" goto choice_ok
IF "%choice%"=="5" goto choice_ok
IF "%choice%"=="6" goto choice_ok
echo Invalid profile.
pause
goto end

:choice_ok
IF "%choice%"=="0" goto web_none
CALL profiles.cmd %choice%
IF NOT DEFINED GDPI_ARGS (
    echo Invalid profile.
    pause
    goto end
)
goto web_ready

:web_none
IF NOT "%_arch%"=="x86_64" (
    echo Nothing to install: website profile is None and voice bypass needs 64-bit Windows.
    pause
    goto end
)
echo Website profile: None (voice only)

:web_ready
IF "%choice%"=="0" goto ask_voice

REM Service binPath needs every inner quote escaped.
set "SVC_ARGS=%GDPI_ARGS:"=\"%"

sc stop "ValSync" >nul 2>&1
sc delete "ValSync" >nul 2>&1
CALL :wait_deleted "ValSync"
sc create "ValSync" binPath= "\"%CD%\%_arch%\goodbyedpi.exe\" %SVC_ARGS%" start= "auto"
IF ERRORLEVEL 1 goto web_create_failed
sc description "ValSync" "Bypasses DPI censorship in Egypt (VALSYNC Nile, profile %choice%)." >nul 2>&1
sc failure "ValSync" reset= 86400 actions= restart/5000/restart/5000/restart/5000 >nul 2>&1
sc failureflag "ValSync" 1 >nul 2>&1
sc start "ValSync"
IF ERRORLEVEL 1 goto web_start_failed
echo.
echo Installed website profile %choice%: %GDPI_NAME%
goto ask_voice

:web_create_failed
echo.
echo ERROR: Could not create the ValSync service.
echo If a previous ValSync service is still stopping, wait a moment and try again.
goto ask_voice

:web_start_failed
echo.
echo WARNING: ValSync service failed to start.
echo Your antivirus may have blocked or deleted the WinDivert driver.
echo Add this folder and WinDivert to your antivirus exclusions, then run: sc start ValSync
goto ask_voice

:ask_voice
IF NOT "%_arch%"=="x86_64" goto done
echo.
echo Also install voice chat bypass for games / calls?
echo   0  No
echo   1  Light - Discord voice + STUN calls
echo   2  Full  - adds Valorant/Vivox and all UDP voice
echo.
set "vchoice=0"
set /p vchoice=Voice profile [0]:
IF "%vchoice%"=="0" goto voice_choice_ok
IF "%vchoice%"=="1" goto voice_choice_ok
IF "%vchoice%"=="2" goto voice_choice_ok
echo Invalid voice profile, skipping voice.
set "vchoice=0"
goto voice_choice_ok

:voice_choice_ok
IF "%vchoice%"=="0" goto no_voice_install
CALL voice_profiles.cmd %vchoice%
IF NOT DEFINED VOICE_ARGS goto no_voice_install

IF "%choice%"=="0" CALL :remove_website_service

set "SVC_VARGS=%VOICE_ARGS:"=\"%"
sc stop "ValSync-Voice" >nul 2>&1
sc delete "ValSync-Voice" >nul 2>&1
CALL :wait_deleted "ValSync-Voice"
sc create "ValSync-Voice" binPath= "\"%CD%\voice\winws.exe\" %SVC_VARGS%" start= "auto"
IF ERRORLEVEL 1 goto voice_create_failed
sc description "ValSync-Voice" "Bypasses voice chat DPI in Egypt (VALSYNC Nile, voice profile %vchoice%)." >nul 2>&1
sc failure "ValSync-Voice" reset= 86400 actions= restart/5000/restart/5000/restart/5000 >nul 2>&1
sc failureflag "ValSync-Voice" 1 >nul 2>&1
sc start "ValSync-Voice"
IF ERRORLEVEL 1 goto voice_start_failed
echo.
echo Installed voice profile %vchoice%: %VOICE_NAME%
goto done

:voice_create_failed
echo.
echo ERROR: Could not create the ValSync-Voice service.
echo If a previous ValSync-Voice service is still stopping, wait a moment and try again.
goto done

:voice_start_failed
echo.
echo WARNING: ValSync-Voice service failed to start.
echo Your antivirus may have blocked or deleted the WinDivert driver.
echo Add this folder and WinDivert to your antivirus exclusions, then run: sc start ValSync-Voice
goto done

:no_voice_install
IF "%choice%"=="0" goto nothing_selected
CALL :remove_voice_service
goto done

:nothing_selected
echo.
echo Nothing selected to install. Existing services were left unchanged.
echo To remove existing services, run service_remove.cmd as administrator.
pause
goto end

:done
echo.
echo Do not move or delete this folder while the services are installed.
pause
goto end

:remove_website_service
sc stop "ValSync" >nul 2>&1
sc delete "ValSync" >nul 2>&1
CALL :wait_deleted "ValSync"
goto :eof

:remove_voice_service
sc stop "ValSync-Voice" >nul 2>&1
sc delete "ValSync-Voice" >nul 2>&1
CALL :wait_deleted "ValSync-Voice"
goto :eof

:wait_deleted
for /L %%i in (1,1,10) do (
    sc query "%~1" >nul 2>&1
    if ERRORLEVEL 1 goto :eof
    ping -n 2 127.0.0.1 >nul
)
goto :eof

:end
POPD
ENDLOCAL

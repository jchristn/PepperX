@echo off
setlocal enabledelayedexpansion
::============================================================================
:: WebsocketClientTest.bat - exercises the PepperX WebSockets API via websocat,
:: with cURL for the REST write a subscription must see.
:: Matches WebsocketClientTest.sh step for step.
::
:: Usage:
::   WebsocketClientTest.bat [--endpoint URL] [--rest-endpoint URL]
::
:: Arguments (all optional):
::   --endpoint URL        WebSocket endpoint. Default: ws://localhost:8002/
::   --rest-endpoint URL   REST endpoint used to write the object a subscription
::                         must see. Default: the WebSocket host, port minus 2
::                         (http://localhost:8000).
::
:: websocat comes from PEPPERX_CLIENT_WEBSOCAT, the PATH, or the image pinned in
:: tests\clients.env; cURL and jq likewise. From a container websocat connects to
:: host.docker.internal but keeps the handshake Host as written in --endpoint
:: (--ws-c-uri), because the listener answers 404 to a Host header that does
:: not match its configured hostname. Exits 0 when every step passes, 1 on a
:: mismatch, 2 on bad arguments, and 3 when websocat, cURL, or jq is
:: unavailable.
::============================================================================

set "PXLIB=%~dp0clients-lib.bat"
set "ENDPOINT=ws://localhost:8002/"
set "REST="

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--endpoint"      ( set "ENDPOINT=%~2" & shift & shift & goto parse )
if /i "%~1"=="--rest-endpoint" ( set "REST=%~2"     & shift & shift & goto parse )
if /i "%~1"=="--help"          ( goto usage )
echo Unknown argument: %~1
goto usage
:parsed

:: ws://host:port/path -> WSSCHEME, WSHOST, WSPORT
for /f "tokens=1,2,3 delims=:/" %%a in ("%ENDPOINT%") do (
    set "WSSCHEME=%%a"
    set "WSHOST=%%b"
    set "WSPORT=%%c"
)
if not defined WSPORT ( echo The endpoint must look like ws://host:port/: %ENDPOINT% & exit /b 2 )
set /a RESTPORT=WSPORT-2
if not defined REST set "REST=http://%WSHOST%:%RESTPORT%"
if "%REST:~-1%"=="/" set "REST=%REST:~0,-1%"

call "%PXLIB%" :loadenv
call "%PXLIB%" :work
call "%PXLIB%" :require WEBSOCAT || exit /b 3
call "%PXLIB%" :require CURL || exit /b 3
call "%PXLIB%" :require JQ || exit /b 3

set "URI=%WSSCHEME%://%WSHOST%:%WSPORT%/"
call "%PXLIB%" :host WEBSOCAT %WSHOST%
if /i "!PX_HOST!"=="%WSHOST%" (
    set "WSARGS=--text !URI!"
) else (
    set "WSARGS=--text --ws-c-uri=!URI! - ws-c:tcp:!PX_HOST!:%WSPORT%"
)
set "WS=!PX_CMD_WEBSOCAT! !WSARGS!"
set "WS1=!PX_CMD_WEBSOCAT! -n1 !WSARGS!"
call "%PXLIB%" :url CURL "%REST%"
set "RESTEP=!PX_URL!"
set "CURL=!PX_CMD_CURL!"
set "JQ=!PX_CMD_JQ!"
set "CT=wstest%RANDOM%%RANDOM%"

call "%PXLIB%" :describe WEBSOCAT
set "DWS=!PX_DESC!"
call "%PXLIB%" :describe CURL
set "DCURL=!PX_DESC!"
call "%PXLIB%" :describe JQ
echo Running WebSocket client tests against !URI! (REST %REST%)
echo websocat: !DWS!    curl: !DCURL!    jq: !PX_DESC!
echo Test container: %CT%
echo.

> req.json echo {"RequestId":"h1","Operation":"Health"}
call :ws1
> f.jq echo "\(.RequestId) \(.Type) \(.Success) \(.StatusCode) \(.Result.Name)"
call :jr
set "EXP=h1 Response true 200 PepperX"
call "%PXLIB%" :eq "connect and Health"
> f.jq echo .Result.Mode
call :jr
set "MODE=!OUT!"
echo        node mode: !MODE!

> req.json echo {"RequestId":"c1","Operation":"ContainerCreate","Body":{"Name":"%CT%"}}
call :ws1
> f.jq echo "\(.Success) \(.StatusCode) \(.Result.Name)"
call :jr
set "EXP=true 201 %CT%"
call "%PXLIB%" :eq "ContainerCreate"

> req.json echo {"RequestId":"w1","Operation":"ObjectWrite","Container":"%CT%","Key":"hello.txt","Body":{"ContentType":"text/plain","DataBase64":"aGVsbG8gd3M="}}
call :ws1
> f.jq echo "\(.Success) \(.StatusCode) \(.Result.ValueType)"
call :jr
set "EXP=true 201 String"
call "%PXLIB%" :eq "ObjectWrite"
> req.json echo {"RequestId":"r1","Operation":"ObjectRead","Container":"%CT%","Key":"hello.txt"}
call :ws1
> f.jq echo .DataBase64
call :jr
set "EXP=aGVsbG8gd3M="
call "%PXLIB%" :eq "ObjectRead returns the bytes"

> req.json echo {"RequestId":"k1","Operation":"Command","Container":"%CT%","Key":"user:1","Body":{"Command":"HSET","Arguments":["name","Ada","visits",42]}}
call :ws1
> f.jq echo .Result
call :jr -c
set "EXP={"Reply":2}"
call "%PXLIB%" :eq "Command HSET"
> req.json echo {"RequestId":"k2","Operation":"Command","Container":"%CT%","Key":"user:1","Body":{"Command":"HGETALL"}}
call :ws1
call :jr -c
set "EXP={"Reply":{"name":"Ada","visits":"42"}}"
call "%PXLIB%" :eq "Command HGETALL"
> req.json echo {"RequestId":"k3","Operation":"Command","Container":"%CT%","Key":"user:1","Body":{"Command":"GET"}}
call :ws1
> f.jq echo "\(.Success) \(.StatusCode) \(.Error.Error)"
call :jr
set "EXP=false 400 CommandError"
call "%PXLIB%" :eq "Command WRONGTYPE"

> req.json echo {"RequestId":"m1","Operation":"Memory"}
call :ws1
> f.jq echo "\(.Success) \(.StatusCode) \(.Result.Applicable)"
call :jr
if "!MODE!"=="Memory" (
    set "EXP=true 200 true"
    call "%PXLIB%" :eq "Memory operation"
) else (
    set "EXP=true 200 false"
    call "%PXLIB%" :eq "Memory operation (Durable)"
)

:: --- a subscription sees a write made over REST -----------------------------
> sub.json echo {"RequestId":"s1x9","Operation":"Subscribe","Body":{"Containers":["%CT%"],"EventTypes":["Written"]}}
type nul > sub.out
start "" /b cmd /s /c "(type sub.json & ping -n 8 127.0.0.1 >nul) | !WS! > sub.out 2>nul"
set /a TRIES=0
:wait_sub
findstr /c:"s1x9" sub.out >nul 2>&1
if not errorlevel 1 goto have_sub
set /a TRIES+=1
if !TRIES! GEQ 20 goto have_sub
ping -n 2 127.0.0.1 >nul
goto wait_sub
:have_sub
findstr /c:"s1x9" sub.out > subline.json 2>nul
> f.jq echo "\(.Success) \(.StatusCode)"
set "C=!JQ! -r -f f.jq < subline.json 2>nul"
call "%PXLIB%" :cap
set "EXP=true 201"
call "%PXLIB%" :eq "Subscribe"
<nul set /p "=from rest" > rest.txt
set "CODE="
for /f "usebackq delims=" %%c in (`!CURL! -s -o nul -w "%%{http_code}" -X PUT --data-binary @rest.txt "!RESTEP!/v1.0/containers/%CT%/object?key=event.txt" 2^>nul`) do set "CODE=%%c"
set "OUT=!CODE!"
set "EXP=201"
call "%PXLIB%" :eq "REST write"
set /a TRIES=0
:wait_note
findstr /c:"Notification" sub.out >nul 2>&1
if not errorlevel 1 goto have_note
set /a TRIES+=1
if !TRIES! GEQ 20 goto have_note
ping -n 2 127.0.0.1 >nul
goto wait_note
:have_note
findstr /c:"Notification" sub.out > noteline.json 2>nul
> f.jq echo "\(.Event.EventType) \(.Event.ContainerName) \(.Event.Key) \(.Event.ValueType)"
set "C=!JQ! -r -f f.jq < noteline.json 2>nul"
call "%PXLIB%" :cap
set "EXP=Written %CT% event.txt String"
call "%PXLIB%" :eq "Notification for the REST write"
:: Let the subscriber's input end (8 s) before the work directory is removed.
ping -n 8 127.0.0.1 >nul

:: --- cleanup ----------------------------------------------------------------
for %%k in (hello.txt event.txt user:1) do (
    > req.json echo {"RequestId":"d","Operation":"ObjectDelete","Container":"%CT%","Key":"%%k"}
    call :ws1
)
> req.json echo {"RequestId":"x1","Operation":"ContainerDelete","Container":"%CT%"}
call :ws1
> f.jq echo "\(.Success) \(.StatusCode)"
call :jr
set "EXP=true 204"
call "%PXLIB%" :eq "ContainerDelete (empty)"

call "%PXLIB%" :summary
exit /b !errorlevel!

::============================================================================
:: Subroutines
::============================================================================

:ws1
:: Send req.json on a new connection; the one reply goes to resp.json.
type req.json | !WS1! > resp.json 2>nul
exit /b 0

:jr
:: jq over resp.json with the filter in f.jq; %* are extra jq flags. Sets OUT.
set "C=!JQ! -r %* -f f.jq < resp.json 2>nul"
call "%PXLIB%" :cap
exit /b 0

:usage
echo Usage: WebsocketClientTest.bat [--endpoint URL] [--rest-endpoint URL]
echo   --endpoint URL        WebSocket endpoint ^(default ws://localhost:8002/^)
echo   --rest-endpoint URL   REST endpoint ^(default: WebSocket port minus 2^)
exit /b 2

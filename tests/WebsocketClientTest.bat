@echo off
setlocal enabledelayedexpansion
::============================================================================
:: WebsocketClientTest.bat - exercises the PepperX WebSockets API via websocat,
:: with cURL for the REST write a subscription must see. Runs against a PepperX
:: node directly or through PepperX.Warden.
:: Matches WebsocketClientTest.sh step for step.
::
:: Usage:
::   WebsocketClientTest.bat [--endpoint URL] [--rest-endpoint URL]
::                           [--token TOKEN [--query-token]] [--access-key KEY --secret-key SECRET]
::                           [--tenant TENANT_GUID]
::
:: Arguments (all optional):
::   --endpoint URL        WebSocket endpoint. Default: ws://localhost:8002/
::   --rest-endpoint URL   REST endpoint used to write the object a subscription
::                         must see. Default: the WebSocket host, port minus 2
::                         (http://localhost:8000).
::   --token TOKEN         Warden session token (POST /v1.0/token).
::   --query-token         Send the token as ?access_token= on every upgrade, as
::                         a browser does, instead of Authorization: Bearer.
::   --access-key KEY      Warden credential access key (with --secret-key).
::   --secret-key SECRET   Warden credential secret key.
::   --tenant GUID         Tenant a Warden system administrator acts in.
::
:: Without credentials the endpoint is a PepperX node, which is unauthenticated
:: by design. With --token or --access-key the endpoints are PepperX.Warden's
:: WebSocket and REST data ports: every upgrade carries the credentials
:: (websocat --header, or the access_token query parameter), and so does the
:: REST write (read by cURL from a header file). The principal must be able to
:: create containers and subscribe in its tenant (TenantAdmin, for example).
:: Through Warden the script also checks that an upgrade without or with bad
:: credentials is 401, that a plain HTTP request is 426, that the access_token
:: query parameter works, and that a tenant principal is refused the system
:: administrator Memory operation.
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
set "TOKEN="
set "QUERY_TOKEN=0"
set "ACCESS_KEY="
set "SECRET_KEY="
set "TENANT="

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--endpoint"      ( set "ENDPOINT=%~2" & shift & shift & goto parse )
if /i "%~1"=="--rest-endpoint" ( set "REST=%~2"     & shift & shift & goto parse )
if /i "%~1"=="--token"         ( set "TOKEN=%~2" & shift & shift & goto parse )
if /i "%~1"=="--query-token"   ( set "QUERY_TOKEN=1" & shift & goto parse )
if /i "%~1"=="--access-key"    ( set "ACCESS_KEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--secret-key"    ( set "SECRET_KEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--tenant"        ( set "TENANT=%~2" & shift & shift & goto parse )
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
if defined TOKEN if defined ACCESS_KEY ( echo Use --token or --access-key, not both. & exit /b 2 )
if defined ACCESS_KEY if not defined SECRET_KEY ( echo --access-key needs --secret-key. & exit /b 2 )
if "%QUERY_TOKEN%"=="1" if not defined TOKEN ( echo --query-token needs --token. & exit /b 2 )
set "WARDEN=0"
if defined TOKEN set "WARDEN=1"
if defined ACCESS_KEY set "WARDEN=1"
if "%WARDEN%"=="0" if defined TENANT ( echo --tenant needs --token or --access-key. & exit /b 2 )

call "%PXLIB%" :loadenv
call "%PXLIB%" :work
call "%PXLIB%" :require WEBSOCAT || exit /b 3
call "%PXLIB%" :require CURL || exit /b 3
call "%PXLIB%" :require JQ || exit /b 3

set "URI=%WSSCHEME%://%WSHOST%:%WSPORT%/"
:: Credentials for the upgrade (websocat) and for the REST write (cURL, from a
:: header file in the work directory).
set "WSAUTH="
set "CURLAUTH="
set "WSURI=!URI!"
if "%WARDEN%"=="0" goto auth_done
type nul > auth.hdr
if defined TOKEN >> auth.hdr echo Authorization: Bearer !TOKEN!
if defined TOKEN if "%QUERY_TOKEN%"=="0" set "WSAUTH="--header=Authorization: Bearer !TOKEN!""
if defined TOKEN if "%QUERY_TOKEN%"=="1" set "WSURI=!URI!?access_token=!TOKEN!"
if defined ACCESS_KEY >> auth.hdr echo x-access-key: !ACCESS_KEY!
if defined ACCESS_KEY >> auth.hdr echo x-secret-key: !SECRET_KEY!
if defined ACCESS_KEY set "WSAUTH="--header=x-access-key: !ACCESS_KEY!" "--header=x-secret-key: !SECRET_KEY!""
if defined TENANT >> auth.hdr echo x-tenant-guid: !TENANT!
if defined TENANT set "WSAUTH=!WSAUTH! "--header=x-tenant-guid: !TENANT!""
set "CURLAUTH=-H @auth.hdr"
:auth_done
call "%PXLIB%" :host WEBSOCAT %WSHOST%
if /i "!PX_HOST!"=="%WSHOST%" (
    set "WSARGS=--text !WSAUTH! "!WSURI!""
) else (
    set "WSARGS=--text !WSAUTH! "--ws-c-uri=!WSURI!" - ws-c:tcp:!PX_HOST!:%WSPORT%"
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

:: --- Warden: the upgrade is authenticated -------------------------------------
if "%WARDEN%"=="0" goto warden_done
call "%PXLIB%" :url CURL "http://%WSHOST%:%WSPORT%/"
set "HTTPEP=!PX_URL!"
type nul > none.hdr
call :upgrade none.hdr
set "EXP=401"
call "%PXLIB%" :eq "upgrade without credentials is 401"
type nul > bad.hdr
if defined TOKEN >> bad.hdr echo Authorization: Bearer wt1.not-a-token
if defined ACCESS_KEY >> bad.hdr echo x-access-key: !ACCESS_KEY!
if defined ACCESS_KEY >> bad.hdr echo x-secret-key: secret_wrong
call :upgrade bad.hdr
set "EXP=401"
call "%PXLIB%" :eq "upgrade with bad credentials is 401"
set "CODE="
for /f "usebackq delims=" %%c in (`!CURL! -s -o nul -w "%%{http_code}" --max-time 5 "!HTTPEP!" 2^>nul`) do set "CODE=%%c"
set "OUT=!CODE!"
set "EXP=426"
call "%PXLIB%" :eq "plain HTTP request is 426"
if not defined TOKEN goto warden_done
if "%QUERY_TOKEN%"=="1" goto warden_done
set "QAUTH="
if defined TENANT set "QAUTH="--header=x-tenant-guid: !TENANT!""
if /i "!PX_HOST!"=="%WSHOST%" (
    set "QARGS=--text !QAUTH! "!URI!?access_token=!TOKEN!""
) else (
    set "QARGS=--text !QAUTH! "--ws-c-uri=!URI!?access_token=!TOKEN!" - ws-c:tcp:!PX_HOST!:%WSPORT%"
)
> req.json echo {"RequestId":"q1","Operation":"Health"}
type req.json | !PX_CMD_WEBSOCAT! -n1 !QARGS! > resp.json 2>nul
> f.jq echo "\(.RequestId) \(.Success) \(.StatusCode)"
call :jr
set "EXP=q1 true 200"
call "%PXLIB%" :eq "access_token query parameter (browser form)"
:warden_done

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
if "%WARDEN%"=="0" goto memory_node
if defined TENANT goto memory_node
> f.jq echo "\(.RequestId) \(.Success) \(.StatusCode) \(.Error.Error)"
call :jr
set "EXP=m1 false 403 AuthorizationDenied"
call "%PXLIB%" :eq "Memory operation is for system administrators"
goto memory_done
:memory_node
> f.jq echo "\(.Success) \(.StatusCode) \(.Result.Applicable)"
call :jr
if "!MODE!"=="Memory" (
    set "EXP=true 200 true"
    call "%PXLIB%" :eq "Memory operation"
) else (
    set "EXP=true 200 false"
    call "%PXLIB%" :eq "Memory operation (Durable)"
)
:memory_done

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
for /f "usebackq delims=" %%c in (`!CURL! -s -o nul -w "%%{http_code}" -X PUT !CURLAUTH! --data-binary @rest.txt "!RESTEP!/v1.0/containers/%CT%/object?key=event.txt" 2^>nul`) do set "CODE=%%c"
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

:upgrade
:: %1 = header file. Sets OUT to the status of a WebSocket upgrade sent with cURL.
set "OUT="
for /f "usebackq delims=" %%c in (`!CURL! -s -o nul -w "%%{http_code}" --max-time 5 -H "Connection: Upgrade" -H "Upgrade: websocket" -H "Sec-WebSocket-Version: 13" -H "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==" -H @%~1 "!HTTPEP!" 2^>nul`) do set "OUT=%%c"
exit /b 0

:usage
echo Usage: WebsocketClientTest.bat [--endpoint URL] [--rest-endpoint URL] [--token TOKEN [--query-token]] [--access-key KEY --secret-key SECRET] [--tenant GUID]
echo   --endpoint URL        WebSocket endpoint ^(default ws://localhost:8002/^)
echo   --rest-endpoint URL   REST endpoint ^(default: WebSocket port minus 2^)
echo   --token TOKEN         Warden session token
echo   --query-token         Send the token as ?access_token= instead of a header
echo   --access-key KEY      Warden credential access key ^(with --secret-key^)
echo   --secret-key SECRET   Warden credential secret key
echo   --tenant GUID         Tenant a Warden system administrator acts in
exit /b 2

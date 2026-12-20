@echo off
rem
rem Factory reset: destroy a stack, its database, and the data of every storage node, then bring it back up
rem empty and optionally seed it.
rem
rem This deletes every object in the deployment. It is meant for development and demos.
rem
rem   reset.bat            reset the scale-out stack (compose.yaml) and seed it
rem   reset.bat --single   reset the single-node stack (compose.single.yaml) and seed it
rem   reset.bat --memory   reset the Memory-mode stack (compose.memory.yaml) and seed it
rem   reset.bat --warden   reset the Warden stack (compose.warden.yaml) and seed it
rem
rem Add --empty to any of them to leave the stack empty.
rem
setlocal enabledelayedexpansion

set "SCRIPT_DIR=%~dp0"
set "COMPOSE_DIR=%SCRIPT_DIR%.."
set "SEED=1"
set "SINGLE=0"
set "MEMORY=0"
set "WARDEN=0"

:args
if "%~1"=="" goto :argsdone
if /I "%~1"=="--empty" (set "SEED=0" & shift & goto :args)
if /I "%~1"=="--single" (set "SINGLE=1" & shift & goto :args)
if /I "%~1"=="--memory" (set "MEMORY=1" & shift & goto :args)
if /I "%~1"=="--warden" (set "WARDEN=1" & shift & goto :args)
if /I "%~1"=="-h" goto :usage
if /I "%~1"=="--help" goto :usage
echo Unknown option: %~1 1>&2
exit /b 1
:argsdone

set /a PICKED=SINGLE+MEMORY+WARDEN
if %PICKED% GTR 1 (
    echo --single, --memory, and --warden reset different stacks; pass one of them. 1>&2
    exit /b 1
)

pushd "%COMPOSE_DIR%" || exit /b 1

if "%WARDEN%"=="1" goto :warden

rem Ports come from docker\.env unless already set in the environment (compose honors both), so a
rem stack running on shifted ports is reset and seeded on the ports it actually uses.
for %%V in (PEPPERX_PROJECT_NAME PEPPERX_REST_PORT PEPPERX_S3_PORT PEPPERX_RESP_PORT PEPPERX_MANAGEMENT_PORT PEPPERX_DASHBOARD_PORT PEPPERX_SINGLE_REST_PORT PEPPERX_SINGLE_S3_PORT PEPPERX_SINGLE_RESP_PORT PEPPERX_SINGLE_DASHBOARD_PORT PEPPERX_MEMORY_REST_PORT PEPPERX_MEMORY_S3_PORT PEPPERX_MEMORY_RESP_PORT PEPPERX_MEMORY_DASHBOARD_PORT) do (
    if not defined %%V if exist .env (
        for /f "usebackq tokens=1,* delims==" %%A in (".env") do if /I "%%A"=="%%V" set "%%V=%%B"
    )
)
if not defined PEPPERX_PROJECT_NAME set "PEPPERX_PROJECT_NAME=pepperx"
if not defined PEPPERX_REST_PORT set "PEPPERX_REST_PORT=8000"
if not defined PEPPERX_S3_PORT set "PEPPERX_S3_PORT=8001"
if not defined PEPPERX_RESP_PORT set "PEPPERX_RESP_PORT=6379"
if not defined PEPPERX_MANAGEMENT_PORT set "PEPPERX_MANAGEMENT_PORT=9000"
if not defined PEPPERX_DASHBOARD_PORT set "PEPPERX_DASHBOARD_PORT=3000"
if not defined PEPPERX_SINGLE_REST_PORT set "PEPPERX_SINGLE_REST_PORT=8200"
if not defined PEPPERX_SINGLE_S3_PORT set "PEPPERX_SINGLE_S3_PORT=8201"
if not defined PEPPERX_SINGLE_RESP_PORT set "PEPPERX_SINGLE_RESP_PORT=6382"
if not defined PEPPERX_SINGLE_DASHBOARD_PORT set "PEPPERX_SINGLE_DASHBOARD_PORT=3020"
if not defined PEPPERX_MEMORY_REST_PORT set "PEPPERX_MEMORY_REST_PORT=8100"
if not defined PEPPERX_MEMORY_S3_PORT set "PEPPERX_MEMORY_S3_PORT=8101"
if not defined PEPPERX_MEMORY_RESP_PORT set "PEPPERX_MEMORY_RESP_PORT=6381"
if not defined PEPPERX_MEMORY_DASHBOARD_PORT set "PEPPERX_MEMORY_DASHBOARD_PORT=3010"

rem Single node and Memory mode: one controller, its own compose file and ports (see compose.single.yaml and
rem compose.memory.yaml). The rest of the script uses the same names for whichever stack is being reset.
set "COMPOSE_FILE_ARG="
set "NODE=node"
if "%SINGLE%"=="1" (
    set "COMPOSE_FILE_ARG=-f compose.single.yaml"
    set "PEPPERX_REST_PORT=!PEPPERX_SINGLE_REST_PORT!"
    set "PEPPERX_S3_PORT=!PEPPERX_SINGLE_S3_PORT!"
    set "PEPPERX_RESP_PORT=!PEPPERX_SINGLE_RESP_PORT!"
    set "PEPPERX_DASHBOARD_PORT=!PEPPERX_SINGLE_DASHBOARD_PORT!"
)
if "%MEMORY%"=="1" (
    set "COMPOSE_FILE_ARG=-f compose.memory.yaml"
    set "PEPPERX_REST_PORT=!PEPPERX_MEMORY_REST_PORT!"
    set "PEPPERX_S3_PORT=!PEPPERX_MEMORY_S3_PORT!"
    set "PEPPERX_RESP_PORT=!PEPPERX_MEMORY_RESP_PORT!"
    set "PEPPERX_DASHBOARD_PORT=!PEPPERX_MEMORY_DASHBOARD_PORT!"
)
set "HEALTH_URL=http://127.0.0.1:%PEPPERX_REST_PORT%/v1.0/api/health"

echo ==^> Stopping the stack and removing its volumes
rem -v is what makes this a factory reset rather than a restart: without it the Postgres data and the
rem storage volumes survive, and the stack would come back with the objects you meant to destroy. A
rem Memory-mode node keeps no data volume (its data dies with the process); -v there clears the bundled
rem telemetry history so the reset is complete.
docker compose %COMPOSE_FILE_ARG% down -v --remove-orphans
if errorlevel 1 goto :fail
rem Versions before distributed storage kept the objects on a volume named extent-data. The compose files no
rem longer know it, so "down -v" leaves it behind.
if not defined COMPOSE_FILE_ARG docker volume rm "%PEPPERX_PROJECT_NAME%_extent-data" >NUL 2>&1

echo ==^> Starting a clean stack
docker compose %COMPOSE_FILE_ARG% up -d
if errorlevel 1 goto :fail

echo ==^> Waiting for %NODE% to answer
set "HEALTHY=0"
for /L %%i in (1,1,60) do (
    if "!HEALTHY!"=="0" (
        curl --fail --silent --output NUL !HEALTH_URL!
        if not errorlevel 1 (
            set "HEALTHY=1"
            echo     !NODE! is healthy
        ) else (
            timeout /t 2 /nobreak >NUL
        )
    )
)

if "!HEALTHY!"=="0" (
    echo !NODE! did not become healthy. Check: docker compose %COMPOSE_FILE_ARG% logs !NODE! 1>&2
    goto :fail
)

if "%MEMORY%"=="1" (
    curl --fail --silent !HEALTH_URL! | findstr /C:"Memory" >NUL
    if errorlevel 1 (
        echo !NODE! is not in Memory mode. Memory mode needs server image 0.2.0 or later ^(PEPPERX_MEMORY_VERSION^). 1>&2
        goto :fail
    )
)

if "%SEED%"=="1" (
    echo ==^> Seeding sample data
    python "%SCRIPT_DIR%seed.py" http://127.0.0.1:%PEPPERX_REST_PORT%
    if errorlevel 1 goto :fail
)

echo.
echo Ready.
echo   Dashboard  http://127.0.0.1:%PEPPERX_DASHBOARD_PORT%  (connect to http://127.0.0.1:%PEPPERX_REST_PORT%^)
echo   REST       http://127.0.0.1:%PEPPERX_REST_PORT%
if "%MEMORY%"=="1" echo   Memory mode keeps nothing: restarting the node container empties it.
if not defined COMPOSE_FILE_ARG echo   Switchboard management  http://127.0.0.1:%PEPPERX_MANAGEMENT_PORT%
echo   S3         http://127.0.0.1:%PEPPERX_S3_PORT%    RESP  127.0.0.1:%PEPPERX_RESP_PORT%
popd
exit /b 0

:warden
rem The Warden stack: the edge Switchboard in front of the Warden replicas in front of the nodes.
rem Every port below is an edge listener; each comes from docker\.env unless set in the environment.
for %%V in (WARDEN_PROJECT_NAME WARDEN_REST_PORT WARDEN_S3_PORT WARDEN_RESP_PORT WARDEN_MANAGEMENT_PORT WARDEN_EDGE_MANAGEMENT_PORT WARDEN_GRAFANA_PORT WARDEN_DASHBOARD_PORT) do (
    if not defined %%V if exist .env (
        for /f "usebackq tokens=1,* delims==" %%A in (".env") do if /I "%%A"=="%%V" set "%%V=%%B"
    )
)
if not defined WARDEN_PROJECT_NAME set "WARDEN_PROJECT_NAME=pepperx-warden"
if not defined WARDEN_REST_PORT set "WARDEN_REST_PORT=8000"
if not defined WARDEN_S3_PORT set "WARDEN_S3_PORT=8001"
if not defined WARDEN_RESP_PORT set "WARDEN_RESP_PORT=6379"
if not defined WARDEN_MANAGEMENT_PORT set "WARDEN_MANAGEMENT_PORT=9000"
if not defined WARDEN_EDGE_MANAGEMENT_PORT set "WARDEN_EDGE_MANAGEMENT_PORT=9001"
if not defined WARDEN_GRAFANA_PORT set "WARDEN_GRAFANA_PORT=3001"
if not defined WARDEN_DASHBOARD_PORT set "WARDEN_DASHBOARD_PORT=3000"

rem Readiness through the edge: the edge has a ready Warden replica, and that replica has its
rem database and at least one healthy node.
set "READY_URL=http://127.0.0.1:%WARDEN_REST_PORT%/v1.0/api/ready"

echo ==^> Stopping the Warden stack and removing its volumes
rem -v removes PostgreSQL (the pepperx, warden, and edge databases), the storage nodes' volumes, and the
rem telemetry history: tenants, users, credentials, audit, and every object are gone.
docker compose -f compose.warden.yaml down -v --remove-orphans
if errorlevel 1 goto :fail
docker volume rm "%WARDEN_PROJECT_NAME%_extent-data" >NUL 2>&1

echo ==^> Starting a clean Warden stack
docker compose -f compose.warden.yaml up -d
if errorlevel 1 goto :fail

echo ==^> Waiting for Warden to be ready through the edge
set "READY=0"
for /L %%i in (1,1,90) do (
    if "!READY!"=="0" (
        curl --fail --silent --output NUL !READY_URL!
        if not errorlevel 1 (
            set "READY=1"
            echo     Warden is ready
        ) else (
            timeout /t 2 /nobreak >NUL
        )
    )
)

if "!READY!"=="0" (
    echo Warden did not become ready at !READY_URL!. Check: docker compose -f compose.warden.yaml ps and docker compose -f compose.warden.yaml logs warden 1>&2
    goto :fail
)

if "%SEED%"=="1" (
    rem Tenants acme and globex, their users, credentials, and containers, and sample traffic, through
    rem Warden's management API and REST data port. Credentials go to docker\warden\seed\credentials.local.json.
    echo ==^> Seeding through Warden
    python "%SCRIPT_DIR%seed_warden.py" http://127.0.0.1:%WARDEN_MANAGEMENT_PORT% http://127.0.0.1:%WARDEN_REST_PORT%
    if errorlevel 1 goto :fail
)

echo.
echo Ready ^(Warden^).
echo   REST       http://127.0.0.1:%WARDEN_REST_PORT%    S3  http://127.0.0.1:%WARDEN_S3_PORT%    RESP  127.0.0.1:%WARDEN_RESP_PORT%
echo   Warden dashboard           http://127.0.0.1:%WARDEN_DASHBOARD_PORT%  ^(admin@pepperx, password: password^)
echo   Warden management API      http://127.0.0.1:%WARDEN_MANAGEMENT_PORT%  ^(admin API key: WARDEN_ADMIN_API_KEY in .env^)
echo   Edge Switchboard management  http://127.0.0.1:%WARDEN_EDGE_MANAGEMENT_PORT%
echo   Grafana    http://127.0.0.1:%WARDEN_GRAFANA_PORT%  ^(telemetry profile^)
popd
exit /b 0

:usage
echo Usage: reset.bat [--single ^| --memory ^| --warden] [--empty]
echo   no option resets the scale-out stack (compose.yaml)
echo   --single  reset the single-node stack (compose.single.yaml) instead
echo   --memory  reset the Memory-mode stack (compose.memory.yaml) instead
echo   --warden  reset the Warden stack (compose.warden.yaml) instead
echo   --empty   reset without seeding sample data
exit /b 0

:fail
popd
exit /b 1

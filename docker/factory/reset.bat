@echo off
rem
rem Factory reset: destroy the stack, its database, and its extents, then bring it back up empty and
rem optionally seed it.
rem
rem This deletes every object in the deployment. It is meant for development and demos.
rem
rem   reset.bat                   reset the Durable stack (compose.yaml) and seed it
rem   reset.bat --empty           reset the Durable stack and leave it empty
rem   reset.bat --memory          reset the Memory-mode stack (compose.memory.yaml) and seed it
rem   reset.bat --memory --empty  reset the Memory-mode stack and leave it empty
rem
setlocal enabledelayedexpansion

set "SCRIPT_DIR=%~dp0"
set "COMPOSE_DIR=%SCRIPT_DIR%.."
set "SEED=1"
set "MEMORY=0"

:args
if "%~1"=="" goto :argsdone
if /I "%~1"=="--empty" (set "SEED=0" & shift & goto :args)
if /I "%~1"=="--memory" (set "MEMORY=1" & shift & goto :args)
if /I "%~1"=="-h" goto :usage
if /I "%~1"=="--help" goto :usage
echo Unknown option: %~1 1>&2
exit /b 1
:argsdone

pushd "%COMPOSE_DIR%" || exit /b 1

rem Ports come from docker\.env unless already set in the environment (compose honors both), so a
rem stack running on shifted ports is reset and seeded on the ports it actually uses.
for %%V in (PEPPERX_NODE1_REST_PORT PEPPERX_NODE1_S3_PORT PEPPERX_NODE1_RESP_PORT PEPPERX_NODE2_REST_PORT PEPPERX_DASHBOARD_PORT PEPPERX_MEMORY_REST_PORT PEPPERX_MEMORY_S3_PORT PEPPERX_MEMORY_RESP_PORT PEPPERX_MEMORY_DASHBOARD_PORT) do (
    if not defined %%V if exist .env (
        for /f "usebackq tokens=1,* delims==" %%A in (".env") do if /I "%%A"=="%%V" set "%%V=%%B"
    )
)
if not defined PEPPERX_NODE1_REST_PORT set "PEPPERX_NODE1_REST_PORT=8000"
if not defined PEPPERX_NODE1_S3_PORT set "PEPPERX_NODE1_S3_PORT=8001"
if not defined PEPPERX_NODE1_RESP_PORT set "PEPPERX_NODE1_RESP_PORT=6379"
if not defined PEPPERX_NODE2_REST_PORT set "PEPPERX_NODE2_REST_PORT=8010"
if not defined PEPPERX_DASHBOARD_PORT set "PEPPERX_DASHBOARD_PORT=3000"
if not defined PEPPERX_MEMORY_REST_PORT set "PEPPERX_MEMORY_REST_PORT=8100"
if not defined PEPPERX_MEMORY_S3_PORT set "PEPPERX_MEMORY_S3_PORT=8101"
if not defined PEPPERX_MEMORY_RESP_PORT set "PEPPERX_MEMORY_RESP_PORT=6381"
if not defined PEPPERX_MEMORY_DASHBOARD_PORT set "PEPPERX_MEMORY_DASHBOARD_PORT=3010"

rem Memory mode: one node, its own compose file and ports (see compose.memory.yaml). The rest of the
rem script uses the node1 names for whichever stack is being reset.
set "COMPOSE_FILE_ARG="
set "NODE=node1"
if "%MEMORY%"=="1" (
    set "COMPOSE_FILE_ARG=-f compose.memory.yaml"
    set "NODE=node"
    set "PEPPERX_NODE1_REST_PORT=!PEPPERX_MEMORY_REST_PORT!"
    set "PEPPERX_NODE1_S3_PORT=!PEPPERX_MEMORY_S3_PORT!"
    set "PEPPERX_NODE1_RESP_PORT=!PEPPERX_MEMORY_RESP_PORT!"
    set "PEPPERX_DASHBOARD_PORT=!PEPPERX_MEMORY_DASHBOARD_PORT!"
)
set "HEALTH_URL=http://localhost:%PEPPERX_NODE1_REST_PORT%/v1.0/api/health"

echo ==^> Stopping the stack and removing its volumes
rem -v is what makes this a factory reset rather than a restart: without it the Postgres data and the
rem extent files survive, and the node would come back up describing objects you meant to destroy. A
rem Memory-mode node keeps no data volume (its data dies with the process); -v there clears the bundled
rem telemetry history so the reset is complete.
docker compose %COMPOSE_FILE_ARG% down -v --remove-orphans
if errorlevel 1 goto :fail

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
    python "%SCRIPT_DIR%seed.py" http://localhost:%PEPPERX_NODE1_REST_PORT%
    if errorlevel 1 goto :fail
)

echo.
echo Ready.
echo   Dashboard  http://localhost:%PEPPERX_DASHBOARD_PORT%  (connect to http://localhost:%PEPPERX_NODE1_REST_PORT%^)
if "%MEMORY%"=="1" (
    echo   node REST  http://localhost:%PEPPERX_NODE1_REST_PORT%
    echo   Memory mode keeps nothing: restarting the node container empties it.
) else (
    echo   node1 REST http://localhost:%PEPPERX_NODE1_REST_PORT%    node2 REST http://localhost:%PEPPERX_NODE2_REST_PORT% (cluster profile^)
)
echo   S3         http://localhost:%PEPPERX_NODE1_S3_PORT%    RESP  localhost:%PEPPERX_NODE1_RESP_PORT%
popd
exit /b 0

:usage
echo Usage: reset.bat [--memory] [--empty]
echo   --memory  reset the Memory-mode stack (compose.memory.yaml) instead of the Durable stack
echo   --empty   reset without seeding sample data
exit /b 0

:fail
popd
exit /b 1

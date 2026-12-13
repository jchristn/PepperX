@echo off
setlocal enabledelayedexpansion
::============================================================================
:: newman.bat - runs the PepperX Postman collections with Newman: the node
:: collection against a running node, the Warden collection against a running
:: Warden, or both, and exits non-zero when any request or assertion fails.
::
:: Usage:
::   tests\newman.bat <baseUrl> [options] [-- newman arguments]
::   tests\newman.bat --warden URL [warden options] [-- newman arguments]
::   tests\newman.bat <baseUrl> [options] --warden URL [warden options]
::
:: Arguments:
::   baseUrl                  REST endpoint of the node under test, for example
::                            http://localhost:8000. Durable or Memory mode; the
::                            collection asks the node which and picks its
::                            expectations (Durable-only requests are skipped
::                            on a Memory node). Leave it out to run only the
::                            Warden collection.
::
:: Options (node collection):
::   --memory-endpoint URL    REST endpoint of a Memory-mode node for the
::                            Memory mode folder and the backup refusal. Default:
::                            none (baseUrl is used when it is a Memory node,
::                            otherwise those requests are skipped).
::   --s3-endpoint URL        S3 endpoint. Default: baseUrl with its port + 1.
::   --container NAME         Container the run creates and deletes. Default:
::                            newman-<random>. Never point it at a container
::                            you care about.
::   --folder NAME            Run only this folder (repeatable).
::   --allow-restart          Let "Restart with confirmation" end the Memory node.
::
:: Options (Warden collection):
::   --warden URL             Warden's management endpoint, for example
::                            http://localhost:9000: run the Warden collection.
::   --warden-rest-endpoint URL  Warden's REST data port. Default: the
::                            management port - 1000 (9000 -> 8000).
::   --warden-s3-endpoint URL    Warden's S3 data port. Default: the management
::                            port - 999 (9000 -> 8001).
::   --warden-password PW     The bootstrap administrator's password. Default:
::                            the environment file's (password).
::   --warden-api-key KEY     One of Warden's auth.adminApiKeys, for the API key
::                            requests. Default: none (those requests fail).
::   --help                   Show this help.
::
:: Everything after -- goes to newman unchanged, on each run. The script starts
:: nothing: start the node(s) and Warden first. Newman comes from PATH, or from
:: npx (newman 6).
::============================================================================

if "%~1"=="" goto usage
if /i "%~1"=="--help" goto usage
set "BASE_URL="
set "FIRST=%~1"
if /i "%FIRST%"=="--warden" goto options
if "%FIRST:~0,1%"=="-" ( echo First argument must be the base URL ^(or --warden^). & goto usage )
set "BASE_URL=%FIRST%"
if "%BASE_URL:~-1%"=="/" set "BASE_URL=%BASE_URL:~0,-1%"
shift

:options
set "MEMORY_URL="
set "S3_URL="
set "CONTAINER=newman-%RANDOM%%RANDOM%"
set "ALLOW_RESTART=false"
set "FOLDERS="
set "EXTRA="
set "WARDEN_URL="
set "WARDEN_REST_URL="
set "WARDEN_S3_URL="
set "WARDEN_PASSWORD="
set "WARDEN_API_KEY="

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--memory-endpoint" ( set "MEMORY_URL=%~2" & shift & shift & goto parse )
if /i "%~1"=="--s3-endpoint"     ( set "S3_URL=%~2" & shift & shift & goto parse )
if /i "%~1"=="--container"       ( set "CONTAINER=%~2" & shift & shift & goto parse )
if /i "%~1"=="--folder"          ( set FOLDERS=!FOLDERS! --folder "%~2" & shift & shift & goto parse )
if /i "%~1"=="--allow-restart"   ( set "ALLOW_RESTART=true" & shift & goto parse )
if /i "%~1"=="--warden"          ( set "WARDEN_URL=%~2" & shift & shift & goto parse )
if /i "%~1"=="--warden-rest-endpoint" ( set "WARDEN_REST_URL=%~2" & shift & shift & goto parse )
if /i "%~1"=="--warden-s3-endpoint"   ( set "WARDEN_S3_URL=%~2" & shift & shift & goto parse )
if /i "%~1"=="--warden-password" ( set "WARDEN_PASSWORD=%~2" & shift & shift & goto parse )
if /i "%~1"=="--warden-api-key"  ( set "WARDEN_API_KEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--help"            ( goto usage )
if "%~1"=="--" ( shift & goto rest )
echo Unknown argument: %~1
goto usage

:rest
if "%~1"=="" goto parsed
set EXTRA=!EXTRA! %1
shift
goto rest

:parsed
if not defined BASE_URL if not defined WARDEN_URL goto usage
if defined MEMORY_URL if "%MEMORY_URL:~-1%"=="/" set "MEMORY_URL=%MEMORY_URL:~0,-1%"
if defined WARDEN_URL if "%WARDEN_URL:~-1%"=="/" set "WARDEN_URL=%WARDEN_URL:~0,-1%"

set "ROOT=%~dp0.."

where newman >nul 2>nul
if not errorlevel 1 (
  set "NEWMAN=newman"
) else (
  where npx >nul 2>nul
  if errorlevel 1 ( echo Newman is not installed and npx is not available ^(install Node.js, then npm install -g newman^). & exit /b 2 )
  set "NEWMAN=npx --yes newman@6"
)

set "FAILED=0"
if not defined BASE_URL goto warden

:: Derive the S3 endpoint from the REST endpoint's port when not given.
if not defined S3_URL (
  for /f "tokens=1,2,3 delims=:" %%a in ("%BASE_URL%") do (
    if "%%c"=="" ( echo Cannot derive the S3 endpoint from %BASE_URL%; pass --s3-endpoint. & exit /b 2 )
    set /a S3_PORT=%%c+1
    set "S3_URL=%%a:%%b:!S3_PORT!"
  )
)

set "COLLECTION=%ROOT%\postman\PepperX.postman_collection.json"
if not exist "%COLLECTION%" ( echo Collection not found: %COLLECTION% & exit /b 2 )

curl -sf -o nul "%BASE_URL%/"
if errorlevel 1 ( echo No PepperX node answers at %BASE_URL%. & exit /b 2 )

if defined MEMORY_URL ( set "MEMORY_SHOWN=%MEMORY_URL%" ) else ( set "MEMORY_SHOWN=none" )
echo Newman: %BASE_URL% (S3 %S3_URL%, Memory %MEMORY_SHOWN%), container %CONTAINER%

call %NEWMAN% run "%COLLECTION%" ^
  --env-var "baseUrl=%BASE_URL%" ^
  --env-var "s3BaseUrl=%S3_URL%" ^
  --env-var "memoryBaseUrl=%MEMORY_URL%" ^
  --env-var "container=%CONTAINER%" ^
  --env-var "objectKey=metrics/cpu.json" ^
  --env-var "allowRestart=%ALLOW_RESTART%" ^
  !FOLDERS! !EXTRA!
if errorlevel 1 (
  echo Newman reported failures in the node collection.
  set "FAILED=1"
)

:warden
if not defined WARDEN_URL goto done

:: Derive Warden's data ports from the management port when not given (9000 -> 8000 and 8001).
for /f "tokens=1,2,3 delims=:" %%a in ("%WARDEN_URL%") do (
  if "%%c"=="" (
    if not defined WARDEN_REST_URL ( echo Cannot derive Warden's data ports from %WARDEN_URL%; pass --warden-rest-endpoint and --warden-s3-endpoint. & exit /b 2 )
    if not defined WARDEN_S3_URL ( echo Cannot derive Warden's data ports from %WARDEN_URL%; pass --warden-rest-endpoint and --warden-s3-endpoint. & exit /b 2 )
  ) else (
    set /a W_REST_PORT=%%c-1000
    set /a W_S3_PORT=%%c-999
    if not defined WARDEN_REST_URL set "WARDEN_REST_URL=%%a:%%b:!W_REST_PORT!"
    if not defined WARDEN_S3_URL set "WARDEN_S3_URL=%%a:%%b:!W_S3_PORT!"
  )
)

set "WCOLLECTION=%ROOT%\postman\PepperX.Warden.postman_collection.json"
set "WENVIRONMENT=%ROOT%\postman\PepperX.Warden.postman_environment.json"
if not exist "%WCOLLECTION%" ( echo Collection not found: %WCOLLECTION% & exit /b 2 )

curl -sf -o nul "%WARDEN_URL%/v1.0/api/health"
if errorlevel 1 ( echo No Warden answers at %WARDEN_URL%. & exit /b 2 )

set WARGS=--env-var "baseUrl=%WARDEN_URL%" --env-var "restUrl=%WARDEN_REST_URL%" --env-var "s3Url=%WARDEN_S3_URL%"
if defined WARDEN_PASSWORD set WARGS=!WARGS! --env-var "adminPassword=!WARDEN_PASSWORD!"
if defined WARDEN_API_KEY set WARGS=!WARGS! --env-var "adminApiKey=!WARDEN_API_KEY!"

echo Newman: Warden %WARDEN_URL% (REST %WARDEN_REST_URL%, S3 %WARDEN_S3_URL%)

call %NEWMAN% run "%WCOLLECTION%" -e "%WENVIRONMENT%" !WARGS! !EXTRA!
if errorlevel 1 (
  echo Newman reported failures in the Warden collection.
  set "FAILED=1"
)

:done
if "%FAILED%"=="1" exit /b 1
echo Newman: all requests and assertions passed.
exit /b 0

:usage
echo Usage: tests\newman.bat ^<baseUrl^> [--memory-endpoint URL] [--s3-endpoint URL] [--container NAME] [--folder NAME] [--allow-restart] [--warden URL [--warden-rest-endpoint URL] [--warden-s3-endpoint URL] [--warden-password PW] [--warden-api-key KEY]] [-- newman arguments]
echo        tests\newman.bat --warden URL [warden options] [-- newman arguments]
echo See the header of this file for details.
exit /b 2

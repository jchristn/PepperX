@echo off
setlocal enabledelayedexpansion
::============================================================================
:: newman.bat - runs the PepperX Postman collection against a running node with
:: Newman and exits non-zero when any request or assertion fails.
::
:: Usage:
::   tests\newman.bat <baseUrl> [options] [-- newman arguments]
::
:: Arguments:
::   baseUrl                  REST endpoint of the node under test, for example
::                            http://localhost:8000. Durable or Memory mode; the
::                            collection asks the node which and picks its
::                            expectations (Durable-only requests are skipped
::                            on a Memory node).
::
:: Options:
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
::   --help                   Show this help.
::
:: Everything after -- goes to newman unchanged. The script starts nothing:
:: start the node(s) first. Newman comes from PATH, or from npx (newman 6).
::============================================================================

if "%~1"=="" goto usage
if /i "%~1"=="--help" goto usage
set "BASE_URL=%~1"
if "%BASE_URL:~0,1%"=="-" ( echo First argument must be the base URL. & goto usage )
if "%BASE_URL:~-1%"=="/" set "BASE_URL=%BASE_URL:~0,-1%"
shift

set "MEMORY_URL="
set "S3_URL="
set "CONTAINER=newman-%RANDOM%%RANDOM%"
set "ALLOW_RESTART=false"
set "FOLDERS="
set "EXTRA="

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--memory-endpoint" ( set "MEMORY_URL=%~2" & shift & shift & goto parse )
if /i "%~1"=="--s3-endpoint"     ( set "S3_URL=%~2" & shift & shift & goto parse )
if /i "%~1"=="--container"       ( set "CONTAINER=%~2" & shift & shift & goto parse )
if /i "%~1"=="--folder"          ( set FOLDERS=!FOLDERS! --folder "%~2" & shift & shift & goto parse )
if /i "%~1"=="--allow-restart"   ( set "ALLOW_RESTART=true" & shift & goto parse )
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
if defined MEMORY_URL if "%MEMORY_URL:~-1%"=="/" set "MEMORY_URL=%MEMORY_URL:~0,-1%"

:: Derive the S3 endpoint from the REST endpoint's port when not given.
if not defined S3_URL (
  for /f "tokens=1,2,3 delims=:" %%a in ("%BASE_URL%") do (
    if "%%c"=="" ( echo Cannot derive the S3 endpoint from %BASE_URL%; pass --s3-endpoint. & exit /b 2 )
    set /a S3_PORT=%%c+1
    set "S3_URL=%%a:%%b:!S3_PORT!"
  )
)

set "ROOT=%~dp0.."
set "COLLECTION=%ROOT%\postman\PepperX.postman_collection.json"
if not exist "%COLLECTION%" ( echo Collection not found: %COLLECTION% & exit /b 2 )

where newman >nul 2>nul
if not errorlevel 1 (
  set "NEWMAN=newman"
) else (
  where npx >nul 2>nul
  if errorlevel 1 ( echo Newman is not installed and npx is not available ^(install Node.js, then npm install -g newman^). & exit /b 2 )
  set "NEWMAN=npx --yes newman@6"
)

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
  echo Newman reported failures.
  exit /b 1
)
echo Newman: all requests and assertions passed.
exit /b 0

:usage
echo Usage: tests\newman.bat ^<baseUrl^> [--memory-endpoint URL] [--s3-endpoint URL] [--container NAME] [--folder NAME] [--allow-restart] [-- newman arguments]
echo See the header of this file for details.
exit /b 2

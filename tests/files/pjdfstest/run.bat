@echo off
setlocal enabledelayedexpansion
::============================================================================
:: run.bat - runs the classic pjdfstest suite against the PepperX node
:: filesystem REST API (/v1.0/containers/{container}/fs) through the Python
:: shim in this directory, inside a Linux container. Matches run.sh.
::
:: Usage:
::   run.bat [--url URL] [--network NET] [--dirs "chmod chown ..."] [--jobs N]
::           [--timeout S]
::           [--results DIR] [--label TEXT] [--image TAG] [--name NAME]
::           [--special-as-file]
::
:: Arguments (all optional):
::   --url URL       PepperX REST base URL as the container sees it.
::                   Default: http://host.docker.internal:8000
::   --network NET   Docker network to join (for a node running in a container
::                   there; --url then names that container).
::   --dirs LIST     pjdfstest test directories, quoted. Default: chmod chown
::                   ftruncate granular link mkdir mkfifo mknod open rename
::                   rmdir symlink truncate unlink utimensat
::   --jobs N        Test files run at once. Default: 4
::   --timeout S     Seconds per test file. Default: 900
::   --results DIR   Where TAP logs and the summary go. Default: .\pjdfstest-results
::   --label TEXT    Label for the summary (for example Memory or Durable).
::   --image TAG     Image tag to build and run. Default: px-pjdfstest:local
::   --name NAME     Container name. Default: px-pjdfstest-<random>
::   --special-as-file
::                   Diagnostic: mkfifo, mknod, and bind make a regular file
::                   instead of failing, so tests that loop over file types
::                   keep going. Not for reported numbers.
::
:: Exits 0 when the run completes (whatever the pass rate; compare with
:: expected-failures.txt), 2 on bad arguments, 3 when docker or the server is
:: unavailable.
::============================================================================
set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
set "URL=http://host.docker.internal:8000"
set "NETWORK="
set "DIRS=chmod chown ftruncate granular link mkdir mkfifo mknod open rename rmdir symlink truncate unlink utimensat"
set "JOBS=4"
set "TIMEOUT=900"
set "RESULTS=%CD%\pjdfstest-results"
set "LABEL=run"
set "IMAGE=px-pjdfstest:local"
set "NAME=px-pjdfstest-%RANDOM%"
set "SPECIAL=0"

:args
if "%~1"=="" goto run
if "%~1"=="--url"     ( set "URL=%~2"& shift & shift & goto args )
if "%~1"=="--network" ( set "NETWORK=%~2"& shift & shift & goto args )
if "%~1"=="--dirs"    ( set "DIRS=%~2"& shift & shift & goto args )
if "%~1"=="--jobs"    ( set "JOBS=%~2"& shift & shift & goto args )
if "%~1"=="--timeout" ( set "TIMEOUT=%~2"& shift & shift & goto args )
if "%~1"=="--results" ( set "RESULTS=%~2"& shift & shift & goto args )
if "%~1"=="--label"   ( set "LABEL=%~2"& shift & shift & goto args )
if "%~1"=="--image"   ( set "IMAGE=%~2"& shift & shift & goto args )
if "%~1"=="--name"    ( set "NAME=%~2"& shift & shift & goto args )
if "%~1"=="--special-as-file" ( set "SPECIAL=1"& shift & goto args )
if "%~1"=="-h" goto usage
if "%~1"=="--help" goto usage
echo unknown argument: %~1
goto usage

:usage
for /f "usebackq tokens=* delims=" %%L in (`findstr /b "::" "%~f0"`) do (
  set "LINE=%%L"
  echo(!LINE:~3!
)
exit /b 2

:run
if "%URL:~-1%"=="/" set "URL=%URL:~0,-1%"
where docker >nul 2>&1
if errorlevel 1 ( echo docker is not available & exit /b 3 )
if not exist "%RESULTS%" mkdir "%RESULTS%"
if errorlevel 1 exit /b 2
for %%I in ("%RESULTS%") do set "RESULTS=%%~fI"

docker build -q -t "%IMAGE%" "%HERE%" >nul
if errorlevel 1 ( echo image build failed & exit /b 3 )

set "NET_ARGS=--add-host host.docker.internal:host-gateway"
if not "%NETWORK%"=="" set "NET_ARGS=--network %NETWORK%"
docker run --rm --init -e TINI_KILL_PROCESS_GROUP=1 --name "%NAME%" ^
  %NET_ARGS% ^
  --tmpfs /mnt/px:rw,exec,mode=0755 ^
  -e PX_URL="%URL%" -e PJD_DIRS="%DIRS%" -e PJD_JOBS="%JOBS%" ^
  -e PJD_TIMEOUT="%TIMEOUT%" -e PJD_LABEL="%LABEL%" ^
  -e PX_SHIM_SPECIAL_AS_FILE="%SPECIAL%" ^
  -v "%RESULTS%:/results" ^
  "%IMAGE%"
if "%ERRORLEVEL%"=="3" exit /b 3
echo results: %RESULTS%\summary.txt, results.tsv, failures.tsv, tap\
exit /b 0

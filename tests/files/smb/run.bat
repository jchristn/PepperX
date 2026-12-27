@echo off
setlocal enabledelayedexpansion
::============================================================================
:: run.bat - SMB interoperability harness for the PepperX SMB listener: Samba
:: smbtorture, the Linux kernel client (mount.cifs), smbclient, pjdfstest over
:: the mount, and REST/SMB cross-protocol checks, from one Linux container.
:: Matches run.sh.
::
:: Usage:
::   run.bat [--url URL] [--network NET] [--smb-host HOST] [--smb-port PORT]
::           [--parts torture,mount,smbclient,python,pjdfstest,cross] [--label TEXT]
::           [--suites "smb2.connect smb2.read ..."] [--torture-dialect D]
::           [--torture-options TEXT]
::           [--mount-versions "2.1 3.0 3.1.1"] [--mount-options TEXT]
::           [--pjd-dirs "open rename ..."] [--jobs N] [--torture-timeout S]
::           [--results DIR]
::           [--image TAG] [--name NAME] [--keep]
::
:: Arguments (all optional):
::   --url URL            PepperX REST base URL as the container sees it.
::                        Default: http://host.docker.internal:8000
::   --network NET        Docker network to join (for a node running in a
::                        container there; --url then names that container).
::   --smb-host HOST      SMB server host as the container sees it.
::                        Default: the host of --url
::   --smb-port PORT      SMB port. Default: 445
::   --parts LIST         Comma-separated parts, quoted. Default: all six.
::   --label TEXT         Run label (Memory or Durable); expected failures
::                        marked with a label apply only to that label.
::   --suites LIST        smbtorture suites, quoted. Default: as run.sh.
::   --torture-dialect D  Pin smbtorture to one dialect: SMB2_02, SMB2_10,
::                        SMB3_00, SMB3_02, or SMB3_11. Default: negotiate.
::   --torture-options T  Extra smbtorture arguments, quoted.
::   --mount-versions L   mount.cifs vers= values. Default: 2.1 3.0 3.0.2 3.1.1
::   --mount-options T    Extra mount.cifs options (for example seal).
::   --pjd-dirs LIST      pjdfstest directories. Default: ftruncate mkdir open
::                        rename rmdir truncate unlink utimensat
::   --jobs N             pjdfstest files run at once. Default: 4
::   --torture-timeout S  Seconds per smbtorture suite (a hung suite is then
::                        resumed one subtest at a time, S/3 each). Default: 600
::   --results DIR        Where logs and the summary go. Default: .\smb-results
::   --image TAG          Image tag to build and run. Default: px-smb-interop:local
::   --name NAME          Container name. Default: px-smb-interop-<random>
::   --keep               Do not remove the PepperX containers, shares, and
::                        account the run created (for debugging).
::
:: The harness container runs privileged (mount.cifs needs it); Docker Desktop
:: with Linux containers is required. Exit status: 0 when every failure is in
:: expected-failures.txt and every listed test still fails, 1 when either is
:: not so, 2 on bad arguments, 3 when docker or the server is unavailable.
::============================================================================
set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
set "URL=http://host.docker.internal:8000"
set "NETWORK="
set "SMBHOST="
set "SMBPORT=445"
set "PARTS=torture,mount,smbclient,python,pjdfstest,cross"
set "LABEL=run"
set "SUITES=smb2.connect smb2.create smb2.read smb2.rw smb2.getinfo smb2.setinfo smb2.dir smb2.rename smb2.delete-on-close-perms smb2.oplock smb2.lease smb2.lock smb2.sharemode smb2.durable-open smb2.durable-v2-open smb2.compound smb2.compound_find smb2.compound_async smb2.maxfid smb2.session smb2.timestamps smb2.streams smb2.dosmode smb2.notify smb2.notify-inotify smb2.ioctl smb2.credits smb2.replay"
set "TORTUREOPTIONS="
set "TORTUREDIALECT="
set "MOUNTVERSIONS=2.1 3.0 3.0.2 3.1.1"
set "MOUNTOPTIONS="
set "PJDDIRS=ftruncate mkdir open rename rmdir truncate unlink utimensat"
set "JOBS=4"
set "TTIMEOUT=600"
set "RESULTS=%CD%\smb-results"
set "IMAGE=px-smb-interop:local"
set "NAME=px-smb-interop-%RANDOM%"
set "KEEP=0"

:args
if "%~1"=="" goto run
if "%~1"=="--url"             ( set "URL=%~2"& shift & shift & goto args )
if "%~1"=="--network"         ( set "NETWORK=%~2"& shift & shift & goto args )
if "%~1"=="--smb-host"        ( set "SMBHOST=%~2"& shift & shift & goto args )
if "%~1"=="--smb-port"        ( set "SMBPORT=%~2"& shift & shift & goto args )
if "%~1"=="--parts"           ( set "PARTS=%~2"& shift & shift & goto args )
if "%~1"=="--label"           ( set "LABEL=%~2"& shift & shift & goto args )
if "%~1"=="--suites"          ( set "SUITES=%~2"& shift & shift & goto args )
if "%~1"=="--torture-options" ( set "TORTUREOPTIONS=%~2"& shift & shift & goto args )
if "%~1"=="--torture-dialect" ( set "TORTUREDIALECT=%~2"& shift & shift & goto args )
if "%~1"=="--mount-versions"  ( set "MOUNTVERSIONS=%~2"& shift & shift & goto args )
if "%~1"=="--mount-options"   ( set "MOUNTOPTIONS=%~2"& shift & shift & goto args )
if "%~1"=="--pjd-dirs"        ( set "PJDDIRS=%~2"& shift & shift & goto args )
if "%~1"=="--jobs"            ( set "JOBS=%~2"& shift & shift & goto args )
if "%~1"=="--torture-timeout" ( set "TTIMEOUT=%~2"& shift & shift & goto args )
if "%~1"=="--results"         ( set "RESULTS=%~2"& shift & shift & goto args )
if "%~1"=="--image"           ( set "IMAGE=%~2"& shift & shift & goto args )
if "%~1"=="--name"            ( set "NAME=%~2"& shift & shift & goto args )
if "%~1"=="--keep"            ( set "KEEP=1"& shift & goto args )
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
for %%P in (%PARTS:,= %) do (
  set "OKPART=0"
  for %%K in (torture mount smbclient python pjdfstest cross) do if /i "%%P"=="%%K" set "OKPART=1"
  if "!OKPART!"=="0" ( echo unknown part: %%P & exit /b 2 )
)
if "%SMBHOST%"=="" (
  for /f "tokens=2 delims=:/" %%H in ("%URL%") do set "SMBHOST=%%H"
)
where docker >nul 2>&1
if errorlevel 1 ( echo docker is not available & exit /b 3 )
if not exist "%RESULTS%" mkdir "%RESULTS%"
if errorlevel 1 exit /b 2
for %%I in ("%RESULTS%") do set "RESULTS=%%~fI"

set /a TSUB=TTIMEOUT/3
docker build -q -t "%IMAGE%" "%HERE%" >nul
if errorlevel 1 ( echo image build failed & exit /b 3 )

set "NET_ARGS=--add-host host.docker.internal:host-gateway"
if not "%NETWORK%"=="" set "NET_ARGS=--network %NETWORK%"
docker run --rm --init -e TINI_KILL_PROCESS_GROUP=1 --name "%NAME%" --privileged ^
  %NET_ARGS% ^
  -e PX_URL="%URL%" -e SMB_HOST="%SMBHOST%" -e SMB_PORT="%SMBPORT%" ^
  -e PARTS="%PARTS%" -e LABEL="%LABEL%" -e TORTURE_SUITES="%SUITES%" ^
  -e TORTURE_OPTIONS="%TORTUREOPTIONS%" -e TORTURE_DIALECT="%TORTUREDIALECT%" -e MOUNT_VERSIONS="%MOUNTVERSIONS%" ^
  -e MOUNT_OPTIONS="%MOUNTOPTIONS%" -e PJD_DIRS="%PJDDIRS%" -e PJD_JOBS="%JOBS%" ^
  -e TORTURE_TIMEOUT="%TTIMEOUT%" -e TORTURE_SUBTEST_TIMEOUT="%TSUB%" ^
  -e KEEP="%KEEP%" ^
  -v "%RESULTS%:/results" ^
  "%IMAGE%"
set "RC=%ERRORLEVEL%"
echo results: %RESULTS%\summary.txt, results.tsv, unexpected.tsv, torture\, pjdfstest\
exit /b %RC%

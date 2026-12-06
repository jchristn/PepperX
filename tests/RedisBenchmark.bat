@echo off
rem
rem redis-benchmark against a PepperX node (M20-07, T-RIO): runs redis-benchmark's default tests and fails when any
rem request errors or a default test is missing from the output. With --compare it runs the same tests against a
rem reference Redis and prints PepperX's throughput as a fraction of Redis's, next to the Memory-mode targets of
rem V020_PLAN.md Appendix B (get-set-small: 0.6 of Redis without pipelining, 0.4 with 16 commands per pipeline).
rem The same checks as tests\RedisBenchmark.sh; see that file for the details.
rem
rem   tests\RedisBenchmark.bat                                    localhost:6379, database 15
rem   tests\RedisBenchmark.bat -p 6381 --compare 127.0.0.1:6391   Memory stack against the test compose's Redis
rem
rem Options: -h HOST, -p PORT, -n REQUESTS (100000), -c CLIENTS (50), -P PIPELINE (1), --db N (15),
rem          -t TESTS, --compare HOST:PORT, --enforce
rem
rem redis-benchmark writes fixed key names (key:__rand_int__, counter:__rand_int__, mylist, myset, myzset, myhash,
rem mystream); the script deletes exactly those keys from the chosen database afterwards. It never runs FLUSHDB.
rem redis-benchmark and redis-cli come from PATH when present, otherwise from the redis:8.12.1 image.
rem
rem Exits 0 when every test completed with no errors, 1 otherwise, 2 on bad arguments.
rem
setlocal enabledelayedexpansion
set "SELF=%~f0"
if "%~1"==":run-tool" goto :run-tool

set "HOST=127.0.0.1"
set "PORT=6379"
set "REQUESTS=100000"
set "CLIENTS=50"
set "PIPELINE=1"
set "DB=15"
set "TESTS="
set "COMPARE="
set "ENFORCE=0"
set "IMAGE=redis:8.12.1"

:args
if "%~1"=="" goto :argsdone
if "%~1"=="-h" (set "HOST=%~2" & shift & shift & goto :args)
if "%~1"=="-p" (set "PORT=%~2" & shift & shift & goto :args)
if "%~1"=="-n" (set "REQUESTS=%~2" & shift & shift & goto :args)
if "%~1"=="-c" (set "CLIENTS=%~2" & shift & shift & goto :args)
if "%~1"=="-P" (set "PIPELINE=%~2" & shift & shift & goto :args)
if "%~1"=="--db" (set "DB=%~2" & shift & shift & goto :args)
if "%~1"=="-t" (set "TESTS=%~2" & shift & shift & goto :args)
if "%~1"=="--compare" (set "COMPARE=%~2" & shift & shift & goto :args)
if "%~1"=="--enforce" (set "ENFORCE=1" & shift & goto :args)
if "%~1"=="--help" goto rem :run-tool NAME OUTFILE DONEFILE HOST ARGS...: the child side of :limited. Runs redis-benchmark (in a container
rem named NAME when it comes from the image) and writes its exit status to DONEFILE.
:run-tool
set "DOCKER_NAME=--name %~2"
set "ROUT=%~3"
set "RDONE=%~4"
set "RHOST=%~5"
shift
shift
shift
shift
shift
set "RARGS="
:run-tool-args
if "%~1"=="" goto :run-tool-go
set "RARGS=!RARGS! %1"
shift
goto :run-tool-args
:run-tool-go
call :tool redis-benchmark !RHOST! !RARGS! > "!ROUT!" 2>&1
> "!RDONE!" echo !ERRORLEVEL!
exit /b 0

:usage
echo Unknown option: %~1 1>&2
exit /b 2
:argsdone

set "WORK=%TEMP%\pepperx-bench-%RANDOM%"
mkdir "%WORK%" >NUL 2>&1
set "FAILED=0"

call :bench "%HOST%" "%PORT%" "%WORK%\target.csv"
if errorlevel 1 set "FAILED=1"

if not defined TESTS (
    for %%T in ("PING_INLINE" "PING_MBULK" "SET" "GET" "INCR" "LPUSH" "RPUSH" "LPOP" "RPOP" "SADD" "HSET" "SPOP" "ZADD" "ZPOPMIN" "LPUSH (needed to benchmark LRANGE)" "LRANGE_100 (first 100 elements)" "LRANGE_300 (first 300 elements)" "LRANGE_500 (first 500 elements)" "LRANGE_600 (first 600 elements)" "MSET (10 keys)" "XADD") do (
        findstr /B /C:"\"%%~T\"," "%WORK%\target.csv" >NUL
        if errorlevel 1 (
            echo Missing result for %%~T against %HOST%:%PORT% 1>&2
            set "FAILED=1"
        )
    )
)

if defined COMPARE (
    for /f "tokens=1,2 delims=:" %%A in ("%COMPARE%") do (
        set "CHOST=%%A"
        set "CPORT=%%B"
    )
    call :bench "!CHOST!" "!CPORT!" "%WORK%\reference.csv"
    if errorlevel 1 set "FAILED=1"
    rem Ratios: PowerShell does the arithmetic and returns 1 when --enforce finds SET or GET below target.
    powershell -NoProfile -Command ^
      "$t = Import-Csv '%WORK%\target.csv'; $r = @{}; Import-Csv '%WORK%\reference.csv' | ForEach-Object { $r[$_.test] = [double]$_.rps };" ^
      "$target = if (%PIPELINE% -ge 16) { 0.40 } else { 0.60 }; $bad = 0;" ^
      "'{0,-40} {1,14} {2,14} {3,8} {4,8}' -f 'test','PepperX rps','Redis rps','ratio','target';" ^
      "foreach ($row in $t) { if (-not $r.ContainsKey($row.test) -or $r[$row.test] -le 0) { continue };" ^
      "  $ratio = [double]$row.rps / $r[$row.test]; $tg = if ($row.test -eq 'SET' -or $row.test -eq 'GET') { $target } else { $null };" ^
      "  $flag = ''; if ($tg -ne $null -and $ratio -lt $tg) { $flag = ' below target'; if (%ENFORCE% -eq 1) { $bad = 1 } };" ^
      "  '{0,-40} {1,14} {2,14} {3,8:N2} {4,8}{5}' -f $row.test, $row.rps, $r[$row.test], $ratio, $(if ($tg) { '{0:N2}' -f $tg } else { '-' }), $flag };" ^
      "exit $bad"
    if errorlevel 1 set "FAILED=1"
) else (
    type "%WORK%\target.csv"
)

rmdir /S /Q "%WORK%" >NUL 2>&1
if "%FAILED%"=="1" (
    echo FAILED 1>&2
    exit /b 1
)
echo OK: every test completed with no errors
exit /b 0

rem ----------------------------------------------------------------------------------------------------------------
rem :bench HOST PORT OUTFILE
rem PING_INLINE (an inline command, not a RESP array) runs on its own with a 30 s limit, so a server without inline
rem support fails the check instead of hanging it. redis-benchmark 8 stops at the first server error.
rem ----------------------------------------------------------------------------------------------------------------
:bench
setlocal
set "BHOST=%~1"
set "BPORT=%~2"
set "OUT=%~3"
set "ARGS=-p %BPORT% -n %REQUESTS% -c %CLIENTS% -P %PIPELINE% --dbnum %DB% --csv"
echo ==^> redis-benchmark against %BHOST%:%BPORT% (n=%REQUESTS% c=%CLIENTS% P=%PIPELINE% db=%DB%^)
set "BFAILED=0"
type NUL > "%OUT%"
if not defined TESTS (
    call :limited 30 "%OUT%.inline" ping_inline
    if errorlevel 124 (
        echo PING_INLINE did not finish within 30 s against %BHOST%:%BPORT%: the server does not answer inline commands 1>&2
        set "BFAILED=1"
    )
    type "%OUT%.inline" >> "%OUT%" 2>NUL
    call :limited 900 "%OUT%.resp" ping_mbulk,set,get,incr,lpush,rpush,lpop,rpop,sadd,hset,spop,zadd,zpopmin,lrange,mset,xadd
) else (
    call :limited 900 "%OUT%.resp" "%TESTS%"
)
if errorlevel 1 set "BFAILED=1"
findstr /V /B /C:"\"test\"" "%OUT%.resp" >> "%OUT%"
call :tool redis-cli %BHOST% -p %BPORT% -n %DB% DEL key:__rand_int__ counter:__rand_int__ mylist myset myzset myhash mystream >NUL 2>&1
findstr /I /R /C:"error" /C:"^ERR" /C:"WRONGTYPE" /C:"unknown command" "%OUT%" >NUL
if not errorlevel 1 (
    echo Server errors against %BHOST%:%BPORT%: 1>&2
    findstr /I /R /C:"error" /C:"^ERR" /C:"WRONGTYPE" /C:"unknown command" "%OUT%" 1>&2
    set "BFAILED=1"
)
endlocal & exit /b %BFAILED%

rem :limited SECONDS OUTFILE TESTS: run redis-benchmark with a time limit; errorlevel 124 when it ran out of time.
:limited
setlocal
set "LIMIT=%~1"
set "LOUT=%~2"
set "NAME=pepperx-bench-%RANDOM%"
set "DONE=%LOUT%.done"
del "%DONE%" >NUL 2>&1
start "" /B cmd /C "call "%SELF%" :run-tool %NAME% "%LOUT%" "%DONE%" %BHOST% %ARGS% -t "%~3""
set /a WAITED=0
:limited-wait
if exist "%DONE%" goto :limited-done
if %WAITED% GEQ %LIMIT% (
    docker rm -f %NAME% >NUL 2>&1
    where redis-benchmark >NUL 2>&1 && taskkill /F /IM redis-benchmark.exe >NUL 2>&1
    endlocal & exit /b 124
)
ping -n 2 127.0.0.1 >NUL
set /a WAITED+=1
goto :limited-wait
:limited-done
set /p STATUS=<"%DONE%"
endlocal & exit /b %STATUS%

rem :tool NAME HOST ARGS...: redis-benchmark or redis-cli from PATH, or from the redis image.
:tool
setlocal
set "TNAME=%~1"
set "THOST=%~2"
shift
shift
set "REST="
:tool-args
if "%~1"=="" goto :tool-run
set "REST=!REST! %1"
shift
goto :tool-args
:tool-run
where %TNAME% >NUL 2>&1
if not errorlevel 1 (
    %TNAME% -h %THOST% %REST%
) else (
    if /I "%THOST%"=="127.0.0.1" set "THOST=host.docker.internal"
    if /I "%THOST%"=="localhost" set "THOST=host.docker.internal"
    docker run --rm --add-host=host.docker.internal:host-gateway %DOCKER_NAME% %IMAGE% %TNAME% -h !THOST! %REST%
)
endlocal & exit /b %ERRORLEVEL%

rem :run-tool NAME OUTFILE DONEFILE HOST ARGS...: the child side of :limited. Runs redis-benchmark (in a container
rem named NAME when it comes from the image) and writes its exit status to DONEFILE.
:run-tool
set "DOCKER_NAME=--name %~2"
set "ROUT=%~3"
set "RDONE=%~4"
set "RHOST=%~5"
shift
shift
shift
shift
shift
set "RARGS="
:run-tool-args
if "%~1"=="" goto :run-tool-go
set "RARGS=!RARGS! %1"
shift
goto :run-tool-args
:run-tool-go
call :tool redis-benchmark !RHOST! !RARGS! > "!ROUT!" 2>&1
> "!RDONE!" echo !ERRORLEVEL!
exit /b 0

:usage
echo Usage: RedisBenchmark.bat [-h HOST] [-p PORT] [-n REQUESTS] [-c CLIENTS] [-P PIPELINE] [--db N] [-t TESTS] [--compare HOST:PORT] [--enforce]
exit /b 0

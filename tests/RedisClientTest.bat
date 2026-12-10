@echo off
setlocal enabledelayedexpansion
::============================================================================
:: RedisClientTest.bat - exercises the PepperX RESP (Redis) surface via redis-cli.
:: Matches RedisClientTest.sh step for step.
::
:: Usage:
::   RedisClientTest.bat [--host HOST] [--port PORT] [--user USER] [--password PW] [--db N]
::
:: Arguments (all optional):
::   --host HOST      RESP host.        Default: 127.0.0.1
::   --port PORT      RESP port.        Default: 6379
::   --user USER      AUTH user name.   Default: none. Through PepperX.Warden, a
::                    credential's access key, with its secret key as --password.
::   --password PW    AUTH password.    Default: none (passed as REDISCLI_AUTH)
::   --db N           Database index.   Default: 15  (maps to container resp15)
::
:: The chosen database is FLUSHDB'd at the start and end for isolation, so pick a
:: dedicated index (default 15) rather than one holding data you care about.
:: Every reply is compared exactly with what Redis 8 returns: output lines are
:: joined with single spaces; RESP3 checks use -3 with --no-raw so the reply
:: types (maps, doubles) show. redis-cli comes from PEPPERX_CLIENT_REDIS_CLI,
:: the PATH, or the redis image pinned in tests\clients.env. Exits 0 when every
:: step passes, 1 on a mismatch, 2 on bad arguments, and 3 when redis-cli is
:: unavailable.
::============================================================================

set "PXLIB=%~dp0clients-lib.bat"
set "RHOST=127.0.0.1"
set "RPORT=6379"
set "RPASS="
set "RUSER="
set "RDB=15"

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--host"     ( set "RHOST=%~2" & shift & shift & goto parse )
if /i "%~1"=="--port"     ( set "RPORT=%~2" & shift & shift & goto parse )
if /i "%~1"=="--user"     ( set "RUSER=%~2" & shift & shift & goto parse )
if /i "%~1"=="--password" ( set "RPASS=%~2" & shift & shift & goto parse )
if /i "%~1"=="--db"       ( set "RDB=%~2"   & shift & shift & goto parse )
if /i "%~1"=="--help"     ( goto usage )
echo Unknown argument: %~1
goto usage
:parsed

set "PX_DOCKER_ENV="
if defined RPASS (
    set "REDISCLI_AUTH=%RPASS%"
    set "PX_DOCKER_ENV=REDISCLI_AUTH"
)
call "%PXLIB%" :loadenv
call "%PXLIB%" :work
call "%PXLIB%" :require REDIS_CLI || exit /b 3
call "%PXLIB%" :host REDIS_CLI %RHOST%
set "H=!PX_HOST!"
set "RC=!PX_CMD_REDIS_CLI! -h !H! -p %RPORT% -n %RDB%"
if defined RUSER set "RC=!RC! --user !RUSER!"
call "%PXLIB%" :describe REDIS_CLI

echo Running RESP (redis-cli) tests against %RHOST%:%RPORT% (db %RDB%)
echo redis-cli: !PX_DESC!
echo.

:: --- connection -------------------------------------------------------------
set "EXP=PONG"
call :t "PING" PING
set "EXP=hello"
call :t "ECHO" ECHO hello
set "EXP=OK"
call :t "FLUSHDB (setup)" FLUSHDB

:: --- strings ----------------------------------------------------------------
set "EXP=OK"
call :t "SET" SET pxk hello
set "EXP=hello"
call :t "GET" GET pxk
set "EXP=5"
call :t "STRLEN" STRLEN pxk
set "EXP=11"
call :t "APPEND" APPEND pxk " world"
set "EXP=world"
call :t "GETRANGE" GETRANGE pxk 6 -1
set "EXP=1"
call :t "EXISTS" EXISTS pxk
set "EXP=string"
call :t "TYPE" TYPE pxk
set "EXP=1"
call :t "SETNX (new)" SETNX pxk2 v
set "EXP=0"
call :t "SETNX (existing)" SETNX pxk2 v2
set "EXP=hello world"
call :t "GETSET" GETSET pxk world
set "EXP=world"
call :t "GET (after GETSET)" GET pxk
set "EXP=OK"
call :t "MSET" MSET m1 a m2 b
set "EXP=a b"
call :t "MGET" MGET m1 m2
set "EXP=(nil)"
call :t "GET (missing) is nil" --no-raw GET nosuch

:: --- counters -----------------------------------------------------------------
set "EXP=1"
call :t "INCR" INCR cnt
set "EXP=6"
call :t "INCRBY" INCRBY cnt 5
set "EXP=5"
call :t "DECR" DECR cnt
set "EXP=3"
call :t "DECRBY" DECRBY cnt 2
set "EXP=3.5"
call :t "INCRBYFLOAT" INCRBYFLOAT cnt 0.5
set "EXP=(error) ERR value is not an integer or out of range"
call :t "INCR (not an integer)" --no-raw INCR pxk

:: --- keys and expiry ----------------------------------------------------------
set "EXP=1"
call :t "EXPIRE" EXPIRE pxk 100
set "EXP=100"
call :t "TTL" TTL pxk
set "EXP=1"
call :t "PERSIST" PERSIST pxk
set "EXP=-1"
call :t "TTL (persisted)" TTL pxk
set "EXP=-2"
call :t "TTL (missing)" TTL nosuch
set "EXP=OK"
call :t "RENAME" RENAME pxk2 pxk3
set "EXP=a"
call :t "GETDEL" GETDEL m1
set "EXP=1"
call :t "DEL" DEL m2
set "EXP=1"
call :t "UNLINK" UNLINK pxk3
set "EXP=0"
call :t "EXISTS (deleted)" EXISTS m2

:: --- hashes -------------------------------------------------------------------
set "EXP=2"
call :t "HSET" HSET h f1 v1 f2 v2
set "EXP=v1"
call :t "HGET" HGET h f1
set "EXP=f1 v1 f2 v2"
call :t "HGETALL" HGETALL h
set "EXP=5"
call :t "HINCRBY" HINCRBY h n 5
set "EXP=3"
call :t "HLEN" HLEN h
set "EXP=1"
call :t "HDEL" HDEL h n
set "EXP=hash"
call :t "TYPE (hash)" TYPE h
set "EXP=(error) WRONGTYPE Operation against a key holding the wrong kind of value"
call :t "GET on a hash is WRONGTYPE" --no-raw GET h

:: --- lists --------------------------------------------------------------------
set "EXP=3"
call :t "RPUSH" RPUSH l a b c
set "EXP=4"
call :t "LPUSH" LPUSH l z
set "EXP=z a b c"
call :t "LRANGE" LRANGE l 0 -1
set "EXP=z"
call :t "LPOP" LPOP l
set "EXP=c"
call :t "RPOP" RPOP l
set "EXP=2"
call :t "LLEN" LLEN l
set "EXP=b"
call :t "LINDEX" LINDEX l 1

:: --- sets ---------------------------------------------------------------------
set "EXP=3"
call :t "SADD" SADD s x y z
set "EXP=1"
call :t "SISMEMBER" SISMEMBER s y
set "EXP=3"
call :t "SCARD" SCARD s
set "EXP=1"
call :t "SREM" SREM s x
set "EXP=2"
call :t "SINTERCARD" SINTERCARD 2 s s
set "EXP=y z"
call :t "SMEMBERS (sorted)" SORT s ALPHA

:: --- sorted sets --------------------------------------------------------------
set "EXP=3"
call :t "ZADD" ZADD z 1 a 2 b 3.5 c
set "EXP=3.5"
call :t "ZSCORE" ZSCORE z c
set "EXP=a 1 b 2 c 3.5"
call :t "ZRANGE WITHSCORES" ZRANGE z 0 -1 WITHSCORES
set "EXP=1"
call :t "ZRANK" ZRANK z b
set "EXP=4"
call :t "ZINCRBY" ZINCRBY z 3 a
set "EXP=a c b"
call :t "ZREVRANGE" ZREVRANGE z 0 -1
set "EXP=3"
call :t "ZCARD" ZCARD z

:: --- streams ------------------------------------------------------------------
set "EXP=1-1"
call :t "XADD" XADD st 1-1 f v
set "EXP=2-0"
call :t "XADD (second)" XADD st 2-0 g w
set "EXP=2"
call :t "XLEN" XLEN st
set "EXP=1-1 f v 2-0 g w"
call :t "XRANGE" XRANGE st - +

:: --- HyperLogLog and bits -----------------------------------------------------
set "EXP=1"
call :t "PFADD" PFADD hll a b c
set "EXP=3"
call :t "PFCOUNT" PFCOUNT hll
set "EXP=0"
call :t "SETBIT" SETBIT bits 7 1
set "EXP=1"
call :t "BITCOUNT" BITCOUNT bits
set "EXP=1"
call :t "GETBIT" GETBIT bits 7

:: --- geo ----------------------------------------------------------------------
set "EXP=2"
call :t "GEOADD" GEOADD geo 13.361389 38.115556 Palermo 15.087269 37.502669 Catania
set "EXP=166.2742"
call :t "GEODIST" GEODIST geo Palermo Catania km

:: --- JSON ---------------------------------------------------------------------
:: The document goes through stdin, where redis-cli parses quotes itself.
> cmd.txt echo JSON.SET doc $ '{"a":1,"b":[1,2]}'
set "C=!RC! < cmd.txt 2>&1"
call "%PXLIB%" :cap
set "EXP=OK"
call "%PXLIB%" :eq "JSON.SET"
set "EXP={"a":1,"b":[1,2]}"
call :t "JSON.GET" JSON.GET doc
set "EXP=[3]"
call :t "JSON.NUMINCRBY" JSON.NUMINCRBY doc $.a 2
set "EXP=2"
call :t "JSON.ARRLEN" JSON.ARRLEN doc $.b

:: --- RESP3 (-3) ---------------------------------------------------------------
set "EXP=1# "f1" => "v1" 2# "f2" => "v2""
call :t "RESP3 HGETALL is a map" -3 --no-raw HGETALL h
set "EXP=(double) 3.5"
call :t "RESP3 ZSCORE is a double" -3 --no-raw ZSCORE z c
set "EXP="3.5""
call :t "RESP2 ZSCORE is a string" -2 --no-raw ZSCORE z c
set "EXP=(nil)"
call :t "RESP3 GET (missing) is nil" -3 --no-raw GET nosuch

:: --- MULTI/EXEC (commands on stdin) ------------------------------------------
(echo MULTI& echo SET tx 1& echo INCR tx& echo EXEC) > tx.txt
set "C=!RC! < tx.txt 2>&1"
call "%PXLIB%" :cap
set "EXP=OK QUEUED QUEUED OK 2"
call "%PXLIB%" :eq "MULTI/EXEC"
(echo MULTI& echo INCR tx& echo DISCARD& echo GET tx) > tx.txt
set "C=!RC! < tx.txt 2>&1"
call "%PXLIB%" :cap
set "EXP=OK QUEUED OK 2"
call "%PXLIB%" :eq "MULTI/DISCARD"

:: --- --scan --pattern -------------------------------------------------------
set "EXP=OK"
call :t "MSET (scan keys)" MSET scan:1 a scan:2 b scan:3 c other d
set "C=!RC! --scan --pattern "scan:*" 2>&1 | sort"
call "%PXLIB%" :cap
set "EXP=scan:1 scan:2 scan:3"
call "%PXLIB%" :eq "--scan --pattern"

:: --- mass insert from stdin -------------------------------------------------
:: redis-cli --pipe is not used: it ends its stream with a bare CRLF (an empty
:: inline command) that PepperX answers by closing the connection, because inline
:: commands are not supported yet (docs/RESP_API.md). Plain stdin mode sends each line
:: as a RESP array.
type nul > mass.txt
for /l %%i in (1,1,1000) do >> mass.txt echo SET pipe:%%i %%i
set "C=!RC! < mass.txt 2>&1 | find /c "OK""
call "%PXLIB%" :cap
set "EXP=1000"
call "%PXLIB%" :eq "mass insert (1000 SETs from stdin)"
set "EXP=777"
call :t "GET (piped key)" GET pipe:777

:: --- --raw binary value -----------------------------------------------------
powershell -NoProfile -Command "[IO.File]::WriteAllBytes('bin.dat', [byte[]](97,0,98,255,99)); [IO.File]::WriteAllBytes('binexp.dat', [byte[]](97,0,98,255,99,10))"
set "C=!RC! -x SET binkey < bin.dat 2>&1"
call "%PXLIB%" :cap
set "EXP=OK"
call "%PXLIB%" :eq "SET -x (binary value from stdin)"
!RC! --raw GET binkey > bin.out 2>nul
:: --raw adds a trailing newline after the value.
fc /b binexp.dat bin.out >nul 2>&1
call "%PXLIB%" :ok "--raw GET returns the exact bytes" !errorlevel!

:: --- redis-benchmark (short runs, no errors) --------------------------------
call "%PXLIB%" :resolve REDIS_BENCHMARK
if errorlevel 1 (
    echo [SKIP] redis-benchmark: !PX_REASON!
    goto teardown
)
call "%PXLIB%" :host REDIS_BENCHMARK %RHOST%
:: redis-benchmark does not read REDISCLI_AUTH, so through Warden the password goes on its command line.
set "BAUTH="
if defined RPASS set "BAUTH=-a !RPASS!"
if defined RPASS if defined RUSER set "BAUTH=!BAUTH! --user !RUSER!"
for %%P in (1 16) do (
    set "OUT="
    for /f "usebackq tokens=1 delims=," %%a in (`!PX_CMD_REDIS_BENCHMARK! -h !PX_HOST! -p %RPORT% !BAUTH! --dbnum %RDB% -t set^,get^,incr^,lpush^,hset -n 2000 -P %%P --csv 2^>^&1`) do (
        set "N=%%~a"
        if not "!N!"=="test" if not "!N:~0,7!"=="WARNING" (
            if defined OUT (set "OUT=!OUT! !N!") else (set "OUT=!N!")
        )
    )
    set "EXP=SET GET INCR LPUSH HSET"
    call "%PXLIB%" :eq "redis-benchmark -P %%P (SET GET INCR LPUSH HSET)"
)

:teardown
:: --- teardown ---------------------------------------------------------------
set "EXP=OK"
call :t "FLUSHDB (teardown)" FLUSHDB
set "EXP=0"
call :t "DBSIZE (empty)" DBSIZE

call "%PXLIB%" :summary
exit /b !errorlevel!

::============================================================================
:: Subroutines
::============================================================================

:t
:: %1 = step name, then the redis-cli arguments. Compares the output (lines
:: joined by spaces) with EXP.
set "TNAME=%~1"
set "TARGS="
:t_more
shift
if "%~1"=="" goto t_run
set "TARGS=!TARGS! %1"
goto t_more
:t_run
set "C=!RC!!TARGS! 2>&1"
call "%PXLIB%" :cap
call "%PXLIB%" :eq "!TNAME!"
exit /b 0

:usage
echo Usage: RedisClientTest.bat [--host HOST] [--port PORT] [--user USER] [--password PW] [--db N]
echo   --host HOST     RESP host      ^(default 127.0.0.1^)
echo   --port PORT     RESP port      ^(default 6379^)
echo   --user USER     AUTH user name ^(default none; through Warden, an access key^)
echo   --password PW   AUTH password  ^(default none^)
echo   --db N          Database index ^(default 15^)
exit /b 2

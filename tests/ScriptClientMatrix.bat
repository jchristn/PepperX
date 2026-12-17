@echo off
setlocal
::============================================================================
:: ScriptClientMatrix.bat - the client libraries that use Lua scripts (redis-py,
:: ioredis, BullMQ, node-redlock, StackExchange.Redis, DistributedLock.Redis,
:: asynq, Sidekiq, Redisson) against one or more servers, with one summary.
:: Matches ScriptClientMatrix.sh.
::
:: Usage:
::   tests\ScriptClientMatrix.bat --target NAME=[USER@]HOST:PORT[,HOST:PORT] [options]
::
:: Runs tests\script-matrix\script_client_matrix.py with the arguments given;
:: --help lists them. Needs Docker, and Python 3.10 or later as "python" (set
:: PYTHON to use another). Exits 0 when everything passed, 1 otherwise, 2 on
:: bad arguments.
::============================================================================
if not defined PYTHON set "PYTHON=python"
where %PYTHON% >nul 2>&1
if errorlevel 1 (
    echo Python 3 is required ^(set PYTHON to use another interpreter^).
    exit /b 2
)
%PYTHON% "%~dp0script-matrix\script_client_matrix.py" %*
exit /b %errorlevel%

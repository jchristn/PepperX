@echo off
setlocal
::============================================================================
:: S3ConformanceMatrix.bat - the S3 client conformance matrix (S3_IMPROVEMENTS_PLAN.md
:: S26): every real S3 client against a node and through PepperX.Warden, with
:: one summary. Matches S3ConformanceMatrix.sh.
::
:: Usage:
::   tests\S3ConformanceMatrix.bat [options]
::
:: Runs tests\s3-conformance\s3_conformance_matrix.py with the arguments given;
:: --help lists them. On Windows the matrix runs the .bat client scripts.
:: Examples:
::   tests\S3ConformanceMatrix.bat --stacks memory --large-gib 0
::   tests\S3ConformanceMatrix.bat --stacks node --node-endpoint http://127.0.0.1:8001
::
:: Needs Python 3.10 or later as "python" (set PYTHON to use another). Exits 0
:: when everything passed, 1 otherwise, 2 on bad arguments.
::============================================================================
if not defined PYTHON set "PYTHON=python"
where %PYTHON% >nul 2>&1
if errorlevel 1 (
    echo Python 3 is required ^(set PYTHON to use another interpreter^).
    exit /b 2
)
%PYTHON% "%~dp0s3-conformance\s3_conformance_matrix.py" %*
exit /b %errorlevel%

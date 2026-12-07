@echo off
setlocal enabledelayedexpansion
::============================================================================
:: McpClientTest.bat - exercises the PepperX MCP (Model Context Protocol) surface
:: over the Streamable HTTP transport via cURL. MCP is JSON-RPC 2.0.
:: Matches McpClientTest.sh step for step.
::
:: Usage:
::   McpClientTest.bat [--endpoint URL]
::
:: Arguments (all optional):
::   --endpoint URL   MCP Streamable HTTP endpoint. Default: http://localhost:8003/mcp
::
:: MCP is unauthenticated by design, so no credentials are required. The script
:: sends initialize, keeps the MCP-Session-Id the reply carries, and sends it on
:: every later request; it ends the session with DELETE. Tool results are
:: checked exactly with jq. cURL and jq come from PEPPERX_CLIENT_CURL /
:: PEPPERX_CLIENT_JQ, the PATH, or the images pinned in tests\clients.env.
:: Exits 0 when every step passes, 1 on a mismatch, 2 on bad arguments, and 3
:: when cURL or jq is unavailable.
::============================================================================

set "PXLIB=%~dp0clients-lib.bat"
set "ENDPOINT=http://localhost:8003/mcp"

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--endpoint" ( set "ENDPOINT=%~2" & shift & shift & goto parse )
if /i "%~1"=="--help"     ( goto usage )
echo Unknown argument: %~1
goto usage
:parsed
if "%ENDPOINT:~-1%"=="/" set "ENDPOINT=%ENDPOINT:~0,-1%"

call "%PXLIB%" :loadenv
call "%PXLIB%" :work
call "%PXLIB%" :require CURL || exit /b 3
call "%PXLIB%" :require JQ || exit /b 3
call "%PXLIB%" :url CURL "%ENDPOINT%"
set "EP=!PX_URL!"
set "CURL=!PX_CMD_CURL!"
set "JQ=!PX_CMD_JQ!"
set "SESSION="
set "CT=mcptest%RANDOM%%RANDOM%"
set "KEY=notes/hello.txt"
:: Checks every :call result with one filter: ok, isError, or no-result.
> state.jq echo if .result == null then "no-result" elif .result.isError == true then "isError" else "ok" end

call "%PXLIB%" :describe CURL
set "DCURL=!PX_DESC!"
call "%PXLIB%" :describe JQ
echo Running MCP client tests against %ENDPOINT%
echo curl: !DCURL!    jq: !PX_DESC!
echo Test container: %CT%
echo.

:: --- handshake ----------------------------------------------------------------
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/list"}
call :post
> f.jq echo .error.code
call :jb -r
set "A=!OUT!"
set "OUT=!CODE! !A!"
set "EXP=400 -32600"
call "%PXLIB%" :eq "request without a session is 400"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"mcp-test","version":"1.0"}}}
call :post
> f.jq echo "\(.result.protocolVersion) \(.result.serverInfo.name)"
call :jb -r
set "A=!OUT!"
set "OUT=!CODE! !A!"
set "EXP=200 2025-03-26 PepperX"
call "%PXLIB%" :eq "initialize"
set "SESSION="
for /f "usebackq tokens=1,* delims=: " %%a in (`findstr /i /b /c:"mcp-session-id:" headers.out`) do set "SESSION=%%b"
if defined SESSION ( call "%PXLIB%" :pass "initialize returns MCP-Session-Id" ) else ( call "%PXLIB%" :fail "initialize returns MCP-Session-Id" "no header" )
> req.json echo {"jsonrpc":"2.0","method":"notifications/initialized"}
call :post
set "OUT=!CODE!"
set "EXP=202"
call "%PXLIB%" :eq "notifications/initialized is accepted"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/list"}
call :post
> f.jq echo .result.tools ^| length
call :jb -r
set "OUT=!OUT!"
set "EXP=28"
call "%PXLIB%" :eq "tools/list returns 28 tools"
> f.jq echo [.result.tools[].name] ^| index("pepperx_command") != null
call :jb -r
set "OUT=!OUT!"
set "EXP=true"
call "%PXLIB%" :eq "tools/list includes pepperx_command"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"ping"}
call :post
> f.jq echo .result
call :jb -c
set "OUT=!OUT!"
set "EXP={}"
call "%PXLIB%" :eq "ping returns an empty result"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"echo","arguments":{"message":"hi"}}}
call :post
> f.jq echo .error.code
call :jb -r
set "OUT=!OUT!"
set "EXP=-32602"
call "%PXLIB%" :eq "tools/call echo is refused (no demo tools)"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"pepperx_stats","params":{}}
call :post
> f.jq echo .error.code
call :jb -r
set "OUT=!OUT!"
set "EXP=-32601"
call "%PXLIB%" :eq "bare tool method is refused (tools/call only)"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_stats","arguments":{"verbose":true}}}
call :callerr "undeclared argument is refused" "Tool 'pepperx_stats' arguments has unexpected property 'verbose'"

:: --- containers ---------------------------------------------------------------
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_container_create","arguments":{"name":"%CT%","tags":{"team":"platform"}}}}
call :call "pepperx_container_create"
> f.jq echo .result.content[0].text ^| fromjson ^| .Name
call :jb -r
set "OUT=!OUT!"
set "EXP=%CT%"
call "%PXLIB%" :eq "created container name"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_container_read","arguments":{"container":"%CT%"}}}
call :call "pepperx_container_read"
> f.jq echo .result.content[0].text ^| fromjson ^| .Tags.team
call :jb -r
set "OUT=!OUT!"
set "EXP=platform"
call "%PXLIB%" :eq "container tags"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_container_list","arguments":{"prefix":"%CT%","maxResults":10}}}
call :call "pepperx_container_list"
> f.jq echo .result.content[0].text ^| fromjson ^| [.Objects[].Name] ^| join(",")
call :jb -r
set "OUT=!OUT!"
set "EXP=%CT%"
call "%PXLIB%" :eq "list finds the container"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_container_enumerate","arguments":{"maxResults":10}}}
call :call "pepperx_container_enumerate"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_container_update_tags","arguments":{"container":"%CT%","tags":{"env":"staging"}}}}
call :call "pepperx_container_update_tags"

:: --- objects ------------------------------------------------------------------
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_object_write","arguments":{"container":"%CT%","key":"%KEY%","dataBase64":"aGVsbG8gZnJvbSBNQ1A=","contentType":"text/plain","labels":["note"],"tags":{"source":"mcp"}}}}
call :call "pepperx_object_write"
> f.jq echo .result.content[0].text ^| fromjson ^| "\(.ValueType) \(.SizeBytes)"
call :jb -r
set "OUT=!OUT!"
set "EXP=String 14"
call "%PXLIB%" :eq "write result"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_object_exists","arguments":{"container":"%CT%","key":"%KEY%"}}}
call :call "pepperx_object_exists"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_object_read_metadata","arguments":{"container":"%CT%","key":"%KEY%"}}}
call :call "pepperx_object_read_metadata"
> f.jq echo .result.content[0].text ^| fromjson ^| "\(.ContentType) \(.Labels ^| join(","))"
call :jb -r
set "OUT=!OUT!"
set "EXP=text/plain note"
call "%PXLIB%" :eq "metadata type and labels"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_object_read","arguments":{"container":"%CT%","key":"%KEY%"}}}
call :call "pepperx_object_read"
> f.jq echo .result.content[0].text ^| fromjson ^| .DataBase64
call :jb -r
set "OUT=!OUT!"
set "EXP=aGVsbG8gZnJvbSBNQ1A="
call "%PXLIB%" :eq "read returns the bytes"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_object_update_metadata","arguments":{"container":"%CT%","key":"%KEY%","labels":["note","reviewed"],"tags":{"source":"mcp"}}}}
call :call "pepperx_object_update_metadata"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_object_enumerate","arguments":{"container":"%CT%","maxResults":10}}}
call :call "pepperx_object_enumerate"
> f.jq echo .result.content[0].text ^| fromjson ^| [.Objects[].Key] ^| join(",")
call :jb -r
set "OUT=!OUT!"
set "EXP=%KEY%"
call "%PXLIB%" :eq "enumerate finds the key"

:: --- structured values, commands, transactions --------------------------------
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_object_write","arguments":{"container":"%CT%","key":"user:1","valueType":"Hash","value":{"name":"Ada","visits":"42"}}}}
call :call "pepperx_object_write (hash)"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_object_read","arguments":{"container":"%CT%","key":"user:1"}}}
call :call "pepperx_object_read (hash)"
> f.jq echo .result.content[0].text ^| fromjson ^| .Value
call :jb -c
set "OUT=!OUT!"
set "EXP={"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"name":"Ada","visits":"42"}}"
call "%PXLIB%" :eq "hash envelope"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_command","arguments":{"container":"%CT%","key":"user:1","command":"HINCRBY","arguments":["visits",1]}}}
call :call "pepperx_command HINCRBY"
> f.jq echo .result.content[0].text ^| fromjson ^| .
call :jb -c
set "OUT=!OUT!"
set "EXP={"Reply":43}"
call "%PXLIB%" :eq "HINCRBY reply"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_command","arguments":{"container":"%CT%","command":"PING"}}}
call :callerr "pepperx_command PING is not allowed" "CommandNotAllowed"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_transaction","arguments":{"container":"%CT%","commands":[{"key":"tx","command":"SET","arguments":["5"]},{"key":"tx","command":"INCRBY","arguments":[2]}]}}}
call :call "pepperx_transaction"
> f.jq echo .result.content[0].text ^| fromjson ^| .
call :jb -c
set "OUT=!OUT!"
set "EXP={"Executed":true,"Replies":["OK",7]}"
call "%PXLIB%" :eq "transaction replies"

:: --- search and admin ---------------------------------------------------------
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_search","arguments":{"containers":["%CT%"],"maxResults":10}}}
call :call "pepperx_search"
> f.jq echo .result.content[0].text ^| fromjson ^| .Objects ^| length
call :jb -r
set "OUT=!OUT!"
set "EXP=3"
call "%PXLIB%" :eq "search finds 3 keys"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_stats","arguments":{}}}
call :call "pepperx_stats"
> f.jq echo .result.content[0].text ^| fromjson ^| .Mode
call :jb -r
set "MODE=!OUT!"
echo        node mode: !MODE!
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_nodes","arguments":{}}}
call :call "pepperx_nodes"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_memory_stats","arguments":{}}}
call :call "pepperx_memory_stats"
if not "!MODE!"=="Memory" goto mode_durable
> f.jq echo .result.content[0].text ^| fromjson ^| .Applicable
call :jb -r
set "OUT=!OUT!"
set "EXP=true"
call "%PXLIB%" :eq "memory stats Applicable on a Memory node"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_backup_create","arguments":{"container":"%CT%"}}}
call :callerr "pepperx_backup_create is refused" "NotSupportedInMode"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_backup_list","arguments":{}}}
call :callerr "pepperx_backup_list is refused" "NotSupportedInMode"
goto mode_done
:mode_durable
> f.jq echo .result.content[0].text ^| fromjson ^| .Applicable
call :jb -r
set "OUT=!OUT!"
set "EXP=false"
call "%PXLIB%" :eq "memory stats not Applicable on a Durable node"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_backup_create","arguments":{"name":"mcp-test","container":"%CT%"}}}
call :call "pepperx_backup_create"
> f.jq echo .result.content[0].text ^| fromjson ^| .Id
call :jb -r
set "BACKUPID=!OUT!"
> f.jq echo .result.content[0].text ^| fromjson ^| .State
call :jb -r
set "OUT=!OUT!"
set "EXP=Completed"
call "%PXLIB%" :eq "backup completed"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_backup_delete","arguments":{"backupId":"!BACKUPID!"}}}
call :call "pepperx_backup_delete"
:mode_done

:: --- negative: tool error is surfaced as isError, not a transport fault -------
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_container_read","arguments":{"container":"no-such-container-zzz"}}}
call :callerr "pepperx_container_read (missing) is a tool error" "Container not found."

:: --- cleanup ------------------------------------------------------------------
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_object_delete","arguments":{"container":"%CT%","key":"%KEY%"}}}
call :call "pepperx_object_delete"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_container_delete","arguments":{"container":"%CT%","force":true}}}
call :call "pepperx_container_delete"
set "CODE="
for /f "usebackq delims=" %%c in (`!CURL! -s -o nul -w "%%{http_code}" -X DELETE -H "MCP-Session-Id: !SESSION!" "!EP!" 2^>nul`) do set "CODE=%%c"
set "OUT=!CODE!"
set "EXP=200"
call "%PXLIB%" :eq "DELETE ends the session"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"ping"}
call :post
> f.jq echo .error.code
call :jb -r
set "A=!OUT!"
set "OUT=!CODE! !A!"
set "EXP=404 -32001"
call "%PXLIB%" :eq "ended session is 404"

call "%PXLIB%" :summary
exit /b !errorlevel!

::============================================================================
:: Subroutines
::============================================================================

:post
:: POST req.json with the session id, if any. Body in body.out; sets CODE.
set "SH="
if defined SESSION set "SH=-H "MCP-Session-Id: !SESSION!""
set "CODE="
for /f "usebackq delims=" %%c in (`!CURL! -s -o body.out -D headers.out -w "%%{http_code}" -X POST -H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" !SH! --data-binary @req.json "!EP!" 2^>nul`) do set "CODE=%%c"
exit /b 0

:jb
:: jq over body.out with the filter in f.jq; %* are jq flags. Sets OUT.
set "C=!JQ! %* -f f.jq < body.out 2>nul"
call "%PXLIB%" :cap
exit /b 0

:call
:: %1 = step name. tools/call in req.json must succeed (HTTP 200, result, not isError).
call :post
set "C=!JQ! -r -f state.jq < body.out 2>nul"
call "%PXLIB%" :cap
set "OUT=!CODE! !OUT!"
set "EXP=200 ok"
call "%PXLIB%" :eq "%~1"
exit /b 0

:callerr
:: %1 = step name, %2 = expected start of the tool error text (isError).
call :post
> f.jq echo select(.result.isError == true) ^| .result.content[0].text ^| startswith($p)
set "C=!JQ! -r --arg p "%~2" -f f.jq < body.out 2>nul"
call "%PXLIB%" :cap
set "EXP=true"
call "%PXLIB%" :eq "%~1"
exit /b 0

:usage
echo Usage: McpClientTest.bat [--endpoint URL]
echo   --endpoint URL   MCP Streamable HTTP endpoint ^(default http://localhost:8003/mcp^)
exit /b 2

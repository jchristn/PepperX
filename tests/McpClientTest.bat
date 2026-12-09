@echo off
setlocal enabledelayedexpansion
::============================================================================
:: McpClientTest.bat - exercises the PepperX MCP (Model Context Protocol) surface
:: over the Streamable HTTP transport via cURL. MCP is JSON-RPC 2.0. Runs
:: against a PepperX node directly or through PepperX.Warden.
:: Matches McpClientTest.sh step for step over HTTP; the TCP transport and
:: --replica-endpoint are in McpClientTest.sh only.
::
:: Usage:
::   McpClientTest.bat [--endpoint URL] [--token TOKEN] [--access-key KEY --secret-key SECRET]
::                     [--tenant TENANT_GUID]
::
:: Arguments (all optional):
::   --endpoint URL       MCP Streamable HTTP endpoint. Default: http://localhost:8003/mcp
::   --token TOKEN        Warden session token (POST /v1.0/token).
::   --access-key KEY     Warden credential access key (with --secret-key).
::   --secret-key SECRET  Warden credential secret key.
::   --tenant GUID        Tenant a Warden system administrator acts in.
::
:: Without credentials the endpoint is a PepperX node, which is unauthenticated
:: by design. With --token or --access-key the endpoint is PepperX.Warden's MCP
:: over HTTP port, and the credentials go on every request from a header file
:: (auth.hdr in the work directory), so they never appear on a command line.
:: The principal must be able to create containers in its tenant (TenantAdmin,
:: for example). The script sends initialize, keeps the MCP-Session-Id the
:: reply carries, and sends it on every later request; it ends the session
:: with DELETE. Tool results are
:: checked exactly with jq. cURL and jq come from PEPPERX_CLIENT_CURL /
:: PEPPERX_CLIENT_JQ, the PATH, or the images pinned in tests\clients.env.
:: Exits 0 when every step passes, 1 on a mismatch, 2 on bad arguments, and 3
:: when cURL or jq is unavailable.
::============================================================================

set "PXLIB=%~dp0clients-lib.bat"
set "ENDPOINT=http://localhost:8003/mcp"
set "TOKEN="
set "ACCESS_KEY="
set "SECRET_KEY="
set "TENANT="

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--endpoint"   ( set "ENDPOINT=%~2" & shift & shift & goto parse )
if /i "%~1"=="--token"      ( set "TOKEN=%~2" & shift & shift & goto parse )
if /i "%~1"=="--access-key" ( set "ACCESS_KEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--secret-key" ( set "SECRET_KEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--tenant"     ( set "TENANT=%~2" & shift & shift & goto parse )
if /i "%~1"=="--help"       ( goto usage )
echo Unknown argument: %~1
goto usage
:parsed
if "%ENDPOINT:~-1%"=="/" set "ENDPOINT=%ENDPOINT:~0,-1%"
if /i "%ENDPOINT:~0,6%"=="tcp://" ( echo MCP over TCP is tested by McpClientTest.sh. & exit /b 2 )
if defined TOKEN if defined ACCESS_KEY ( echo Use --token or --access-key, not both. & exit /b 2 )
if defined ACCESS_KEY if not defined SECRET_KEY ( echo --access-key needs --secret-key. & exit /b 2 )
set "WARDEN=0"
if defined TOKEN set "WARDEN=1"
if defined ACCESS_KEY set "WARDEN=1"
if "%WARDEN%"=="0" if defined TENANT ( echo --tenant needs --token or --access-key. & exit /b 2 )
:: A Warden tenant principal sees neither the system administrator tools nor
:: their results; a system administrator (--tenant) sees what the node serves.
set "TENANTVIEW=0"
if "%WARDEN%"=="1" if not defined TENANT set "TENANTVIEW=1"

call "%PXLIB%" :loadenv
call "%PXLIB%" :work
call "%PXLIB%" :require CURL || exit /b 3
call "%PXLIB%" :require JQ || exit /b 3
call "%PXLIB%" :url CURL "%ENDPOINT%"
set "EP=!PX_URL!"
set "CURL=!PX_CMD_CURL!"
set "JQ=!PX_CMD_JQ!"
set "SESSION="
set "AUTH="
if "%WARDEN%"=="0" goto auth_done
:: Credentials for cURL live in a header file in the work directory.
type nul > auth.hdr
if defined TOKEN >> auth.hdr echo Authorization: Bearer !TOKEN!
if defined ACCESS_KEY >> auth.hdr echo x-access-key: !ACCESS_KEY!
if defined ACCESS_KEY >> auth.hdr echo x-secret-key: !SECRET_KEY!
if defined TENANT >> auth.hdr echo x-tenant-guid: !TENANT!
set "AUTH=-H @auth.hdr"
:auth_done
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

:: --- Warden authentication -------------------------------------------------------
if "%WARDEN%"=="0" goto warden_auth_done
type nul > none.hdr
> req.json echo {"jsonrpc":"2.0","id":1,"method":"ping"}
call :post_with none.hdr
> f.jq echo .error.code
call :jb -r
set "A=!OUT!"
set "OUT=!CODE! !A!"
set "EXP=401 -32040"
call "%PXLIB%" :eq "request without credentials is 401"
type nul > bad.hdr
if defined TOKEN >> bad.hdr echo Authorization: Bearer wt1.not-a-token
if defined ACCESS_KEY >> bad.hdr echo x-access-key: !ACCESS_KEY!
if defined ACCESS_KEY >> bad.hdr echo x-secret-key: secret_wrong
call :post_with bad.hdr
call :jb -r
set "A=!OUT!"
set "OUT=!CODE! !A!"
set "EXP=401 -32040"
call "%PXLIB%" :eq "bad credentials are 401"
:warden_auth_done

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
if "%TENANTVIEW%"=="0" goto tools_all
set "EXP=24"
call "%PXLIB%" :eq "tools/list returns 24 tools"
> f.jq echo [.result.tools[].name ^| select(. == "pepperx_stats" or . == "pepperx_nodes" or startswith("pepperx_memory_"))]
call :jb -c
set "OUT=!OUT!"
set "EXP=[]"
call "%PXLIB%" :eq "tools/list hides the system administrator tools"
goto tools_done
:tools_all
set "EXP=29"
call "%PXLIB%" :eq "tools/list returns 29 tools"
:tools_done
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
if "%WARDEN%"=="0" goto undeclared_node
:: Warden answers pepperx_container_list itself and checks its arguments.
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_container_list","arguments":{"verbose":true}}}
call :callerr "undeclared argument is refused" "BadRequest: Arguments have unexpected property 'verbose'"
goto undeclared_done
:undeclared_node
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_stats","arguments":{"verbose":true}}}
call :callerr "undeclared argument is refused" "Tool 'pepperx_stats' arguments has unexpected property 'verbose'"
:undeclared_done

:: --- containers ---------------------------------------------------------------
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_container_create","arguments":{"name":"%CT%","tags":{"team":"platform"}}}}
call :call "pepperx_container_create"
> f.jq echo .result.content[0].text ^| fromjson ^| .Name
call :jb -r
set "OUT=!OUT!"
set "EXP=%CT%"
call "%PXLIB%" :eq "created container name"
if "%WARDEN%"=="0" goto id_done
> f.jq echo .result.content[0].text ^| fromjson ^| .Id[0:4]
call :jb -r
set "OUT=!OUT!"
set "EXP=wct_"
call "%PXLIB%" :eq "container Id is Warden's (wct_)"
:id_done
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
if "%TENANTVIEW%"=="0" goto admin_tools
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_stats","arguments":{}}}
call :rpcerr "pepperx_stats is for system administrators" "-32041"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_nodes","arguments":{}}}
call :rpcerr "pepperx_nodes is for system administrators" "-32041"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_memory_stats","arguments":{}}}
call :rpcerr "pepperx_memory_stats is for system administrators" "-32041"
:: A tenant cannot read the node's mode; a backup of its container tells it.
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_backup_create","arguments":{"name":"mcp-test","container":"%CT%"}}}
call :post
> f.jq echo if .result.isError == true then (.result.content[0].text ^| split(":")[0]) elif .result != null then "ok" else "error" end
call :jb -r
set "MODE=unknown"
if "!OUT!"=="NotSupportedInMode" set "MODE=Memory"
if "!OUT!"=="ok" set "MODE=Durable"
echo        node mode: !MODE! ^(from pepperx_backup_create^)
if "!MODE!"=="Memory" ( call "%PXLIB%" :pass "pepperx_backup_create is refused" & goto mode_done )
if "!MODE!"=="unknown" ( call "%PXLIB%" :fail "pepperx_backup_create" "http !CODE!" & goto mode_done )
goto durable_backup
:admin_tools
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
if "%WARDEN%"=="1" goto mode_done
:: Warden answers pepperx_backup_list from its own records.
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
:durable_backup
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
if "%WARDEN%"=="1" ( call :callerr "pepperx_container_read (missing) is a tool error" "NotFound: The container does not exist." ) else ( call :callerr "pepperx_container_read (missing) is a tool error" "Container not found." )

:: --- cleanup ------------------------------------------------------------------
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_object_delete","arguments":{"container":"%CT%","key":"%KEY%"}}}
call :call "pepperx_object_delete"
> req.json echo {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_container_delete","arguments":{"container":"%CT%","force":true}}}
call :call "pepperx_container_delete"
set "CODE="
for /f "usebackq delims=" %%c in (`!CURL! -s -o nul -w "%%{http_code}" -X DELETE !AUTH! -H "MCP-Session-Id: !SESSION!" "!EP!" 2^>nul`) do set "CODE=%%c"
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
for /f "usebackq delims=" %%c in (`!CURL! -s -o body.out -D headers.out -w "%%{http_code}" -X POST -H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" !AUTH! !SH! --data-binary @req.json "!EP!" 2^>nul`) do set "CODE=%%c"
exit /b 0

:post_with
:: %1 = header file with other credentials (empty for none). POST req.json
:: without a session. Body in body.out; sets CODE.
set "CODE="
for /f "usebackq delims=" %%c in (`!CURL! -s -o body.out -w "%%{http_code}" -X POST -H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" -H @%~1 --data-binary @req.json "!EP!" 2^>nul`) do set "CODE=%%c"
exit /b 0

:rpcerr
:: %1 = step name, %2 = expected JSON-RPC error code for req.json.
call :post
> f.jq echo .error.code
call :jb -r
set "OUT=!OUT!"
set "EXP=%~2"
call "%PXLIB%" :eq "%~1"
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
echo Usage: McpClientTest.bat [--endpoint URL] [--token TOKEN ^| --access-key KEY --secret-key SECRET] [--tenant GUID]
echo   --endpoint URL       MCP Streamable HTTP endpoint ^(default http://localhost:8003/mcp^)
echo   --token TOKEN        Warden session token
echo   --access-key KEY     Warden credential access key ^(with --secret-key^)
echo   --secret-key SECRET  Warden credential secret key
echo   --tenant GUID        Tenant a Warden system administrator acts in
exit /b 2

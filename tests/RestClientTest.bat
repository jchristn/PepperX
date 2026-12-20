@echo off
setlocal enabledelayedexpansion
::============================================================================
:: RestClientTest.bat - exercises the PepperX native REST API surface via cURL
:: and jq. Matches RestClientTest.sh step for step.
::
:: Usage:
::   RestClientTest.bat [--endpoint URL]
::
:: Arguments (all optional):
::   --endpoint URL   Base REST endpoint. Default: http://localhost:8000
::
:: PepperX REST is unauthenticated by design, so no credentials are required.
:: The node's mode (Durable or Memory) is read from GET / and picks the
:: expectations for the memory and backup routes. cURL and jq come from
:: PEPPERX_CLIENT_CURL / PEPPERX_CLIENT_JQ, the PATH, or the images pinned in
:: tests\clients.env. Exits 0 when every step passes, 1 on a mismatch, 2 on bad
:: arguments, and 3 when cURL or jq is unavailable.
::============================================================================

set "PXLIB=%~dp0clients-lib.bat"
set "ENDPOINT=http://localhost:8000"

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
set "EXTRA="
set "CT=resttest%RANDOM%%RANDOM%"

call "%PXLIB%" :describe CURL
set "DCURL=!PX_DESC!"
call "%PXLIB%" :describe JQ
echo Running REST client tests against %ENDPOINT%
echo curl: !DCURL!    jq: !PX_DESC!
echo Test container: %CT%
echo.

:: --- health / discovery -------------------------------------------------------
set "EXTRA="
call :req "GET / (server info)" 200 GET "/"
> f.jq echo .Name
call :jb -r
set "EXP=PepperX"
call "%PXLIB%" :eq "GET / names PepperX"
> f.jq echo .Mode
call :jb -r
set "MODE=!OUT!"
echo        node mode: !MODE!
set "EXTRA="
call :req "GET /v1.0/api/health" 200 GET "/v1.0/api/health"
> f.jq echo "\(.Status) \(.Mode)"
call :jb -r
set "EXP=Healthy !MODE!"
call "%PXLIB%" :eq "health is Healthy in the node's mode"
set "EXTRA="
call :req "GET /openapi.json" 200 GET "/openapi.json"
> f.jq echo .openapi ^| split(".")[0]
call :jb -r
set "EXP=3"
call "%PXLIB%" :eq "OpenAPI is version 3"
> f.jq echo .paths ^| has("/v1.0/containers/{container}/command")
call :jb -r
set "EXP=true"
call "%PXLIB%" :eq "OpenAPI lists the command route"

:: --- container lifecycle ------------------------------------------------------
> req.json echo {"Name":"%CT%","Tags":{"team":"platform"}}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "PUT /v1.0/containers (create)" 201 PUT "/v1.0/containers"
> f.jq echo .Name
call :jb -r
set "EXP=%CT%"
call "%PXLIB%" :eq "created container name"
set "EXTRA="
call :req "GET /v1.0/containers/{c}" 200 GET "/v1.0/containers/%CT%"
> f.jq echo .Tags.team
call :jb -r
set "EXP=platform"
call "%PXLIB%" :eq "container tags"
set "EXTRA="
call :req "HEAD /v1.0/containers/{c}" 200 HEAD "/v1.0/containers/%CT%"
set "EXTRA="
call :req "GET /v1.0/containers (list)" 200 GET "/v1.0/containers"
> f.jq echo .Objects[] ^| select(.Name == $c) ^| .Name
call :jb -r --arg c %CT%
set "EXP=%CT%"
call "%PXLIB%" :eq "list includes the container"
> req.json echo {"MaxResults":10}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST /v1.0/containers/enumerate" 200 POST "/v1.0/containers/enumerate"
> req.json echo {"team":"platform","env":"staging"}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "PUT /v1.0/containers/{c}/tags" 200 PUT "/v1.0/containers/%CT%/tags"
set "EXTRA="
call :req "GET /v1.0/containers/{c}/cache" 200 GET "/v1.0/containers/%CT%/cache"
> req.json echo {"Enabled":true,"Policy":"LRU","MaxObjects":500,"MaxMemoryBytes":0,"EvictCount":5,"MaxCacheableObjectBytes":1048576}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "PUT /v1.0/containers/{c}/cache" 200 PUT "/v1.0/containers/%CT%/cache"
> f.jq echo .MaxObjects
call :jb -r
set "EXP=500"
call "%PXLIB%" :eq "cache MaxObjects applied"

:: --- object lifecycle ---------------------------------------------------------
> payload.bin echo hello pepperx
call "%PXLIB%" :md5 payload.bin PAYLOAD_MD5
set "EXTRA=-H "Content-Type: text/plain" --data-binary @payload.bin"
call :req "PUT object (raw body)" 201 PUT "/v1.0/containers/%CT%/object?key=hello.txt"
> f.jq echo "\(.Md5) \(.ValueType)"
call :jb -r
set "EXP=!PAYLOAD_MD5! String"
call "%PXLIB%" :eq "write result Md5 and ValueType"
set "EXTRA="
call :req "GET object" 200 GET "/v1.0/containers/%CT%/object?key=hello.txt"
fc /b payload.bin body.out >nul 2>&1
call "%PXLIB%" :ok "GET object body matches" !errorlevel!
set "EXTRA=-H "Range: bytes=0-4""
call :req "GET object (Range)" 206 GET "/v1.0/containers/%CT%/object?key=hello.txt"
set "C=type body.out"
call "%PXLIB%" :cap
set "EXP=hello"
call "%PXLIB%" :eq "ranged body"
set "EXTRA="
call :req "HEAD object" 200 HEAD "/v1.0/containers/%CT%/object?key=hello.txt"
call :hdr x-pepperx-md5
set "OUT=!HV!"
set "EXP=!PAYLOAD_MD5!"
call "%PXLIB%" :eq "HEAD x-pepperx-md5"
set "EXTRA="
call :req "GET object metadata" 200 GET "/v1.0/containers/%CT%/object/metadata?key=hello.txt"
> f.jq echo .ContentType
call :jb -r
set "EXP=text/plain"
call "%PXLIB%" :eq "metadata ContentType"
> req.json echo {"Labels":["metric","cpu"],"Tags":{"reviewed":"true"},"ClearObject":false}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "PUT object metadata (update)" 200 PUT "/v1.0/containers/%CT%/object/metadata?key=hello.txt"
set "EXTRA="
call :req "GET object metadata (after update)" 200 GET "/v1.0/containers/%CT%/object/metadata?key=hello.txt"
> f.jq echo .Labels ^| join(",")
call :jb -r
set "EXP=metric,cpu"
call "%PXLIB%" :eq "metadata labels"
> req.json echo {"ContentType":"text/plain","DataBase64":"aGVsbG8="}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST object (JSON body)" 201 POST "/v1.0/containers/%CT%/object?key=json1"
set "EXTRA="
call :req "GET object (JSON body result)" 200 GET "/v1.0/containers/%CT%/object?key=json1"
set "C=type body.out"
call "%PXLIB%" :cap
set "EXP=hello"
call "%PXLIB%" :eq "JSON body stored the decoded bytes"
set "EXTRA="
call :req "GET objects (list)" 200 GET "/v1.0/containers/%CT%/objects?maxResults=10"

:: --- structured values (envelopes) --------------------------------------------
> req.json echo {"Type":"Hash","Value":{"name":"Ada","visits":"42"}}
set "EXTRA=-H "Content-Type: application/vnd.pepperx.value+json" --data-binary @req.json"
call :req "PUT hash envelope" 201 PUT "/v1.0/containers/%CT%/object?key=user:1"
> f.jq echo "\(.ValueType) \(.MemberCount)"
call :jb -r
set "EXP=Hash 2"
call "%PXLIB%" :eq "envelope write result"
set "EXTRA="
call :req "GET hash envelope" 200 GET "/v1.0/containers/%CT%/object?key=user:1"
set "C=type body.out"
call "%PXLIB%" :cap
set "EXP={"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"name":"Ada","visits":"42"}}"
call "%PXLIB%" :eq "envelope read is exact"
set "EXTRA="
call :req "HEAD hash" 200 HEAD "/v1.0/containers/%CT%/object?key=user:1"
call :hdr x-pepperx-value-type
set "OUT=!HV!"
call :hdr x-pepperx-member-count
set "OUT=!OUT! !HV!"
set "EXP=Hash 2"
call "%PXLIB%" :eq "HEAD value type and member count"
> req.json echo {"ValueType":"List","Value":["a","b","c"]}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST list (inner Value)" 201 POST "/v1.0/containers/%CT%/object?key=queue"
set "EXTRA="
call :req "GET list page" 200 GET "/v1.0/containers/%CT%/object?key=queue&offset=1&count=1"
set "C=type body.out"
call "%PXLIB%" :cap
set "EXP={"Type":"List","Encoding":"Utf8","Count":3,"Value":["b"]}"
call "%PXLIB%" :eq "list page is exact"

:: --- command interface --------------------------------------------------------
> req.json echo {"Command":"HINCRBY","Arguments":["visits",1]}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST command HINCRBY" 200 POST "/v1.0/containers/%CT%/command?key=user:1"
> f.jq echo .
call :jb -c
set "EXP={"Reply":43}"
call "%PXLIB%" :eq "HINCRBY reply"
> req.json echo {"Command":"HGETALL"}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST command HGETALL" 200 POST "/v1.0/containers/%CT%/command?key=user:1"
> f.jq echo .
call :jb -c
set "EXP={"Reply":{"name":"Ada","visits":"43"}}"
call "%PXLIB%" :eq "HGETALL reply is a map"
> req.json echo {"Command":"GET"}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST command WRONGTYPE is 400" 400 POST "/v1.0/containers/%CT%/command?key=user:1"
> f.jq echo "\(.Error) \(.Message)"
call :jb -r
set "EXP=CommandError WRONGTYPE Operation against a key holding the wrong kind of value"
call "%PXLIB%" :eq "WRONGTYPE text"
> req.json echo {"Command":"PING"}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST command PING is not allowed" 400 POST "/v1.0/containers/%CT%/command"
> f.jq echo .Error
call :jb -r
set "EXP=CommandNotAllowed"
call "%PXLIB%" :eq "PING refusal"
> req.json echo {"Commands":[{"Key":"tx","Command":"SET","Arguments":["5"]},{"Key":"tx","Command":"INCRBY","Arguments":[2]}]}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST transaction (commit)" 200 POST "/v1.0/containers/%CT%/transaction"
> f.jq echo .
call :jb -c
set "EXP={"Executed":true,"Replies":["OK",7]}"
call "%PXLIB%" :eq "transaction replies"
> req.json echo {"Watch":[{"Key":"tx","Version":0}],"Commands":[{"Key":"tx","Command":"INCR"}]}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST transaction (stale watch)" 200 POST "/v1.0/containers/%CT%/transaction"
> f.jq echo .
call :jb -c
set "EXP={"Executed":false,"Replies":null}"
call "%PXLIB%" :eq "stale watch does not execute"

:: --- search -------------------------------------------------------------------
> req.json echo {"MaxResults":100}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST search in container" 200 POST "/v1.0/containers/%CT%/objects/enumerate"
> f.jq echo [.Objects[].Key] ^| sort ^| join(" ")
call :jb -r
set "EXP=hello.txt json1 queue tx user:1"
call "%PXLIB%" :eq "search in container keys"
> req.json echo {"MaxResults":10,"Prefix":"user:"}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST search all containers" 200 POST "/v1.0/objects/enumerate"
set "EXTRA="
call :req "GET indexes (none)" 200 GET "/v1.0/containers/%CT%/indexes"
> f.jq echo .
call :jb -c
set "EXP={"Indexes":[]}"
call "%PXLIB%" :eq "no indexes"
> req.json echo {"Command":"FT.CREATE","Arguments":["idx:users","ON","HASH","PREFIX","1","user:","SCHEMA","name","TEXT"]}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "FT.CREATE via command" 200 POST "/v1.0/containers/%CT%/command"
set "EXTRA="
call :req "GET indexes" 200 GET "/v1.0/containers/%CT%/indexes"
> f.jq echo .
call :jb -c
set "EXP={"Indexes":["idx:users"]}"
call "%PXLIB%" :eq "index listed"
set "EXTRA="
call :req "GET index details" 200 GET "/v1.0/containers/%CT%/indexes/idx:users"
> f.jq echo .index_name
call :jb -r
set "EXP=idx:users"
call "%PXLIB%" :eq "index name"
set "EXTRA="
call :req "GET missing index is 404" 404 GET "/v1.0/containers/%CT%/indexes/idx:nosuch"
> req.json echo {"Command":"FT.DROPINDEX","Arguments":["idx:users"]}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "FT.DROPINDEX via command" 200 POST "/v1.0/containers/%CT%/command"

:: --- multipart uploads (native REST) ------------------------------------------
> mppart.bin echo REST multipart body
set "EXTRA="
call :req "POST initiate multipart" 201 POST "/v1.0/containers/%CT%/multipart-uploads?key=mpkey&contentType=application/octet-stream"
> f.jq echo .UploadId
call :jb -r
set "UPLOADID=!OUT!"
set "EXTRA=--data-binary @mppart.bin"
call :req "PUT upload part 1" 200 PUT "/v1.0/containers/%CT%/multipart-uploads/!UPLOADID!/parts/1"
> f.jq echo .ETag
call :jb -r
set "PARTETAG=!OUT!"
set "EXTRA="
call :req "GET list parts" 200 GET "/v1.0/containers/%CT%/multipart-uploads/!UPLOADID!/parts"
> f.jq echo [.Parts[].PartNumber] ^| join(",")
call :jb -r
set "EXP=1"
call "%PXLIB%" :eq "list parts shows part 1"
> req.json echo {"Parts":[{"PartNumber":1,"ETag":"!PARTETAG!"}]}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST complete multipart" 200 POST "/v1.0/containers/%CT%/multipart-uploads/!UPLOADID!/complete"
set "EXTRA="
call :req "GET assembled object" 200 GET "/v1.0/containers/%CT%/object?key=mpkey"
fc /b mppart.bin body.out >nul 2>&1
call "%PXLIB%" :ok "assembled object body matches" !errorlevel!
set "EXTRA="
call :req "DELETE assembled object" 204 DELETE "/v1.0/containers/%CT%/object?key=mpkey"
set "EXTRA="
call :req "POST initiate multipart (abort)" 201 POST "/v1.0/containers/%CT%/multipart-uploads?key=mpabort"
> f.jq echo .UploadId
call :jb -r
set "UPLOADID3=!OUT!"
set "EXTRA="
call :req "GET list-uploads (present)" 200 GET "/v1.0/containers/%CT%/multipart-uploads"
set "HAYFILE=body.out"
set "EXP=mpabort"
call "%PXLIB%" :has "list-uploads shows mpabort"
set "EXTRA="
call :req "DELETE abort upload" 204 DELETE "/v1.0/containers/%CT%/multipart-uploads/!UPLOADID3!"
set "EXTRA="
call :req "GET list-uploads (after abort)" 200 GET "/v1.0/containers/%CT%/multipart-uploads"
set "HAYFILE=body.out"
set "EXP=mpabort"
call "%PXLIB%" :hasnt "list-uploads no longer shows mpabort"
set "EXTRA="
call :req "GET multipart-uploads missing container 404" 404 GET "/v1.0/containers/no-such-mpu-zzz/multipart-uploads"

:: --- admin, settings, memory --------------------------------------------------
set "EXTRA="
call :req "GET /v1.0/admin/stats" 200 GET "/v1.0/admin/stats"
set "EXTRA="
call :req "GET /v1.0/admin/nodes" 200 GET "/v1.0/admin/nodes"
set "EXTRA="
call :req "GET /v1.0/admin/settings" 200 GET "/v1.0/admin/settings"
> f.jq echo .Mode
call :jb -r
set "EXP=!MODE!"
call "%PXLIB%" :eq "settings report the mode"
set "HAYFILE=body.out"
set "EXP=SecretKey"
call "%PXLIB%" :hasnt "settings carry no S3 secret key"
set "HAYFILE=body.out"
set "EXP=AccessKey"
call "%PXLIB%" :hasnt "settings carry no S3 access key"
if not "!MODE!"=="Memory" goto clustersettings_durable
set "EXTRA="
call :req "GET /v1.0/admin/settings/cluster is refused" 409 GET "/v1.0/admin/settings/cluster"
goto clustersettings_done
:clustersettings_durable
set "EXTRA="
call :req "GET /v1.0/admin/settings/cluster" 200 GET "/v1.0/admin/settings/cluster"
> f.jq echo .Controllers[0] == null
call :jb -r
set "EXP=false"
call "%PXLIB%" :eq "settings of the cluster list the controllers"
:clustersettings_done
set "EXTRA="
call :req "GET /v1.0/admin/memory" 200 GET "/v1.0/admin/memory"
set "EXTRA="
call :req "GET /v1.0/admin/memory/top-keys" 200 GET "/v1.0/admin/memory/top-keys?count=5"
if not "!MODE!"=="Memory" goto topkeys_durable
> f.jq echo .Applicable
call :jb -r
set "EXP=true"
call "%PXLIB%" :eq "top-keys Applicable on a Memory node"
goto topkeys_done
:topkeys_durable
> f.jq echo .Applicable
call :jb -r
set "EXP=false"
call "%PXLIB%" :eq "top-keys not Applicable on a Durable node"
:topkeys_done

:: --- backups (Durable only; Memory answers 409) -------------------------------
if not "!MODE!"=="Durable" goto backups_memory
> req.json echo {"Name":"rest-test","Container":"%CT%"}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST /v1.0/backups (create)" 201 POST "/v1.0/backups"
> f.jq echo .Id
call :jb -r
set "BACKUPID=!OUT!"
> f.jq echo .State
call :jb -r
set "EXP=Completed"
call "%PXLIB%" :eq "backup completed"
set "EXTRA="
call :req "GET /v1.0/backups (list)" 200 GET "/v1.0/backups?container=%CT%"
> f.jq echo .Objects[0].Id
call :jb -r
set "EXP=!BACKUPID!"
call "%PXLIB%" :eq "backup listed"
set "EXTRA="
call :req "GET /v1.0/backups/{id}" 200 GET "/v1.0/backups/!BACKUPID!"
set "EXTRA="
call :req "DELETE /v1.0/backups/{id}" 204 DELETE "/v1.0/backups/!BACKUPID!"
goto backups_done
:backups_memory
> req.json echo {"Container":"%CT%"}
set "EXTRA=-H "Content-Type: application/json" --data-binary @req.json"
call :req "POST /v1.0/backups is refused" 409 POST "/v1.0/backups"
> f.jq echo .Error
call :jb -r
set "EXP=NotSupportedInMode"
call "%PXLIB%" :eq "refusal names the mode"
set "EXTRA="
call :req "GET /v1.0/backups is refused" 409 GET "/v1.0/backups"
set "EXTRA="
call :req "GET /v1.0/backups/{id} is refused" 409 GET "/v1.0/backups/bkp_none"
set "EXTRA="
call :req "DELETE /v1.0/backups/{id} is refused" 409 DELETE "/v1.0/backups/bkp_none"
:backups_done

:: --- request history ----------------------------------------------------------
set "EXTRA="
call :req "GET /v1.0/api/request-history" 200 GET "/v1.0/api/request-history"
set "EXTRA="
call :req "GET /v1.0/api/request-history/summary" 200 GET "/v1.0/api/request-history/summary"

:: --- negative path ------------------------------------------------------------
set "EXTRA="
call :req "GET missing container is 404" 404 GET "/v1.0/containers/no-such-container-zzz"

:: --- cleanup ------------------------------------------------------------------
set "EXTRA="
call :req "DELETE object" 204 DELETE "/v1.0/containers/%CT%/object?key=hello.txt"
set "EXTRA="
call :req "GET deleted object is 404" 404 GET "/v1.0/containers/%CT%/object?key=hello.txt"
set "EXTRA="
call :req "DELETE container (force)" 204 DELETE "/v1.0/containers/%CT%?force=true"

call "%PXLIB%" :summary
exit /b !errorlevel!

::============================================================================
:: Subroutines
::============================================================================

:req
:: %1 = step name, %2 = expected HTTP status, %3 = method, %4 = path.
:: Extra curl arguments come from EXTRA. Body in body.out, headers in headers.out.
set "M=-X %~3"
if /i "%~3"=="HEAD" set "M=--head"
set "CODE="
for /f "usebackq delims=" %%c in (`!CURL! -s -o body.out -D headers.out -w "%%{http_code}" !M! !EXTRA! "!EP!%~4" 2^>nul`) do set "CODE=%%c"
set "OUT=!CODE!"
set "EXP=%~2"
call "%PXLIB%" :eq "%~1"
set "EXTRA="
exit /b 0

:jb
:: jq over body.out with the filter in f.jq; %* are jq flags. Sets OUT.
set "C=!JQ! %* -f f.jq < body.out 2>nul"
call "%PXLIB%" :cap
exit /b 0

:hdr
:: %1 = header name. Sets HV to its value in headers.out.
set "HV="
for /f "usebackq tokens=1,* delims=:" %%a in (`findstr /i /b /c:"%~1:" headers.out`) do set "HV=%%b"
if defined HV set "HV=!HV:~1!"
exit /b 0

:usage
echo Usage: RestClientTest.bat [--endpoint URL]
echo   --endpoint URL   Base REST endpoint ^(default http://localhost:8000^)
exit /b 2

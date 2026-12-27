# The walkthroughs of docs/MULTIPROTOCOL_STORAGE_LAYOUT.md (archive/FILE_PROTOCOLS_PLAN.md FP26): Python clients for every
# protocol. Build with tests/files/storage-layout as the context (run.sh does).
FROM python:3.13-slim-bookworm

RUN pip install --no-cache-dir "psycopg[binary]==3.2.*" "smbprotocol==1.18.0" "websockets==15.*"

COPY observe.py clients.py nfs3.py /opt/pxlayout/
WORKDIR /opt/pxlayout
ENTRYPOINT ["python3", "/opt/pxlayout/observe.py"]

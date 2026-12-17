# Context: tests/redis-py
ARG PYTHON_IMAGE
FROM ${PYTHON_IMAGE}
ARG REDIS_PY_VERSION
RUN pip install --quiet --disable-pip-version-check --no-cache-dir "redis==${REDIS_PY_VERSION}"
COPY locks.py /app/
ENTRYPOINT ["python", "-I", "/app/locks.py"]

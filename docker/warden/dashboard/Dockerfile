# PepperX Warden dashboard (W16.12).
#
# A static single-page app served by nginx. The browser talks to Warden's management API and data plane
# directly, so the container serves files and nothing else. Both server URLs are written to config.json at
# container start (entrypoint.sh), so one image serves any deployment.
#
# Build from the repository root:
#   docker build -f docker/warden/dashboard/Dockerfile -t pepperx-warden-dashboard .

FROM node:22-alpine AS build

WORKDIR /build

# Manifests first, so a source-only change keeps the dependency layer.
COPY dashboard/warden/package.json dashboard/warden/package-lock.json* ./
RUN npm ci --no-audit --no-fund

COPY dashboard/warden/ ./
RUN npm run build

FROM nginx:1.27-alpine AS runtime

LABEL org.opencontainers.image.title="PepperX Warden Dashboard" \
      org.opencontainers.image.description="Administrative console for PepperX Warden" \
      org.opencontainers.image.licenses="MIT"

# curl for the health check (W16.12 asks for it; busybox wget is also present).
RUN apk add --no-cache curl

COPY --from=build /build/dist /usr/share/nginx/html
COPY docker/warden/dashboard/nginx.conf /etc/nginx/conf.d/default.conf
COPY docker/warden/dashboard/entrypoint.sh /entrypoint.sh
RUN chmod +x /entrypoint.sh

# Browser-reachable URLs. Override per deployment, for example:
#   docker run -e WARDEN_MANAGEMENT_URL=https://warden.example.com:9000 ...
ENV WARDEN_MANAGEMENT_URL=http://127.0.0.1:9000 \
    WARDEN_DATA_URL=http://127.0.0.1:8000 \
    WARDEN_S3_URL=http://127.0.0.1:8001 \
    WARDEN_GRAFANA_URL=http://127.0.0.1:3001 \
    WARDEN_GRAFANA_CREDENTIALS= \
    WARDEN_EDGE_UI_URL=http://127.0.0.1:3002 \
    WARDEN_PROMETHEUS_URL= \
    WARDEN_TEMPO_URL= \
    WARDEN_DEV_CREDENTIALS=[]

EXPOSE 80

# 127.0.0.1, not a host name: nginx listens on IPv4, and the name could resolve to ::1 first.
HEALTHCHECK --interval=30s --timeout=3s --start-period=5s --retries=3 \
    CMD curl --fail --silent http://127.0.0.1/health || exit 1

ENTRYPOINT ["/entrypoint.sh"]

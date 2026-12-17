# Context: tests/script-clients
ARG NODE_IMAGE
FROM ${NODE_IMAGE}
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund --loglevel=error
COPY check.mjs ./
ENTRYPOINT ["node", "/app/check.mjs"]

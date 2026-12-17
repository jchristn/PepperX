ARG GO_IMAGE
FROM ${GO_IMAGE}
ARG ASYNQ_VERSION
WORKDIR /app
RUN go mod init scriptmatrix && go get "github.com/hibiken/asynq@${ASYNQ_VERSION}"
COPY main.go ./
RUN go mod tidy && go list -m "github.com/hibiken/asynq" | grep -F "${ASYNQ_VERSION}" && go vet . && go build -o /usr/local/bin/check .
ENTRYPOINT ["/usr/local/bin/check"]

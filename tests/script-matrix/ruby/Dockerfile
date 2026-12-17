ARG RUBY_IMAGE
FROM ${RUBY_IMAGE}
ARG SIDEKIQ_VERSION
ARG REDIS_CLIENT_VERSION
RUN gem install --no-document "redis-client:${REDIS_CLIENT_VERSION}" "sidekiq:${SIDEKIQ_VERSION}"
COPY check.rb /app/
ENTRYPOINT ["ruby", "/app/check.rb"]

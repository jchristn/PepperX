ARG MAVEN_IMAGE
FROM ${MAVEN_IMAGE}
ARG REDISSON_VERSION
ENV REDISSON_VERSION=${REDISSON_VERSION}
WORKDIR /app
COPY pom.xml ./
COPY src ./src
RUN mvn -q -B package dependency:copy-dependencies -DoutputDirectory=target/lib
ENTRYPOINT ["java", "-Xmx512m", "-Dorg.slf4j.simpleLogger.defaultLogLevel=error", "-cp", "/app/target/classes:/app/target/lib/*", "ScriptMatrix"]

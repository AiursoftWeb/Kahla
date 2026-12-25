ARG CSPROJ_PATH="./src/Aiursoft.Kahla/"
ARG PROJ_NAME="Aiursoft.Kahla"

# ============
# Prepare NPM Environment
FROM --platform=$BUILDPLATFORM hub.aiursoft.com/node:24-alpine AS npm-env
ARG CSPROJ_PATH
ARG NPM_REGISTRY=https://registry.npmjs.org/
WORKDIR /src
# Only copy package files to take advantage of Docker cache
COPY ${CSPROJ_PATH}wwwroot/package.json ${CSPROJ_PATH}wwwroot/package-lock.json ${CSPROJ_PATH}wwwroot/.npmrc* /src/${CSPROJ_PATH}wwwroot/
RUN npm ci --registry "$NPM_REGISTRY" --prefix "${CSPROJ_PATH}wwwroot" --loglevel verbose

# Build frontend (slims node_modules to only "keep" declared packages)
COPY ${CSPROJ_PATH}wwwroot/build.mjs /src/${CSPROJ_PATH}wwwroot/build.mjs
RUN npm run build --prefix "${CSPROJ_PATH}wwwroot"

# ============
# Prepare Angular Consumer Frontend Environment
FROM --platform=$BUILDPLATFORM hub.aiursoft.com/node:24-alpine AS angular-env
ARG FRONTEND_PATH="./src/Aiursoft.Kahla.Frontend/"
ARG NPM_REGISTRY=https://registry.npmjs.org/
WORKDIR /src
COPY ${FRONTEND_PATH}package.json ${FRONTEND_PATH}package-lock.json ${FRONTEND_PATH}.npmrc* /src/${FRONTEND_PATH}
RUN npm ci --include=dev --registry "$NPM_REGISTRY" --prefix "${FRONTEND_PATH}" --loglevel verbose
COPY ${FRONTEND_PATH}angular.json ${FRONTEND_PATH}tsconfig.json ${FRONTEND_PATH}tsconfig.app.json /src/${FRONTEND_PATH}
COPY ${FRONTEND_PATH}public /src/${FRONTEND_PATH}public
COPY ${FRONTEND_PATH}src /src/${FRONTEND_PATH}src
RUN npm run build --prefix "${FRONTEND_PATH}"

# ============================
# Prepare Building Environment
FROM --platform=$BUILDPLATFORM hub.aiursoft.com/aiursoft/internalimages/dotnet AS build-env
ARG CSPROJ_PATH
ARG PROJ_NAME
ARG TARGETARCH
ARG NUGET_SOURCE=https://api.nuget.org/v3/index.json

WORKDIR /src
COPY . .
# Copy node_modules from npm-env and compiled Angular SPA from angular-env
COPY --from=npm-env /src/${CSPROJ_PATH}wwwroot/node_modules /src/${CSPROJ_PATH}wwwroot/node_modules
COPY --from=angular-env /src/${CSPROJ_PATH}wwwroot/app /src/${CSPROJ_PATH}wwwroot/app

# Build
RUN if [ "$TARGETARCH" = "arm64" ]; then \
        RID="linux-arm64"; \
    elif [ "$TARGETARCH" = "amd64" ]; then \
        RID="linux-x64"; \
    else \
        RID="linux-$TARGETARCH"; \
    fi && \
    echo "Building for arch: $TARGETARCH, using .NET RID: $RID" && \
    dotnet publish ${CSPROJ_PATH}${PROJ_NAME}.csproj -p:SkipFrontendBuild=true --configuration Release --no-self-contained --runtime $RID --output /app -p:UseAppHost=false --configfile nuget.config -p:RestoreSources="$NUGET_SOURCE"

RUN cp -r ${CSPROJ_PATH}/wwwroot/* /app/wwwroot

# ============================
# Prepare Runtime Environment
FROM hub.aiursoft.com/aiursoft/internalimages/dotnetonlyruntime
ARG PROJ_NAME
WORKDIR /app
COPY --from=build-env /app .

# Edit appsettings.json
RUN sed -i 's/DataSource=app.db/DataSource=\/data\/app.db/g' appsettings.json
RUN sed -i 's/\/tmp\/data/\/data/g' appsettings.json
RUN mkdir -p /data

VOLUME /data
EXPOSE 5000

ENV SRC_SETTINGS=/app/appsettings.json
ENV VOL_SETTINGS=/data/appsettings.json
ENV DLL_NAME=${PROJ_NAME}.dll

#ENTRYPOINT dotnet $DLL_NAME --urls http://*:5000
ENTRYPOINT ["/bin/bash", "-c", "\
    if [ ! -f \"$VOL_SETTINGS\" ]; then \
    cp $SRC_SETTINGS $VOL_SETTINGS; \
    fi && \
    if [ -f \"$SRC_SETTINGS\" ]; then \
    rm $SRC_SETTINGS; \
    fi && \
    ln -s $VOL_SETTINGS $SRC_SETTINGS && \
    dotnet $DLL_NAME --urls http://*:5000 \
    "]

HEALTHCHECK --interval=10s --timeout=3s --start-period=180s --retries=3 CMD \
    wget --quiet --tries=1 --spider http://localhost:5000/health || exit 1

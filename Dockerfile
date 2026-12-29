# One image recipe for every service. Build with the project to publish and the assembly to start, for example:
#   docker build --build-arg PROJECT=src/Twin.Brain/Twin.Brain.csproj --build-arg ASSEMBLY=Twin.Brain -t twin-brain .
# docker-compose.yml does this for you.
ARG DOTNET_VERSION=11.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
ARG PROJECT
ARG VERSION=0.0.0-dev
WORKDIR /src
COPY nuget.config ./
COPY src ./src
RUN dotnet publish "${PROJECT}" -c Release -o /out -p:UseAppHost=false -p:Version=${VERSION}

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS runtime
ARG ASSEMBLY
ENV ASSEMBLY=${ASSEMBLY}
# Optional (docker compose: TWIN_WITH_BROWSER=true): Google Chrome for reading profile pages that need JavaScript, at /usr/bin/google-chrome-stable.
# Ubuntu's own "chromium" package is only a snap stub that cannot run in a container, so the vendor's .deb is used (amd64 only). Adds about 500 MB.
ARG WITH_BROWSER=false
USER root
RUN if [ "$WITH_BROWSER" = "true" ]; then \
      apt-get update && apt-get install -y --no-install-recommends ca-certificates wget \
      && wget -q -O /tmp/chrome.deb https://dl.google.com/linux/direct/google-chrome-stable_current_amd64.deb \
      && apt-get install -y --no-install-recommends /tmp/chrome.deb \
      && rm -rf /tmp/chrome.deb /var/lib/apt/lists/*; \
    fi
# Optional (docker compose: TWIN_WITH_OCR=true): Tesseract for scanned PDFs, at /usr/bin/tesseract, with the five languages of the interface. Adds about 70 MB.
ARG WITH_OCR=false
RUN if [ "$WITH_OCR" = "true" ]; then \
      apt-get update && apt-get install -y --no-install-recommends \
        tesseract-ocr tesseract-ocr-eng tesseract-ocr-ita tesseract-ocr-spa tesseract-ocr-fra tesseract-ocr-deu \
      && rm -rf /var/lib/apt/lists/*; \
    fi
WORKDIR /app
COPY --from=build /out .
# The base image ships a non-root user: never run the services as root.
USER $APP_UID
ENTRYPOINT ["sh", "-c", "exec dotnet ${ASSEMBLY}.dll"]

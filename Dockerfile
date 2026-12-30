FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /source
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Scankastl/Scankastl.csproj src/Scankastl/
RUN dotnet restore src/Scankastl -a $TARGETARCH
COPY src/Scankastl src/Scankastl
RUN dotnet publish src/Scankastl -a $TARGETARCH --no-restore --no-self-contained -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update \
    && apt-get install -y --no-install-recommends tesseract-ocr tesseract-ocr-deu tesseract-ocr-eng qpdf \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir /data && chown $APP_UID /data
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENV Scankastl__Storage__Path=/data
VOLUME /data
EXPOSE 8080
EXPOSE 54925/udp
ENTRYPOINT ["dotnet", "Scankastl.dll"]

# vc-translate in a container, for CI pipelines and machines without .NET.
#
#   docker build -t vc-translate .
#   docker run --rm -e VC_URL -e VC_API_KEY -v "$PWD:/work" vc-translate export --catalog "B2B Demo Catalog"
#
# The key comes from VC_API_KEY (there is no OS credential store in the container, so `login` doesn't apply).
# Files are read and written in /work: mount the folder that holds the workbooks there.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# restore first so the package layer is cached while only sources change
COPY global.json Directory.Build.props .editorconfig ./
COPY src/VirtoCommerce.CatalogTranslation.Core/*.csproj src/VirtoCommerce.CatalogTranslation.Core/
COPY src/VirtoCommerce.CatalogTranslation.Client/*.csproj src/VirtoCommerce.CatalogTranslation.Client/
COPY src/VirtoCommerce.CatalogTranslation.Files/*.csproj src/VirtoCommerce.CatalogTranslation.Files/
COPY src/vc-translate/*.csproj src/vc-translate/
RUN dotnet restore src/vc-translate/vc-translate.csproj

COPY src/ src/
COPY README.md ./
ARG VERSION_SUFFIX=
RUN dotnet publish src/vc-translate/vc-translate.csproj -c Release -f net10.0 --no-restore -o /app \
        ${VERSION_SUFFIX:+--version-suffix "$VERSION_SUFFIX"} \
    && rm -f /app/*.pdb

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS final
LABEL org.opencontainers.image.title="vc-translate" \
      org.opencontainers.image.description="Excel round trip of Virto Commerce catalog product translations" \
      org.opencontainers.image.source="https://github.com/VirtoCommerce/vc-translate" \
      org.opencontainers.image.licenses="MIT"

# settings.json would go to the home folder; keep it out of the mounted work folder
ENV VC_TRANSLATE_HOME=/tmp/vc-translate \
    DOTNET_CLI_TELEMETRY_OPTOUT=1

COPY --from=build /app /app
WORKDIR /work
USER $APP_UID
ENTRYPOINT ["dotnet", "/app/vc-translate.dll"]
CMD ["--help"]

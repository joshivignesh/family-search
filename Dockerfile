FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy project files first for layer caching
COPY src/ ./src/
RUN dotnet restore src/FamilySearch.csproj && \
    dotnet publish src/FamilySearch.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
RUN apt-get update && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && groupadd --system app && useradd --system --gid app --home-dir /app app
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:5080 \
    DOTNET_RUNNING_IN_CONTAINER=true

COPY --from=build /app/publish ./

# Non-root runtime user; /app/.data must be writable for local caches/history
RUN mkdir -p /app/.data && chown -R app:app /app/.data && chmod 755 /app/.data
USER app

EXPOSE 5080

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
  CMD curl -f http://localhost:5080/api/health || exit 1

ENTRYPOINT ["dotnet", "FamilySearch.dll"]

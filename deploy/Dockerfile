FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
WORKDIR /source
COPY global.json Directory.Build.props Directory.Packages.props appSettings.json ./
COPY src/ ./src/
RUN --mount=type=cache,id=localexchange-mail-nuget,target=/root/.nuget/packages,sharing=locked \
    dotnet publish src/LocalExchange.MailMcp.Server/LocalExchange.MailMcp.Server.csproj -c Release -o /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble
RUN sed -i 's|http://|https://|g' /etc/apt/sources.list.d/ubuntu.sources \
    && apt-get update -o Acquire::Retries=2 -o Acquire::https::Timeout=30 \
    && apt-get install -y --no-install-recommends libkrb5-3 gss-ntlmssp \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /publish/ ./
ENV ASPNETCORE_URLS="http://+:8080;http://+:9090"
EXPOSE 8080 9090
USER $APP_UID
ENTRYPOINT ["dotnet", "LocalExchange.MailMcp.Server.dll"]

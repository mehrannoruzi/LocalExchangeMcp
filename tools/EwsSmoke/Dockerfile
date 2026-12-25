FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble
RUN sed -i 's|http://|https://|g' /etc/apt/sources.list.d/ubuntu.sources \
    && apt-get update -o Acquire::Retries=2 -o Acquire::https::Timeout=30 \
    && apt-get install -y --no-install-recommends libkrb5-3 gss-ntlmssp \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY . ./
USER $APP_UID
ENTRYPOINT ["dotnet", "EwsSmoke.dll"]

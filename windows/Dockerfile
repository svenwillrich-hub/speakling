# Baut und testet die App, ohne dass auf dem PC etwas installiert werden muss. Aufruf: build.bat
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
COPY Speakling.csproj ./
RUN dotnet restore Speakling.csproj
COPY . .
ARG SELBSTTEST=false
RUN dotnet run --project tests && rm -rf tests && dotnet build Speakling.csproj -c Release -o /out -p:Selbsttest=$SELBSTTEST

FROM scratch
COPY --from=build /out/Speakling.exe /

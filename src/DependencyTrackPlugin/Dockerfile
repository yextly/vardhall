# Build it from the root of the repository: docker build -f src/DependencyTrackPlugin/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS build
WORKDIR /source
COPY . .
ARG VARDHALL_VERSION
RUN dotnet publish src/DependencyTrackPlugin --output /app

# It has no shell, and runs with an ordinary account
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled@sha256:a6fc620aae47a926d932f1e076c5f0e97028e39ae3619ddffb8bdc7570b163d4
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "vardhall-dependency-track.dll"]

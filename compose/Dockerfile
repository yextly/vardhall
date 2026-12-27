# The program "vardhall", with the shell that prepare.ps1 needs. Only for the Compose project
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS build
WORKDIR /source
COPY . .
RUN dotnet build src/Collector --configuration Release --output /app

FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831
COPY --from=build /app /app
RUN printf '#!/bin/sh\nexec dotnet /app/vardhall.dll "$@"\n' > /usr/local/bin/vardhall \
    && chmod +x /usr/local/bin/vardhall
WORKDIR /work

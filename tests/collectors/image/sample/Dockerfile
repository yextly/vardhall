# Stands for a server or a build runner: packages of the system, and tools installed without its package manager
FROM mcr.microsoft.com/dotnet/runtime:10.0@sha256:ff17a18b639a0327e52c7c296fa2e1abe6e03eb61d8121a8ef67cc6aa430a27e AS dotnet

FROM node:24-bookworm-slim@sha256:55fb5f5a527ea2c5c4a95f963e48ef90aa38c7b346054fdc8ee9957a2b55d205 AS node

FROM ubuntu:26.04@sha256:a8417def3fc37c2d8cf513fe69ef871d415a45a27847779fae461c5047710edd
ADD --checksum=sha256:6e92be74575f4a03255b0aff9f7fcba37071a26c955387d4f62ca21ed4e190e9 --chmod=755 \
  https://github.com/mikefarah/yq/releases/download/v4.55.1/yq_linux_amd64 /usr/local/bin/yq
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY --from=node /usr/local/lib/node_modules /usr/local/lib/node_modules
COPY --from=dotnet /usr/share/dotnet /usr/share/dotnet

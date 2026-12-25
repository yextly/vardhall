FROM node:24-bookworm-slim@sha256:55fb5f5a527ea2c5c4a95f963e48ef90aa38c7b346054fdc8ee9957a2b55d205
COPY tool/package.json tool/package-lock.json /tool/
RUN npm ci --prefix /tool --ignore-scripts --no-audit --no-fund
ENV PATH="/tool/node_modules/.bin:${PATH}"
WORKDIR /project

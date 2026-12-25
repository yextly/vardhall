FROM node:26-bookworm-slim@sha256:91800df00693b328158b9ed5ed77eb28d63afdba500fed37789eed57dc17e214
COPY tool/package.json tool/package-lock.json /tool/
RUN npm ci --prefix /tool --ignore-scripts --no-audit --no-fund
ENV PATH="/tool/node_modules/.bin:${PATH}"
WORKDIR /project

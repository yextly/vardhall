FROM python:3.15-slim-trixie@sha256:0f67aa500f18586fe4e9bb124c4431661e28e5254fddab76027fc8b8fc751b8a
ENV PIP_DISABLE_PIP_VERSION_CHECK=1 PIP_ROOT_USER_ACTION=ignore

# The tool has its own environment, so it does not list itself
COPY tool/requirements.txt /tool/
RUN python -m venv --without-pip /tool/venv \
  && pip --python /tool/venv/bin/python install --no-cache-dir --only-binary :all: --require-hashes --requirement /tool/requirements.txt

# The application as delivered, and the same one with its development packages
COPY sample /sample
RUN python -m venv --without-pip /app \
  && pip --python /app/bin/python install --no-cache-dir --only-binary :all: --require-hashes --requirement /sample/requirements.lock \
  && python -m venv --without-pip /app-dev \
  && pip --python /app-dev/bin/python install --no-cache-dir --only-binary :all: --require-hashes --requirement /sample/requirements-dev.lock

ENV PATH="/tool/venv/bin:${PATH}"
WORKDIR /sample

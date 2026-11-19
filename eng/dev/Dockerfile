FROM ubuntu:24.04@sha256:73b999393d07f2bf65a40373778a44dc9a6d54ad7718d29247d8ff9413c4d6a8

RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
        ca-certificates curl git libcurl4t64 libgssapi-krb5-2 libicu74 libssl3t64 libstdc++6 tzdata zlib1g \
    && rm -rf /var/lib/apt/lists/*

ENV DOTNET_ROOT=/lab/toolchains/dotnet-10.0.402
ENV PATH="/lab/toolchains/dotnet-10.0.402:/lab/toolchains/node-24.22.3/bin:${PATH}"
WORKDIR /lab/work
CMD ["sleep", "infinity"]

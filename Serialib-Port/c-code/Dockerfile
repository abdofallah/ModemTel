# Dockerfile
FROM ubuntu:22.04

# Install build essentials and dependencies
RUN apt-get update && apt-get install -y \
    build-essential \
    cmake \
    libudev-dev \
    pkg-config

WORKDIR /src
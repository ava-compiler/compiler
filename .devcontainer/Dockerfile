FROM ghcr.io/chris-briddock/devcontainer:latest

# The tests of debugging information run programs in it.
USER root
RUN dnf install -y gdb && dnf clean all
USER chris

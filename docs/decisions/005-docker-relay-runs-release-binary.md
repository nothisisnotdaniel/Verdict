# 005 Docker relay hosts run the release's ready-made program

Status: accepted
From: Verdict #156, 2026-12-27

## Context

A relay in a container does not update itself, so the hosting kit's updater installs new versions. It could build the relay from source at the release tag or take the released Linux program.

## Decision

The hosting kit's image is made from the release's verdict-relay-<version>-linux-<arch>.tar.gz, checked against that release's SHA256SUMS. Hosts do not build the relay from source. Nothing whose checksum does not match is installed.

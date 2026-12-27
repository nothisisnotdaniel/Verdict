# 005 Hosting kit relays run the release's ready-made program

Status: done
From: Verdict #156, 2026-12-27

## Context

A relay in a container does not update itself, so the hosting kit's updater installs new versions. It could build the relay from source at the release tag or take the released Linux program.

## Decision

The hosting kit's image is made from the release's verdict-relay-<version>-linux-<arch>.tar.gz, checked against that release's SHA256SUMS. Hosts that use the hosting kit do not build the relay from source. Nothing whose checksum does not match is installed.

The checksum covers integrity only: SHA256SUMS comes from the same release as the archive, so it catches a damaged or mismatched file, not a changed or malicious release. The updater does not verify the build attestation that releases carry; a person can check it by hand with `gh attestation verify`.

The company setup in `deploy/relay/work/` is outside this record: it builds its image from the repo and updates by rebuilding (`docs/relay-work.md`).

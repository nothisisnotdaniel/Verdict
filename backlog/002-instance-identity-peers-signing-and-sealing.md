# 002 Instance identity, peers, signing and sealing

Category: feature

## What

Each instance creates and stores an Ed25519 signing key and an X25519 sealing key (private keys owner-only on disk, never logged). Peers are added by exchanging public keys (copyable peer card). Core signs and verifies every message, and seals and opens a message per recipient; an unknown or mismatched key is refused. Verdicts count only when signed by a named decider's key.

## Why

Deciders sit on other people's machines and the relay must not be able to read or forge anything: end-to-end encryption and per-instance keys were chosen for that.

# 006 Setup-specific parts stay separate from the relay updater

Status: accepted
From: Verdict #156, 2026-12-27

## Context

The hosting kit starts with HTTPS through Tailscale only. Other setups, such as the company setup with Caddy, may follow.

## Decision

What depends on the setup (the Compose files and how the relay's health is checked from outside) is kept apart from the updater's own steps, so another setup can be added without changing how versions are found, checked, installed and rolled back.

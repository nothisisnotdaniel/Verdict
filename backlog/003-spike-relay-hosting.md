# 003 Spike: relay hosting

Category: feature

## What

Compare running the relay as a small container (ASP.NET minimal API + SQLite on Fly.io, Azure Container Apps or similar) with serverless plus storage (Azure Functions or Cloudflare Workers with blob/KV): cost when idle, setup, auth of mailbox access by key, retention and deletion, limits. Suggest one, with the backlog item to build it.

## Why

The relay only stores sealed blobs per recipient, so it can be tiny; where it runs was left open on purpose.

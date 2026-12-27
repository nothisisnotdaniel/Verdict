# 008 Output channels: Context decision and webhook

Category: feature

## What

Two more channels: record the decision in Context as a numbered !d decision (replacing the open question when it came from Context, via the Context integration), and a generic signed webhook that POSTs the decision JSON to a configured URL.

## Why

Decisions must flow back into Context, and other configurable channels are reachable through a webhook.

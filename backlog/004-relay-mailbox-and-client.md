# 004 Relay mailbox and client

Category: feature

## What

Build the relay chosen by the hosting spike: post a sealed message to a recipient key, fetch and acknowledge (delete) own messages after proving key ownership, size and rate limits, expiry of unfetched messages. Add the relay client to Verdict.Core and a background poll in the service.

## Why

The relay is how a request and its verdicts travel between instances on different machines.

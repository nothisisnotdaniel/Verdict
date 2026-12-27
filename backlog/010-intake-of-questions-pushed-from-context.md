# 010 Intake of questions pushed from Context

Category: feature

## What

A local intake in Verdict.Core and the Verdict service: Context (which references Verdict.Core) submits an open question (text, source note and its ?d key, optional options) to the local Verdict instance; it appears as a draft request in the desktop app, keeps the link to its Context source, and the asker completes and sends it. Only the local user can submit; nothing listens on the network.

## Why

Questions can start in Context and are pushed to Verdict; this is the Verdict side of that push.

# 007 Output channels: interface and ADR in git

Category: feature

## What

A channel interface in Core, configured in a JSON file. First channel: write a MADR-style ADR (docs/adr/NNNN-title.md: context, considered options with pros and cons, decision, deciders, date, status) and commit it to a configured git repository. Failures are reported and retried, never lost.

## Why

Publishing every decision as an ADR is the main output of the pipeline.

# 001 Solution skeleton and decision model

Category: feature

## What

Set up the .NET 10 solution (Verdict.Core, Verdict.Desktop placeholder, tests) and the core model from docs/architecture.md: a request with question, context text, options with pros and cons, recommendation, deciders, consulted people, decision rule (single owner, all agree, majority, consult-then-owner), optional deadline, comments and verdicts, and the lifecycle draft -> open -> decided | undecided | withdrawn as a state machine with rule evaluation. Fill in Stack, Test command and Layout in CLAUDE.md.

## Why

Every other part (protocol, relay, desktop, Context integration, outputs) builds on this model, and Context will reference Verdict.Core, so it must stay UI- and host-free.

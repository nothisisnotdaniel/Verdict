# 002 Decision JSON ids follow the output id rule

Status: accepted
From: Verdict #34, 2026-12-23

## Context

DecisionJson read the decision id and supersedes.id as any non-blank string; each output channel cleaned them on its own, and the wire rule (StrictJson.IsId) and the output rule (AdrDocument.IsUsableRequestId) differ.

## Decision

DecisionJson checks the decision id and supersedes.id with AdrDocument.IsUsableRequestId (1-100 characters of letters, digits and . _ : -) and refuses the whole document with the existing BadRecord error when either breaks it.

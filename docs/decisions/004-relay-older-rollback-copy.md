# 004 Relay keeps the older rollback copy as verdict-relay.older

Status: accepted
From: Verdict #152, 2026-12-25

## Context

A relay update moves an existing verdict-relay.previous into the .update work folder before the swap. When the swap and its undo both fail (UpdateException.OnlyPrevious), the work folder was deleted and that older known-good copy was lost.

## Decision

On that path the older copy is moved next to verdict-relay.previous as verdict-relay.older (.exe on Windows). The next successful update deletes it. If the move fails, a fixed warning is logged and the update ends as before.

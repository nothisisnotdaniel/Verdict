# 001 Native file calls live in Verdict.Native

Status: accepted
From: Verdict #31, 2026-12-23

## Context

Verdict.Identity (NativeFile) and Verdict.Outputs (RegularFile) held near-copies of the same P/Invoke layer: open flags, st_mode offsets, the fstat/__fxstat fallback, handle refs and Win32 imports. Core may not touch files, and neither project references the other.

## Decision

Shared native file code (open flags, stat layouts, fstat fallbacks, mode retry, Win32 structs and imports) lives in a new project Verdict.Native, which references no project and no package; Identity and Outputs reference it and keep their own higher-level APIs.

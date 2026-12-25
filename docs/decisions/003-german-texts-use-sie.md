# 003 German texts use Sie, never du

Status: accepted
From: Verdict #132, 2026-12-25

## Context

Several German texts in the .de.resx files used the informal du while their neighbours used Sie, which reads inconsistent and unprofessional.

## Decision

German user-facing texts address the user formally (Sie) or use a form with no address (for example an infinitive like "Kontaktkarte einfügen."); they never use du, dich, dir, dein or informal imperatives. A test over the .de.resx files enforces this.

# ADR 0003: Content Security Policy
- Status: Accepted
- Date: 2027-01-01

## Context (why this came up)

EduFlow serves MVC pages and must prevent unexpected scripts, styles, frames, and objects from being executed or embedded.

## Decision (what we chose)

Production uses an enforced self-hosted CSP. Local Development configures report-only mode. Scripts and styles are external or served by the application; views do not rely on inline script or style. Validation summaries use the shared `_ValidationSummary` partial so the rendered summary does not need an inline style attribute.

## Consequences (benefits, trade-offs, known limits)

The policy gives production a strong browser boundary and lets Development report violations without blocking them. New third-party assets or inline markup require an explicit CSP-compatible change.

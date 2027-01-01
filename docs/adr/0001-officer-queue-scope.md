# ADR 0001: Officer Queue Scope
- Status: Accepted
- Date: 2027-01-01

## Context (why this came up)

Admissions officers need a focused review queue, while administrators need visibility across the full application lifecycle.

## Decision (what we chose)

When the actor is not an Administrator, the repository limits the queue to `Submitted` and `UnderReview`. The admissions controller enables all statuses only for Administrators.

## Consequences (benefits, trade-offs, known limits)

The officer queue stays focused on review work. Administrators can review Draft, Approved, Rejected, and other statuses. This is an access rule in the queue query, not only a view filter.

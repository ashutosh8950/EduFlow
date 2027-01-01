# ADR 0006: Background Offer Expiry Actor
- Status: Accepted
- Date: 2027-01-01

## Context (why this came up)

Offer expiry must use the same service and per-course protections as the officer action, while a background worker has no signed-in HTTP user.

## Decision (what we chose)

For each published course, the background service reads the published run's actor user ID. It creates an `AllocationActor` with that ID and the `AdmissionsOfficer` role, then calls the existing `ExpireOffersAsync` method. If no published actor ID exists, it skips that course and logs a warning.

## Consequences (benefits, trade-offs, known limits)

Expiry reuses the normal service path and its locking and notification behavior. The actor is the publisher's user ID with an Admissions Officer role for this operation; it is not a separate system account. Automatic expiry is disabled in the Testing environment.

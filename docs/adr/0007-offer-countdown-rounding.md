# ADR 0007: Offer Countdown Rounding
- Status: Accepted
- Date: 2027-01-01

## Context (why this came up)

Students need a clear countdown for a pending allocation offer without adding client-side timing logic.

## Decision (what we chose)

The view subtracts the current UTC time from `OfferDeadlineUtc` and calculates days left with `Math.Ceiling(remaining.TotalDays)`. The ring fill uses the same remaining duration against the window from allocation update time to the deadline.

## Consequences (benefits, trade-offs, known limits)

Fractional days round up, so about 6 days and some hours remaining can display as 7 days left. The ring is rendered server-side and only appears for a pending, non-expired allocated offer; it is not a live JavaScript countdown.

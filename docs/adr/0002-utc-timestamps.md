# ADR 0002: UTC Timestamps
- Status: Accepted
- Date: 2027-01-01

## Context (why this came up)

Application, allocation, and offer times must have one unambiguous meaning across users and hosts.

## Decision (what we chose)

Domain and DTO timestamp fields use UTC naming and services obtain current time through UTC time providers. Views format these values directly and append `UTC`; they do not call local-time conversion.

## Consequences (benefits, trade-offs, known limits)

Displayed times are consistent across time zones and are explicitly labelled. Users must interpret the displayed time as UTC. This decision does not provide automatic conversion to a viewer's local time.

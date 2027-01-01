# ADR 0005: Opt-In Demo Data Seeding
- Status: Accepted
- Date: 2027-01-01

## Context (why this came up)

A deployed demonstration environment should have representative fake courses and applications without populating normal environments by default.

## Decision (what we chose)

`DemoData:Seed` must be true before the seeder runs. It detects existing demo data by the `DEMO-` course-code prefix, then creates demo data through application services and publishes the configured demo allocation.

## Consequences (benefits, trade-offs, known limits)

Repeated starts do not reseed when a matching demo course exists. The data is fake and opt-in. A failure after some service calls have succeeded can leave partial demo data because the seeder is not one all-or-nothing transaction.

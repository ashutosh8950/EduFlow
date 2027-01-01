# ADR 0004: Database TLS
- Status: Accepted
- Date: 2027-01-01

## Context (why this came up)

Production database traffic must be encrypted and must validate the SQL Server certificate.

## Decision (what we chose)

Production startup rejects SQL connection strings with optional encryption or `TrustServerCertificate=True`. The Docker Compose demo creates a demo CA and SQL Server certificate in a volume, mounts the CA into the web container, and connects with `Encrypt=True;TrustServerCertificate=False`.

## Consequences (benefits, trade-offs, known limits)

The production guard prevents certificate-validation bypasses. The Compose certificates are demo-only and require the generated CA to be trusted by the web container; they are not a production certificate-management solution.

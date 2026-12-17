# Preserve checkout behavior during a payment provider migration

### User Story 1 - Retry a payment safely (Priority: P1)

A customer can retry after a timeout without paying twice.

1. **AC-001** A successful payment still creates one receipt.
2. **AC-002** A retry with the same payment key never charges twice.
3. **AC-003** A timeout still leaves the cart available.

# Hotel PMS Workflows

Migration 073 adds the first working hotel operations slice on top of the
existing room, guest, reservation, folio, and housekeeping tables.

Migration 076 adds the H1 property-setup slice:

- Room-type amenities and room features.
- Effective-dated rate plans and seasonal rates, including minimum-stay
  requirements. Availability quotes require complete nightly coverage, and
  reservations retain the selected rate plan and per-night price snapshot.
- Charge codes mapped to venue-compatible GL accounts and effective-dated
  tax/service-charge rule configuration.

Migration 077 adds guest-profile preferences, corporate accounts, and an
audited duplicate-merge workflow that transfers reservations to the surviving
guest profile.

Migration 078 adds tenant/property-scoped reservation groups and links
individual reservations to a group with idempotent group creation.

Migration 079 adds versioned, effective-dated rate-plan snapshots for
reservation deposits and cancellation/no-show policies. Reservation creation
calculates the required deposit and due date from the quoted stay; cancellation
and no-show transitions evaluate the saved policy in the venue time zone.
Migration 080 adds folio windows, transfer records, and Finance metadata for
folio charges and payments. Night-audit close and PMS report APIs use the
existing `night_audits` report snapshot fields. Migration 081 prevents updates
to a closed night-audit record at the database layer. Migration 082 adds deposit
application/refund ledgers, adjustment/void approvals, city-ledger settlement
records, and corporate-account links to Finance customers.

## Delivered

- Owner/Manager APIs and staff UI for room types, rooms, guest profiles,
  room availability, reservations, and housekeeping tasks.
- Venue configuration includes hotel check-in/check-out times and bounded
  early-arrival/late-departure allowances. Check-in is venue-timezone-aware and
  rejects arrivals before the configured window or before the stay date;
  check-out enforces the configured checkout deadline and allowance.
- Reservation requests snapshot the room type's nightly rate and tenant base
  currency. Availability uses half-open stay dates (`check-in <= date <
  check-out`) and only Reserved/CheckedIn reservations consume a room.
- Room locks serialize bookings and state transitions; PostgreSQL overlap and
  unique constraints provide a final concurrency guard. Reservation and guest
  creation use idempotency keys.
- Reserved stays can be modified with a fresh capacity, overlap, and rate
  coverage check. Active reservations can move between rooms of the same room
  type; in-house moves require a clean destination and automatically open a
  housekeeping task for the vacated room.
- Guest search excludes merged profiles by default. Guest preferences are
  tenant-scoped JSON objects and are omitted from guest audit snapshots;
  corporate links must remain within the tenant. Merging preserves target data,
  refuses conflicting corporate/preference values, and repoints reservations
  without deleting the source profile.
- Reservation groups have venue-scoped codes and may have an active guest
  organizer. Reservations can be attached to a group without changing their
  per-room overlap or rate-quote behavior.
- Rate plans can configure fixed or stay-percentage deposits due at booking,
  a number of days before arrival, or check-in. Reservations snapshot the
  selected policy, required amount, and due date.
- Check-in requires a vacant-clean room and an open folio. When a deposit is
  due, it must be collected first. Collection is idempotent and posts cash
  against a configured deposit-liability account; the liability is not treated
  as earned revenue.
- Cancellation/no-show rules support free-cancellation days and fixed,
  first-night, full-stay, or percentage fees. Assessed fees require the
  configured fee code, `HOTEL-AR`, and an open Finance period, then create a
  balanced posted journal and folio charge atomically.
- Folio workflows support multiple windows, mapped charges, direct payments,
  transfers, partial deposit applications and refunds, payment refunds, and
  independently approved adjustments/voids. Deposit applications release the
  liability against `HOTEL-AR`; deposit refunds debit the liability rather than
  revenue. All monetary movements post balanced journals and use idempotency
  keys.
- City-ledger settlement requires an active corporate account mapped to a
  tenant Finance customer. It creates an AR invoice through `FinanceService`
  and closes the folio without posting revenue a second time; revenue was
  already recognized by the original folio charges. AR receipts continue
  through the Finance settlement workflow.
- Check-out requires a zero folio balance and no outstanding deposit or
  unresolved approval; it closes the folio/windows, releases the room, and
  creates the room-turn housekeeping task in one transaction. A city-ledger
  invoice can settle a positive balance before check-out.
- Night audit blocks unresolved arrivals, posts the in-house nightly room,
  tax, and service-charge amounts from saved reservation rate snapshots,
  updates folio balances, posts one summarized balanced Finance journal, and
  closes the business date with an immutable report snapshot. Reclosing a
  closed date is rejected. The snapshot includes occupancy, ADR, RevPAR,
  revenue by department, and payment totals by method.
- PMS report APIs expose occupancy/ADR/RevPAR, arrivals and departures,
  in-house guests, revenue by charge code, cancellation/no-show events,
  housekeeping productivity, and a manager's flash report. Dedicated folio,
  night-audit, and report screens are available in the PMS UI.
- Tenant/property foreign references are checked in the database. Guest audit
  records omit direct personal details; the underlying guest data remains
  tenant-scoped by RLS.

## Remaining work

Front-desk/housekeeping-specific roles and late-checkout fee schedules remain.
Global payroll expansion and other non-PMS ERP gaps are tracked separately.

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

## Delivered

- Owner/Manager APIs and staff UI for room types, rooms, guest profiles,
  room availability, reservations, and housekeeping tasks.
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
  selected policy, required amount, and due date. Cancellation/no-show rules
  support free-cancellation days and fixed, first-night, full-stay, or
  percentage fees; calculated fees are recorded as folio charges.
- Check-in requires a vacant-clean room and an open folio. Check-out changes
  the room to vacant-dirty and creates one room-turn housekeeping task in the
  same transaction. Housekeeping task transitions update room readiness.
- Tenant/property foreign references are checked in the database. Guest audit
  records omit direct personal details; the underlying guest data remains
  tenant-scoped by RLS.

## Not included in this slice

Deposit collection, liability posting and release, and cancellation/no-show fee
Finance posting are not implemented. Cancellation fees currently increase the
open folio balance but do not create a journal. Check-in does not enforce
collection of a due deposit. Room assignment at creation without a room, folio
charge/tax posting and settlement, refunds and transfers, guest folio closure,
night audit, property-local check-in times, and front-desk/housekeeping-specific
roles are also not implemented. Configured charge rules are persisted but are
not yet applied to folios. The reservation creates an empty open folio; this
is not a completed billing workflow. These remaining workflows must integrate
with the Finance ledger and approved property/accounting policies.

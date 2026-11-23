# Hotel PMS Workflows

Migration 073 adds the first working hotel operations slice on top of the
existing room, guest, reservation, folio, and housekeeping tables.

## Delivered

- Owner/Manager APIs and staff UI for room types, rooms, guest profiles,
  room availability, reservations, and housekeeping tasks.
- Reservation requests snapshot the room type's nightly rate and tenant base
  currency. Availability uses half-open stay dates (`check-in <= date <
  check-out`) and only Reserved/CheckedIn reservations consume a room.
- Room locks serialize bookings and state transitions; PostgreSQL overlap and
  unique constraints provide a final concurrency guard. Reservation and guest
  creation use idempotency keys.
- Check-in requires a vacant-clean room and an open folio. Check-out changes
  the room to vacant-dirty and creates one room-turn housekeeping task in the
  same transaction. Housekeeping task transitions update room readiness.
- Tenant/property foreign references are checked in the database. Guest audit
  records omit direct personal details; the underlying guest data remains
  tenant-scoped by RLS.

## Not included in this slice

Folio charge/tax posting, payment/settlement, guest folio closure, night audit,
property-local check-in times, and front-desk/housekeeping-specific roles are
not implemented here. The reservation creates an empty open folio; this is
not a completed billing workflow. These need to integrate with the Finance
ledger and the approved property/accounting policies rather than inventing
charge or tax behavior.

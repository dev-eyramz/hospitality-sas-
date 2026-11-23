#!/usr/bin/env bash
set -euo pipefail

: "${HOTEL_PMS_TEST_DATABASE_URL:?Set HOTEL_PMS_TEST_DATABASE_URL to a disposable PostgreSQL database.}"
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

psql "$HOTEL_PMS_TEST_DATABASE_URL" -X -v ON_ERROR_STOP=1 -f "$script_dir/hotel_pms.sql"

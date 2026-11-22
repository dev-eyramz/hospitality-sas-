#!/usr/bin/env bash
set -euo pipefail

: "${FINANCE_PHASE2_TEST_DATABASE_URL:?Set FINANCE_PHASE2_TEST_DATABASE_URL to a disposable PostgreSQL database.}"
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

psql "$FINANCE_PHASE2_TEST_DATABASE_URL" -X -v ON_ERROR_STOP=1 -f "$script_dir/finance_phase2.sql"

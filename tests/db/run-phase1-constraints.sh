#!/usr/bin/env bash
set -euo pipefail

: "${PHASE1_TEST_DATABASE_URL:?Set PHASE1_TEST_DATABASE_URL to a disposable PostgreSQL database.}"
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

psql "$PHASE1_TEST_DATABASE_URL" -X -v ON_ERROR_STOP=1 -f "$script_dir/phase1_constraints.sql"

#!/usr/bin/env bash
set -euo pipefail

mode="${1:-up}"
migrations_dir="${MIGRATIONS_DIR:-$(cd "$(dirname "${BASH_SOURCE[0]}")/migrations" && pwd)}"
case "$mode" in
    up) ;;
    down)
        if [[ ! "${2:-}" =~ ^[0-9]{3}$ ]]; then
            echo "Usage: $0 down <three-digit-version>" >&2
            exit 2
        fi
        ;;
    *)
        echo "Usage: $0 [up | down <three-digit-version>]" >&2
        exit 2
        ;;
esac

psql_args=(-X -v ON_ERROR_STOP=1)
if [[ -n "${PGHOST:-}" ]]; then psql_args+=(-h "$PGHOST"); fi
if [[ -n "${PGPORT:-}" ]]; then psql_args+=(-p "$PGPORT"); fi
if [[ -n "${PGUSER:-}" ]]; then psql_args+=(-U "$PGUSER"); fi
if [[ -n "${PGDATABASE:-}" ]]; then psql_args+=(-d "$PGDATABASE"); fi

if [[ -z "${PGUSER:-}" || -z "${PGDATABASE:-}" ]]; then
    echo "PGUSER and PGDATABASE must be set." >&2
    exit 2
fi

psql_scalar() {
    psql "${psql_args[@]}" -qAt -c "$1"
}

sql_literal() {
    local escaped
    escaped="$(printf '%s' "$1" | sed "s/'/''/g")"
    printf "'%s'" "$escaped"
}

history_exists="$(psql_scalar "SELECT to_regclass('public.schema_migrations') IS NOT NULL")"
tenants_exist="$(psql_scalar "SELECT to_regclass('public.tenants') IS NOT NULL")"

if [[ "$history_exists" != "t" ]]; then
    if [[ "$tenants_exist" == "t" && -z "${MIGRATION_BASELINE_VERSION:-}" ]]; then
        cat >&2 <<'EOF'
The database has an existing schema but no migration history. Refusing to replay
all migrations. Audit the existing schema, then set MIGRATION_BASELINE_VERSION
to the highest migration already applied (for example, 064) for this one run.
EOF
        exit 2
    fi

    if [[ "$tenants_exist" != "t" && -n "${MIGRATION_BASELINE_VERSION:-}" ]]; then
        echo "MIGRATION_BASELINE_VERSION is only valid for an existing schema." >&2
        exit 2
    fi

    if [[ -n "${MIGRATION_BASELINE_VERSION:-}" ]]; then
        baseline_found=false
        for migration in "$migrations_dir"/[0-9][0-9][0-9]_*.sql; do
            [[ -f "$migration" && "$migration" != *.down.sql ]] || continue
            version="$(basename "$migration" | cut -d_ -f1)"
            [[ "$version" == "$MIGRATION_BASELINE_VERSION" ]] && baseline_found=true
        done
        if [[ "$baseline_found" != "true" ]]; then
            echo "Baseline version $MIGRATION_BASELINE_VERSION has no forward migration file." >&2
            exit 2
        fi
    fi

    create_history_sql="
        CREATE TABLE public.schema_migrations (
            version TEXT PRIMARY KEY,
            filename TEXT NOT NULL,
            applied_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
        )"

    if [[ -n "${MIGRATION_BASELINE_VERSION:-}" ]]; then
        baseline_values=()
        for migration in "$migrations_dir"/[0-9][0-9][0-9]_*.sql; do
            [[ -f "$migration" && "$migration" != *.down.sql ]] || continue
            version="$(basename "$migration" | cut -d_ -f1)"
            if [[ "$version" < "$MIGRATION_BASELINE_VERSION" || "$version" == "$MIGRATION_BASELINE_VERSION" ]]; then
                baseline_values+=("($(sql_literal "$version"), $(sql_literal "$(basename "$migration")"))")
            fi
        done
        baseline_rows="$(IFS=,; printf '%s' "${baseline_values[*]}")"
        create_history_sql+="; INSERT INTO public.schema_migrations (version, filename) VALUES $baseline_rows"
    fi

    psql "${psql_args[@]}" -1 -c "$create_history_sql"
fi

case "$mode" in
    up)
        : "${APP_USER_PASSWORD:?APP_USER_PASSWORD must be set.}"
        : "${APP_MIGRATOR_PASSWORD:?APP_MIGRATOR_PASSWORD must be set.}"
        : "${APP_WORKER_PASSWORD:?APP_WORKER_PASSWORD must be set.}"
        for migration in "$migrations_dir"/[0-9][0-9][0-9]_*.sql; do
            [[ -f "$migration" && "$migration" != *.down.sql ]] || continue
            filename="$(basename "$migration")"
            version="${filename%%_*}"
            applied="$(psql_scalar "SELECT EXISTS (SELECT 1 FROM public.schema_migrations WHERE version = $(sql_literal "$version"))")"
            if [[ "$applied" == "t" ]]; then
                echo "Skipping applied migration $filename"
                continue
            fi
            echo "Applying migration $filename"
            psql "${psql_args[@]}" -1 \
                -c "DO \$\$ BEGIN PERFORM set_config('app.app_user_password', $(sql_literal "$APP_USER_PASSWORD"), false); PERFORM set_config('app.app_migrator_password', $(sql_literal "$APP_MIGRATOR_PASSWORD"), false); PERFORM set_config('app.app_worker_password', $(sql_literal "$APP_WORKER_PASSWORD"), false); END \$\$" \
                -f "$migration" \
                -c "INSERT INTO public.schema_migrations (version, filename) VALUES ($(sql_literal "$version"), $(sql_literal "$filename"))"
        done
        ;;
    down)
        version="${2:-}"
        latest_version="$(psql_scalar "SELECT version FROM public.schema_migrations ORDER BY version DESC LIMIT 1")"
        if [[ "$latest_version" != "$version" ]]; then
            echo "Only the latest applied migration can be rolled back (latest: ${latest_version:-none})." >&2
            exit 2
        fi
        down_migration=""
        for candidate in "$migrations_dir"/"${version}"_*.down.sql; do
            [[ -f "$candidate" ]] || continue
            if [[ -n "$down_migration" ]]; then
                echo "Multiple down migrations found for version $version." >&2
                exit 2
            fi
            down_migration="$candidate"
        done
        if [[ -z "$down_migration" ]]; then
            echo "No down migration found for version $version." >&2
            exit 2
        fi
        echo "Rolling back migration $(basename "$down_migration")"
        psql "${psql_args[@]}" -1 \
            -f "$down_migration" \
            -c "DELETE FROM public.schema_migrations WHERE version = $(sql_literal "$version")"
        ;;
esac

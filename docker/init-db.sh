#!/bin/bash
set -e

# =====================================================================
# Database initialization script
# Runs all migrations in order, creates roles, and loads seed data
# =====================================================================

echo "Starting database initialization..."

# Wait for PostgreSQL to be ready
until pg_isready -h postgres -U "$PGUSER" -d hospitality_db; do
  echo "Waiting for PostgreSQL..."
  sleep 2
done

echo "PostgreSQL is ready. Creating roles..."

# Create roles first (migrations also reference them in GRANTs)
psql -h postgres -U "$PGUSER" -d hospitality_db <<EOF
-- Create app_user role
DO \$\$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'app_user') THEN
        CREATE ROLE app_user LOGIN PASSWORD '$APP_USER_PASSWORD';
    END IF;
END \$\$;

GRANT CONNECT ON DATABASE hospitality_db TO app_user;
GRANT USAGE ON SCHEMA public TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO app_user;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA public TO app_user;
ALTER DEFAULT PRIVILEGES IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO app_user;

-- Create app_migrator role
DO \$\$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'app_migrator') THEN
        CREATE ROLE app_migrator LOGIN PASSWORD '$APP_MIGRATOR_PASSWORD' BYPASSRLS;
    END IF;
END \$\$;

GRANT ALL PRIVILEGES ON DATABASE hospitality_db TO app_migrator;
GRANT ALL PRIVILEGES ON SCHEMA public TO app_migrator;
GRANT ALL PRIVILEGES ON ALL TABLES IN SCHEMA public TO app_migrator;

-- Create app_worker role (for outbox processor)
DO \$\$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'app_worker') THEN
            CREATE ROLE app_worker LOGIN PASSWORD '$APP_WORKER_PASSWORD' BYPASSRLS;
    END IF;
END \$\$;

GRANT CONNECT ON DATABASE hospitality_db TO app_worker;
GRANT USAGE ON SCHEMA public TO app_worker;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO app_worker;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA public TO app_worker;
EOF

echo "Roles created. Running migrations..."

# Run all migrations in order (sorted by filename)
for migration in $(ls /docker-entrypoint-initdb.d/migrations/*.sql | sort); do
  echo "Applying migration: $(basename $migration)"
  psql \
    -v ON_ERROR_STOP=1 \
    -h postgres -U "$PGUSER" -d hospitality_db \
    -c "SELECT set_config('app.app_user_password', '$APP_USER_PASSWORD', false),
               set_config('app.app_migrator_password', '$APP_MIGRATOR_PASSWORD', false),
               set_config('app.app_worker_password', '$APP_WORKER_PASSWORD', false);" \
    -f "$migration"
done

echo "Migrations complete. Loading seed data..."

# Load seed data
for seed in /docker-entrypoint-initdb.d/seed/*.sql; do
  if [ -f "$seed" ]; then
    echo "Loading seed: $(basename $seed)"
    psql -v ON_ERROR_STOP=1 -h postgres -U "$PGUSER" -d hospitality_db -f "$seed"
  fi
done

# Final grant refresh — ensure roles can access everything created by migrations
echo "Refreshing role grants..."
psql -h postgres -U "$PGUSER" -d hospitality_db <<EOF
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO app_user;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA public TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO app_worker;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA public TO app_worker;
EOF

echo "Database initialization complete!"

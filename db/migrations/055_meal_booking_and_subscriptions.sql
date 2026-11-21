-- 055_meal_booking_and_subscriptions.sql
-- Meal booking system for two entity types:
--   1. Corporate/Institutional (e.g., Hubtel books meals for staff)
--   2. Family/Individual (families book to be served)
--
-- Tenants (restaurants/caterers) set up contract entities, define
-- billing modes (Prepaid/Postpaid/PAYE), publish meal schedules,
-- and receive aggregated orders for kitchen preparation.
--
-- Entity admins manage members, generate ordering links, monitor
-- consumption, and handle billing/invoicing.

-- =========================================================================
-- 1. Contract Entities (Corporate or Family)
-- =========================================================================
-- Links a tenant (restaurant/caterer) to a client entity that books
-- meals. CORPORATE = institution with staff; FAMILY = individual/family group.
CREATE TABLE IF NOT EXISTS contract_entities (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    name TEXT NOT NULL,
    entity_type TEXT NOT NULL DEFAULT 'CORPORATE', -- CORPORATE, FAMILY
    -- Billing configuration
    billing_mode TEXT NOT NULL DEFAULT 'PREPAID', -- PREPAID, POSTPAID, PAY_AS_YOU_EAT
    credit_limit NUMERIC(14,2) DEFAULT 0,
    credit_balance NUMERIC(14,2) NOT NULL DEFAULT 0,
    currency TEXT NOT NULL DEFAULT 'GHS',
    -- Allowance caps per member
    allowance_amount NUMERIC(10,2) DEFAULT 0,
    allowance_period TEXT DEFAULT 'DAILY', -- DAILY, WEEKLY, MONTHLY
    allow_excess_copay BOOLEAN NOT NULL DEFAULT false,
    -- Cut-off configuration
    cutoff_hours_before INTEGER NOT NULL DEFAULT 14,
    -- Subscription settings
    meal_times_per_week INTEGER,
    meal_times_per_month INTEGER,
    active_days TEXT DEFAULT 'MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY',
    -- Entity admin contact
    admin_name TEXT,
    admin_email TEXT,
    admin_phone TEXT,
    -- Status
    status TEXT NOT NULL DEFAULT 'ACTIVE', -- ACTIVE, SUSPENDED, EXPIRED
    -- Metadata
    metadata JSONB DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_contract_entities_tenant ON contract_entities (tenant_id);
CREATE INDEX IF NOT EXISTS idx_contract_entities_type ON contract_entities (entity_type);

-- =========================================================================
-- 2. Entity Members (Staff or Family Members)
-- =========================================================================
-- Individual people linked to a contract entity who can place orders.
CREATE TABLE IF NOT EXISTS entity_members (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    contract_entity_id UUID NOT NULL REFERENCES contract_entities(id) ON DELETE CASCADE,
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    -- Identity
    external_id TEXT, -- Employee ID for corporate, or custom ID for family
    first_name TEXT NOT NULL,
    last_name TEXT NOT NULL,
    email TEXT,
    phone TEXT,
    -- For corporate: department/shift info
    department TEXT,
    shift_pattern TEXT, -- e.g., "DAY_SHIFT", "MORNING_SHIFT"
    -- For family: relationship/age category
    relationship TEXT, -- SELF, SPOUSE, CHILD, PARENT, OTHER
    age_category TEXT, -- ADULT, CHILD, SENIOR
    -- Status & limits
    is_active BOOLEAN NOT NULL DEFAULT true,
    -- Individual override caps (NULL = use entity defaults)
    personal_allowance_amount NUMERIC(10,2),
    personal_allowance_period TEXT,
    -- Ordering token for link-based ordering (no account required)
    ordering_token TEXT UNIQUE,
    token_expires_at TIMESTAMPTZ,
    -- Metadata
    metadata JSONB DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),

    CONSTRAINT uq_entity_members_entity_external UNIQUE (contract_entity_id, external_id)
);

CREATE INDEX IF NOT EXISTS idx_entity_members_entity ON entity_members (contract_entity_id);
CREATE INDEX IF NOT EXISTS idx_entity_members_tenant ON entity_members (tenant_id);
CREATE INDEX IF NOT EXISTS idx_entity_members_token ON entity_members (ordering_token);

-- =========================================================================
-- 3. Member Preferences (Dietary Requirements)
-- =========================================================================
-- Default dietary preferences per member. Applied to every order
-- unless overridden at order time.
CREATE TABLE IF NOT EXISTS member_preferences (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    member_id UUID NOT NULL REFERENCES entity_members(id) ON DELETE CASCADE,
    -- Dietary flags
    is_vegetarian BOOLEAN NOT NULL DEFAULT false,
    is_vegan BOOLEAN NOT NULL DEFAULT false,
    is_halal BOOLEAN NOT NULL DEFAULT false,
    -- Level-based preferences
    salt_level TEXT DEFAULT 'NORMAL', -- NONE, LOW, NORMAL, EXTRA
    pepper_level TEXT DEFAULT 'NORMAL', -- NONE, LOW, MEDIUM, HOT, EXTRA
    -- Exclusions
    no_onions BOOLEAN NOT NULL DEFAULT false,
    no_garlic BOOLEAN NOT NULL DEFAULT false,
    no_dairy BOOLEAN NOT NULL DEFAULT false,
    no_gluten BOOLEAN NOT NULL DEFAULT false,
    no_nuts BOOLEAN NOT NULL DEFAULT false,
    -- Extras
    extra_portion BOOLEAN NOT NULL DEFAULT false,
    -- Free-form allergies/notes
    allergies TEXT,
    notes TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),

    CONSTRAINT uq_member_preferences_member UNIQUE (member_id)
);

-- =========================================================================
-- 4. Meal Plan Schedules (Menu Matrix)
-- =========================================================================
-- Tenant publishes menus for specific date ranges, days of week,
-- and meal types. Members select from these when placing orders.
CREATE TABLE IF NOT EXISTS meal_plan_schedules (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    name TEXT NOT NULL,
    -- Date range this schedule covers
    valid_from DATE NOT NULL,
    valid_to DATE NOT NULL,
    -- Which days of the week this applies to
    active_days TEXT NOT NULL DEFAULT 'MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY',
    -- Meal type: BREAKFAST, LUNCH, DINNER, SNACK
    meal_type TEXT NOT NULL DEFAULT 'LUNCH',
    -- Shift this applies to (optional, for corporate)
    shift_pattern TEXT,
    -- The menu items available (JSON array of {menu_item_id, name, price, description})
    menu_items JSONB NOT NULL DEFAULT '[]',
    -- Status
    status TEXT NOT NULL DEFAULT 'DRAFT', -- DRAFT, PUBLISHED, ARCHIVED
    -- Metadata
    metadata JSONB DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_meal_plan_schedules_tenant ON meal_plan_schedules (tenant_id);
CREATE INDEX IF NOT EXISTS idx_meal_plan_schedules_dates ON meal_plan_schedules (valid_from, valid_to);

-- =========================================================================
-- 5. Meal Orders
-- =========================================================================
-- Individual meal orders placed by members. Linked to the contract
-- entity for billing attribution.
CREATE TABLE IF NOT EXISTS meal_orders (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    contract_entity_id UUID NOT NULL REFERENCES contract_entities(id) ON DELETE CASCADE,
    member_id UUID NOT NULL REFERENCES entity_members(id) ON DELETE CASCADE,
    -- Order details
    meal_date DATE NOT NULL,
    meal_type TEXT NOT NULL DEFAULT 'LUNCH',
    menu_item_id UUID,
    menu_item_name TEXT NOT NULL,
    quantity INTEGER NOT NULL DEFAULT 1,
    unit_price NUMERIC(10,2) NOT NULL DEFAULT 0,
    total_price NUMERIC(10,2) NOT NULL DEFAULT 0,
    -- Preferences at order time (overrides member defaults)
    preferences JSONB DEFAULT '{}',
    -- Status
    status TEXT NOT NULL DEFAULT 'PENDING',
    -- PENDING, CONFIRMED, PREPARING, READY, SERVED, CANCELLED, NO_SHOW
    -- Cut-off / fulfillment
    cutoff_time TIMESTAMPTZ,
    served_at TIMESTAMPTZ,
    served_by TEXT,
    -- Financial allocation
    entity_covered_amount NUMERIC(10,2) DEFAULT 0,
    member_copay_amount NUMERIC(10,2) DEFAULT 0,
    -- Cancellation
    cancelled_at TIMESTAMPTZ,
    cancellation_reason TEXT,
    -- Metadata
    metadata JSONB DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_meal_orders_tenant ON meal_orders (tenant_id);
CREATE INDEX IF NOT EXISTS idx_meal_orders_entity ON meal_orders (contract_entity_id);
CREATE INDEX IF NOT EXISTS idx_meal_orders_member ON meal_orders (member_id);
CREATE INDEX IF NOT EXISTS idx_meal_orders_date ON meal_orders (meal_date);
CREATE INDEX IF NOT EXISTS idx_meal_orders_status ON meal_orders (status);

-- =========================================================================
-- 6. Credit Ledger (Double-Entry)
-- =========================================================================
-- Tracks all financial transactions for contract entities:
-- deposits, top-ups, consumption debits, invoice settlements, refunds.
CREATE TABLE IF NOT EXISTS credit_ledger (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    contract_entity_id UUID NOT NULL REFERENCES contract_entities(id) ON DELETE CASCADE,
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    -- Transaction type
    transaction_type TEXT NOT NULL,
    -- DEPOSIT, TOP_UP, CONSUMPTION, INVOICE, PAYMENT, REFUND, ADJUSTMENT, EXPIRY
    -- Amount (positive = credit in, negative = debit out)
    amount NUMERIC(14,2) NOT NULL,
    currency TEXT NOT NULL DEFAULT 'GHS',
    -- Running balance after this transaction
    running_balance NUMERIC(14,2) NOT NULL,
    -- Reference to related entity (order, invoice, payment)
    reference_type TEXT, -- ORDER, INVOICE, PAYMENT, MANUAL
    reference_id UUID,
    -- Description
    description TEXT,
    -- Who initiated
    initiated_by TEXT NOT NULL DEFAULT 'SYSTEM',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_credit_ledger_entity ON credit_ledger (contract_entity_id);
CREATE INDEX IF NOT EXISTS idx_credit_ledger_tenant ON credit_ledger (tenant_id);
CREATE INDEX IF NOT EXISTS idx_credit_ledger_date ON credit_ledger (created_at);

-- =========================================================================
-- 7. Access Links (Ordering Portal Links)
-- =========================================================================
-- Shareable links generated by entity admins for members to place
-- orders without needing an account. Can be time-limited.
CREATE TABLE IF NOT EXISTS entity_access_links (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    contract_entity_id UUID NOT NULL REFERENCES contract_entities(id) ON DELETE CASCADE,
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    -- Link configuration
    token TEXT NOT NULL UNIQUE,
    name TEXT,
    -- Validity
    valid_from TIMESTAMPTZ NOT NULL,
    valid_to TIMESTAMPTZ NOT NULL,
    max_uses INTEGER,
    current_uses INTEGER NOT NULL DEFAULT 0,
    -- Target settings
    target_shift TEXT,
    allowed_meal_types TEXT DEFAULT 'LUNCH',
    -- Status
    is_active BOOLEAN NOT NULL DEFAULT true,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_access_links_entity ON entity_access_links (contract_entity_id);
CREATE INDEX IF NOT EXISTS idx_access_links_token ON entity_access_links (token);

-- =========================================================================
-- 8. Invoices for Contract Entities
-- =========================================================================
-- Generated invoices for postpaid entities or top-up requests.
CREATE TABLE IF NOT EXISTS entity_invoices (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    contract_entity_id UUID NOT NULL REFERENCES contract_entities(id) ON DELETE CASCADE,
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    invoice_number TEXT NOT NULL,
    -- Amount
    amount NUMERIC(14,2) NOT NULL,
    currency TEXT NOT NULL DEFAULT 'GHS',
    -- Period covered
    period_from DATE,
    period_to DATE,
    -- Line items (JSON array of {description, quantity, unit_price, total})
    line_items JSONB NOT NULL DEFAULT '[]',
    -- Status
    status TEXT NOT NULL DEFAULT 'PENDING', -- PENDING, PAID, OVERDUE, CANCELLED
    due_date DATE,
    paid_at TIMESTAMPTZ,
    -- Payment reference
    payment_reference TEXT,
    -- Metadata
    metadata JSONB DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),

    CONSTRAINT uq_entity_invoices_number UNIQUE (invoice_number)
);

CREATE INDEX IF NOT EXISTS idx_entity_invoices_entity ON entity_invoices (contract_entity_id);
CREATE INDEX IF NOT EXISTS idx_entity_invoices_tenant ON entity_invoices (tenant_id);
CREATE INDEX IF NOT EXISTS idx_entity_invoices_status ON entity_invoices (status);

-- =========================================================================
-- 9. Permissions
-- =========================================================================
GRANT SELECT, INSERT, UPDATE, DELETE ON contract_entities TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON entity_members TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON member_preferences TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON meal_plan_schedules TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON meal_orders TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON credit_ledger TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON entity_access_links TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON entity_invoices TO app_user;

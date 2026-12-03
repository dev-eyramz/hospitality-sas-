ALTER TABLE platform_subscription_plans
    ALTER COLUMN monthly_price DROP NOT NULL;

-- Clear only untouched seed prices; preserve any plan or module price an admin changed.
WITH seeded_plans(plan_key, monthly_price, annual_price) AS (
    VALUES
        ('starter', 29.00::numeric, 290.00::numeric),
        ('professional', 79.00::numeric, 790.00::numeric),
        ('enterprise', 199.00::numeric, 1990.00::numeric)
)
UPDATE platform_subscription_plans AS plan
SET monthly_price = NULL,
    annual_price = NULL
FROM seeded_plans AS seeded
WHERE plan.plan_key = seeded.plan_key
  AND plan.monthly_price = seeded.monthly_price
  AND plan.annual_price = seeded.annual_price
  AND plan.updated_at = plan.created_at;

WITH seeded_modules(module_key, monthly_price, annual_price) AS (
    VALUES
        ('tables_reservations', 15.00::numeric, 150.00::numeric),
        ('kitchen_kds', 20.00::numeric, 200.00::numeric),
        ('delivery_fulfillment', 15.00::numeric, 150.00::numeric),
        ('inventory_stock', 25.00::numeric, 250.00::numeric),
        ('procurement_suppliers', 25.00::numeric, 250.00::numeric),
        ('finance_accounting', 40.00::numeric, 400.00::numeric),
        ('payroll_compliance', 35.00::numeric, 350.00::numeric),
        ('time_scheduling_attendance', 20.00::numeric, 200.00::numeric),
        ('reporting_analytics', 20.00::numeric, 200.00::numeric),
        ('crm_loyalty_giftcards', 20.00::numeric, 200.00::numeric),
        ('notifications_templates', 15.00::numeric, 150.00::numeric),
        ('integrations_api_webhooks', 30.00::numeric, 300.00::numeric),
        ('storefront_online_ordering', 30.00::numeric, 300.00::numeric),
        ('corporate_meal_portal', 40.00::numeric, 400.00::numeric),
        ('hotel_pms', 60.00::numeric, 600.00::numeric),
        ('multi_venue', 30.00::numeric, 300.00::numeric),
        ('audit_compliance_logs', 15.00::numeric, 150.00::numeric)
)
UPDATE platform_modules AS module
SET default_monthly_price = NULL,
    default_annual_price = NULL
FROM seeded_modules AS seeded
WHERE module.module_key = seeded.module_key
  AND module.default_monthly_price = seeded.monthly_price
  AND module.default_annual_price = seeded.annual_price
  AND module.updated_at = module.created_at;

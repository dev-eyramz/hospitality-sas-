DROP TRIGGER IF EXISTS trg_audit_meal_type_options ON meal_type_options;
DROP TABLE IF EXISTS meal_type_options;

ALTER TABLE meal_plan_schedules ALTER COLUMN meal_type SET DEFAULT 'LUNCH';
ALTER TABLE meal_orders ALTER COLUMN meal_type SET DEFAULT 'LUNCH';
ALTER TABLE entity_access_links ALTER COLUMN allowed_meal_types SET DEFAULT 'LUNCH';

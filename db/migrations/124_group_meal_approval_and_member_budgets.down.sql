DROP TRIGGER IF EXISTS trg_meal_orders_team_request_match ON meal_orders;
DROP FUNCTION IF EXISTS assert_team_meal_order_order_request_match();
ALTER TABLE meal_orders DROP CONSTRAINT IF EXISTS fk_meal_orders_team_request_tenant;
DROP INDEX IF EXISTS uq_meal_orders_team_order_request;
ALTER TABLE meal_orders DROP COLUMN IF EXISTS team_order_request_id;
DROP TRIGGER IF EXISTS trg_team_meal_order_requests_refs_same_tenant ON team_meal_order_requests;
DROP FUNCTION IF EXISTS assert_team_meal_order_request_refs_same_tenant();
DROP TABLE IF EXISTS team_meal_order_requests;
ALTER TABLE entity_members DROP COLUMN IF EXISTS personal_meal_count_limit;

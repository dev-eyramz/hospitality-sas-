DROP TABLE IF EXISTS kitchen_team_messages;
DROP TABLE IF EXISTS kitchen_manual_tickets;
DROP TABLE IF EXISTS kitchen_production_entries;

DROP FUNCTION IF EXISTS assert_kitchen_message_links_same_venue();
DROP FUNCTION IF EXISTS assert_kitchen_manual_ticket_links_same_venue();
DROP FUNCTION IF EXISTS assert_kitchen_production_menu_item_same_venue();

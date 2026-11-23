DROP TRIGGER IF EXISTS trg_audit_hotel_folio_settlements ON hotel_folio_settlements;
DROP TRIGGER IF EXISTS trg_audit_hotel_folio_adjustment_requests ON hotel_folio_adjustment_requests;
DROP TRIGGER IF EXISTS trg_audit_hotel_folio_deposit_applications ON hotel_folio_deposit_applications;
DROP TRIGGER IF EXISTS trg_audit_hotel_folio_refunds ON hotel_folio_refunds;
DROP TRIGGER IF EXISTS hotel_folio_deposit_applications_payment_refs ON hotel_folio_deposit_applications;
DROP TRIGGER IF EXISTS hotel_folio_refunds_payment_refs ON hotel_folio_refunds;
DROP TRIGGER IF EXISTS hotel_folio_adjustments_tenant_refs ON hotel_folio_adjustment_requests;
DROP TRIGGER IF EXISTS hotel_folio_settlements_tenant_ref ON hotel_folio_settlements;
DROP TRIGGER IF EXISTS hotel_corporate_customer_tenant_ref ON hotel_corporate_accounts;

DROP FUNCTION IF EXISTS assert_hotel_folio_payment_movement_refs();
DROP FUNCTION IF EXISTS assert_hotel_folio_adjustment_refs();
DROP FUNCTION IF EXISTS assert_hotel_folio_settlement_tenant();
DROP FUNCTION IF EXISTS assert_hotel_corporate_customer_tenant();

DROP TABLE IF EXISTS hotel_folio_settlements;
DROP TABLE IF EXISTS hotel_folio_adjustment_requests;
DROP TABLE IF EXISTS hotel_folio_deposit_applications;
DROP TABLE IF EXISTS hotel_folio_refunds;

DROP INDEX IF EXISTS hotel_corporate_accounts_customer_uq;
ALTER TABLE hotel_corporate_accounts DROP COLUMN IF EXISTS customer_id;

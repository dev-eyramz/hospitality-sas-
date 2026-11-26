-- Preserve saved reports while reverting types not supported by the old UI.
UPDATE saved_reports
SET report_type = 'Custom'
WHERE report_type NOT IN ('SalesSummary', 'SalesByItem', 'LaborCost', 'LowStock', 'Custom');

ALTER TABLE saved_reports
    DROP CONSTRAINT saved_reports_report_type_check;

ALTER TABLE saved_reports
    ADD CONSTRAINT saved_reports_report_type_check
    CHECK (report_type IN ('SalesSummary', 'SalesByItem', 'LaborCost', 'LowStock', 'Custom'));

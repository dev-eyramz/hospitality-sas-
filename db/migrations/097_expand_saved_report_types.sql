-- Allow saved views for every report available in the Reports UI.
ALTER TABLE saved_reports
    DROP CONSTRAINT saved_reports_report_type_check;

ALTER TABLE saved_reports
    ADD CONSTRAINT saved_reports_report_type_check
    CHECK (report_type IN (
        'SalesSummary',
        'SalesByItem',
        'LaborCost',
        'LowStock',
        'Custom',
        'Pnl',
        'SalesHourly',
        'StaffPerformance',
        'Kitchen',
        'Comparison',
        'Customers',
        'CustomerLtv',
        'InventoryValuation'
    ));

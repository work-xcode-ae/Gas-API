-- Sedra Petrol: delete ALL business data (buildings, units, parties = customers / owners / suppliers / employees / drivers,
-- contracts, assets = meters / tanks / vehicles / equipment, invoices, payments, bills, journals, documents, logs ...).
-- Keeps setup: users/roles/permissions, company/branches, countries/cities, currencies, lookups, chart of accounts
-- (except the personal accounts of the deleted parties), account mappings, tax rates, fiscal periods, gas types,
-- checklist templates, Settings terms & conditions.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

-- Management review Dec 2026: cylinders, tanker statement, employee pay & records (no other table points at them)
IF OBJECT_ID(N'dbo.cylinder_delivery_line') IS NOT NULL DELETE FROM dbo.[cylinder_delivery_line];
IF OBJECT_ID(N'dbo.cylinder_delivery') IS NOT NULL DELETE FROM dbo.[cylinder_delivery];
IF OBJECT_ID(N'dbo.premises_cylinder') IS NOT NULL DELETE FROM dbo.[premises_cylinder];
IF OBJECT_ID(N'dbo.tanker_movement') IS NOT NULL DELETE FROM dbo.[tanker_movement];
IF OBJECT_ID(N'dbo.employee_record') IS NOT NULL DELETE FROM dbo.[employee_record];
IF OBJECT_ID(N'dbo.employee_pay') IS NOT NULL DELETE FROM dbo.[employee_pay];
IF OBJECT_ID(N'dbo.refill_alert') IS NOT NULL DELETE FROM dbo.[refill_alert];   -- before refill_request: alerts point at their automatic request

DELETE FROM dbo.[activity_log];
DELETE FROM dbo.[amc_payment_schedule];
DELETE FROM dbo.[amc_scope_item];
DELETE FROM dbo.[audit_trail_link];
DELETE FROM dbo.[bank_statement_line];
DELETE FROM dbo.[bank_transfer];
DELETE FROM dbo.[building_owner];
DELETE FROM dbo.[cashflow_item];
DELETE FROM dbo.[cd_renewal];
DELETE FROM dbo.[contract_fee];
DELETE FROM dbo.[contract_term] WHERE contract_id IS NOT NULL;
DELETE FROM dbo.[credit_note_allocation];
DELETE FROM dbo.[credit_note_line];
DELETE FROM dbo.[customer_refund_source];
DELETE FROM dbo.[document];
DELETE FROM dbo.[invoice_installment];
DELETE FROM dbo.[journal_approval];
DELETE FROM dbo.[meter_assignment];
DELETE FROM dbo.[meter_service];
DELETE FROM dbo.[meter_topup];
DELETE FROM dbo.[number_sequence];
DELETE FROM dbo.[party_bank_account];
DELETE FROM dbo.[party_contact];
DELETE FROM dbo.[payment_allocation];
DELETE FROM dbo.[refill_collection];
DELETE FROM dbo.[refill_po];
DELETE FROM dbo.[refill_purchase_invoice];
DELETE FROM dbo.[refill_schedule];
DELETE FROM dbo.[refill_stage_history];
DELETE FROM dbo.[refill_supplier_payment];
DELETE FROM dbo.[refresh_token];
DELETE FROM dbo.[tank_level_history];
DELETE FROM dbo.[vendor_bill_item];
DELETE FROM dbo.[vendor_payment_allocation];
DELETE FROM dbo.[visit_checklist_item];
DELETE FROM dbo.[visit_finding];
DELETE FROM dbo.[voucher];
DELETE FROM dbo.[audit_trail];
DELETE FROM dbo.[bank_reconciliation];
DELETE FROM dbo.[cd_certificate];
DELETE FROM dbo.[credit_note];
DELETE FROM dbo.[customer_refund];
DELETE FROM dbo.[invoice_item];
DELETE FROM dbo.[journal_line];
DELETE FROM dbo.[maintenance_visit];
DELETE FROM dbo.[payment];
DELETE FROM dbo.[service_request];
DELETE FROM dbo.[tank_refill];
DELETE FROM dbo.[vendor_bill];
DELETE FROM dbo.[vendor_payment];
DELETE FROM dbo.[asset_vehicle];
DELETE FROM dbo.[bank_account];
DELETE FROM dbo.[contract_amc_spec];
DELETE FROM dbo.[meter_reading];
DELETE FROM dbo.[refill_request];
DELETE FROM dbo.[vendor_contact];
DELETE FROM dbo.[asset_meter];
IF OBJECT_ID(N'dbo.refill_alert') IS NOT NULL DELETE FROM dbo.[refill_alert];      -- UAT R2-04
IF OBJECT_ID(N'dbo.gas_station_tank') IS NOT NULL DELETE FROM dbo.[gas_station_tank];  -- UAT R2-04
DELETE FROM dbo.[asset_tank];
IF OBJECT_ID(N'dbo.gas_station') IS NOT NULL DELETE FROM dbo.[gas_station];        -- UAT R2-04 (after its tanks)
DELETE FROM dbo.[contract_supply_spec];
DELETE FROM dbo.[driver];
DELETE FROM dbo.[invoice];
DELETE FROM dbo.[asset];
DELETE FROM dbo.[contract];
DELETE FROM dbo.[journal_entry];
DELETE FROM dbo.[party_customer];
DELETE FROM dbo.[party_vendor];
DELETE FROM dbo.[employee];
DELETE FROM dbo.[unit];
DELETE FROM dbo.[building];
DELETE FROM dbo.[party];

-- the personal ledger accounts of the deleted parties (customers 1202…, suppliers 2102…, employees 1203…)
DELETE a FROM dbo.account a JOIN dbo.account g ON g.id = a.parent_account_id
WHERE g.account_code IN (N'1202', N'2102', N'1203') AND a.is_group = 0;

-- restart the ids at 1 (only tables that were fully emptied)
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.activity_log') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.activity_log', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.amc_payment_schedule') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.amc_payment_schedule', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.amc_scope_item') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.amc_scope_item', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.audit_trail_link') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.audit_trail_link', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.bank_statement_line') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.bank_statement_line', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.bank_transfer') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.bank_transfer', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.building_owner') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.building_owner', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.cashflow_item') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.cashflow_item', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.cd_renewal') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.cd_renewal', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.contract_fee') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.contract_fee', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.credit_note_allocation') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.credit_note_allocation', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.credit_note_line') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.credit_note_line', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.customer_refund_source') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.customer_refund_source', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.document') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.document', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.invoice_installment') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.invoice_installment', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.journal_approval') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.journal_approval', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.meter_assignment') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.meter_assignment', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.meter_service') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.meter_service', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.meter_topup') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.meter_topup', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.number_sequence') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.number_sequence', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.party_bank_account') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.party_bank_account', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.party_contact') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.party_contact', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.payment_allocation') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.payment_allocation', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.refill_collection') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.refill_collection', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.refill_po') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.refill_po', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.refill_purchase_invoice') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.refill_purchase_invoice', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.refill_schedule') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.refill_schedule', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.refill_stage_history') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.refill_stage_history', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.refill_supplier_payment') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.refill_supplier_payment', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.refresh_token') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.refresh_token', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.tank_level_history') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.tank_level_history', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.vendor_bill_item') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.vendor_bill_item', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.vendor_payment_allocation') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.vendor_payment_allocation', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.visit_checklist_item') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.visit_checklist_item', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.visit_finding') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.visit_finding', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.voucher') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.voucher', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.audit_trail') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.audit_trail', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.bank_reconciliation') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.bank_reconciliation', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.cd_certificate') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.cd_certificate', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.credit_note') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.credit_note', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.customer_refund') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.customer_refund', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.invoice_item') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.invoice_item', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.journal_line') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.journal_line', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.maintenance_visit') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.maintenance_visit', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.payment') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.payment', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.service_request') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.service_request', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.tank_refill') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.tank_refill', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.vendor_bill') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.vendor_bill', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.vendor_payment') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.vendor_payment', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.asset_vehicle') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.asset_vehicle', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.bank_account') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.bank_account', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.contract_amc_spec') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.contract_amc_spec', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.meter_reading') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.meter_reading', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.refill_request') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.refill_request', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.vendor_contact') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.vendor_contact', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.asset_meter') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.asset_meter', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.asset_tank') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.asset_tank', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.contract_supply_spec') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.contract_supply_spec', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.driver') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.driver', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.invoice') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.invoice', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.asset') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.asset', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.contract') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.contract', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.journal_entry') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.journal_entry', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.party_customer') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.party_customer', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.party_vendor') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.party_vendor', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.employee') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.employee', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.unit') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.unit', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.building') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.building', RESEED, 0) WITH NO_INFOMSGS;
IF EXISTS (SELECT 1 FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'dbo.party') AND last_value IS NOT NULL) DBCC CHECKIDENT (N'dbo.party', RESEED, 0) WITH NO_INFOMSGS;

COMMIT TRANSACTION;

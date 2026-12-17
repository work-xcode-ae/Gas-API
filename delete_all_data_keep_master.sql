/* =====================================================================================================
   Sedra Petrol - DELETE ALL BUSINESS DATA, KEEP MASTER DATA            (schema as of migration 20261217)
   -----------------------------------------------------------------------------------------------------
   DELETES : buildings, units, premises (villas / restaurants) + their tanks/signatories/specs,
             parties (customers, owners, suppliers, employees, drivers) + contacts / bank details,
             contracts (all types, specs, fees, AMC schedules), assets (meters, tanks, vehicles, equipment),
             meter readings / top-ups / services, refills (requests, POs, collections, invoices),
             invoices, credit notes, payments, refunds, vendor bills & payments, vouchers,
             journals, bank transfers, bank statement lines & reconciliations, cash-flow items,
             maintenance visits, service requests, CD certificates, documents, activity/audit logs,
             refresh tokens (everyone logs in again),
             cylinder prices & deliveries, tanker statement entries, employee salaries & HR records,
             + the personal ledger accounts of deleted parties (sub-accounts of 1202 / 2102 / 1203).
   KEEPS   : company, branches, users, roles, permissions, user_role, user_branch,
             countries / emirates / cities, currencies, lookup types & values, gas types, tax rates,
             chart of accounts (groups + control accounts), account mappings, accounting settings,
             fiscal periods, checklist templates, Settings terms & conditions (contract_term without contract),
             COMPANY BANK ACCOUNTS (+ their GL accounts) - opening-balance journal link is cleared, the amount/date stay,
             so the opening balance can be posted again from Banking,
             number sequences (rows kept, counters reset to 0 so numbering restarts).

   HOW TO RUN
     1. TAKE A BACKUP FIRST.
     2. Run as is (@Confirm = 0)  -> shows what would be deleted, then ROLLS BACK (nothing changes).
     3. Set @Confirm = 1 and run again -> deletes and COMMITS, then restarts IDs at 1.
     4. ATTACHMENTS: the script deletes the document records only. After it succeeds, move the content of the API storage folder
        (Storage:RootPath, default App_Data/uploads) to a backup place, EXCEPT the company logo / stamp files (Settings -> Company).
     5. Seed:DemoData in appsettings.json must be false, otherwise the demo buildings are created again when the API starts.
   ===================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Confirm bit = 0;      -- <<< 0 = preview only (rollback), 1 = really delete

DECLARE @wipe TABLE (name sysname PRIMARY KEY);
INSERT @wipe (name) VALUES
 (N'activity_log'),(N'amc_payment_schedule'),(N'amc_scope_item'),(N'asset'),(N'asset_meter'),(N'asset_tank'),
 (N'asset_vehicle'),(N'audit_trail'),(N'audit_trail_link'),(N'bank_reconciliation'),
 (N'bank_statement_line'),(N'bank_transfer'),(N'building'),(N'building_owner'),(N'cashflow_item'),
 (N'cd_certificate'),(N'cd_renewal'),(N'contract'),(N'contract_amc_spec'),(N'contract_delivery_spec'),
 (N'contract_fee'),(N'contract_supply_spec'),(N'credit_note'),(N'credit_note_allocation'),(N'credit_note_line'),
 (N'customer_refund'),(N'customer_refund_source'),(N'document'),(N'driver'),(N'employee'),(N'gas_station'),(N'gas_station_tank'),(N'invoice'),
 (N'invoice_installment'),(N'invoice_item'),(N'journal_approval'),(N'journal_entry'),(N'journal_line'),
 (N'maintenance_visit'),(N'meter_assignment'),(N'meter_reading'),(N'meter_service'),(N'meter_topup'),
 (N'party'),(N'party_bank_account'),(N'party_contact'),(N'party_customer'),(N'party_vendor'),(N'payment'),
 (N'payment_allocation'),(N'premises'),(N'premises_refill_invoice'),(N'premises_restaurant_spec'),
 (N'premises_signatory'),(N'premises_tank'),(N'premises_villa_spec'),(N'refill_collection'),(N'refill_po'),
 (N'refill_alert'),(N'refill_purchase_invoice'),(N'refill_request'),(N'refill_schedule'),(N'refill_stage_history'),
 (N'refill_supplier_payment'),(N'refresh_token'),(N'service_request'),(N'tank_level_history'),(N'tank_refill'),
 (N'unit'),(N'vendor_bill'),(N'vendor_bill_item'),(N'vendor_contact'),(N'vendor_payment'),
 (N'vendor_payment_allocation'),(N'visit_checklist_item'),(N'visit_finding'),(N'voucher'),
 (N'cylinder_delivery'),(N'cylinder_delivery_line'),(N'premises_cylinder'),(N'tanker_movement'),(N'employee_pay'),(N'employee_record');

-- ignore any table that doesn't exist in this database
DELETE w FROM @wipe w WHERE OBJECT_ID(N'dbo.' + QUOTENAME(w.name)) IS NULL;

-- tables whose FKs are switched off during the delete (wiped tables + the kept tables that point at wiped data)
DECLARE @fkTables TABLE (name sysname PRIMARY KEY);
INSERT @fkTables SELECT name FROM @wipe;
INSERT @fkTables VALUES (N'contract_term'), (N'bank_account');

DECLARE @sql nvarchar(max), @name sysname;

-------------------------------------------------------------------------- 0. preview: rows that will go
SELECT w.name AS [table], SUM(p.rows) AS rows_to_delete
FROM @wipe w
JOIN sys.partitions p ON p.object_id = OBJECT_ID(N'dbo.' + QUOTENAME(w.name)) AND p.index_id IN (0,1)
GROUP BY w.name
HAVING SUM(p.rows) > 0
ORDER BY w.name;

BEGIN TRANSACTION;

-------------------------------------------------------------------------- 1. switch FKs off (no ordering problems)
SET @sql = N'';
SELECT @sql += N'ALTER TABLE dbo.' + QUOTENAME(name) + N' NOCHECK CONSTRAINT ALL;' + CHAR(10) FROM @fkTables;
EXEC sys.sp_executesql @sql;

-------------------------------------------------------------------------- 2. delete
SET @sql = N'';
SELECT @sql += N'DELETE FROM dbo.' + QUOTENAME(name) + N';' + CHAR(10) FROM @wipe;
EXEC sys.sp_executesql @sql;

-- contract-specific terms go, Settings terms & conditions (no contract) stay
DELETE FROM dbo.contract_term WHERE contract_id IS NOT NULL;

-- personal ledger accounts of the deleted parties: customers/owners 1202xxxxx, suppliers 2102xxxxx, employees 1203xxxxx
DELETE a
FROM dbo.account a
JOIN dbo.account g ON g.id = a.parent_account_id
WHERE g.account_code IN (N'1202', N'2102', N'1203') AND a.is_group = 0;

-- company bank accounts stay; their opening-balance journal was deleted, so unlink it (re-post from Banking)
UPDATE dbo.bank_account SET opening_journal_id = NULL WHERE opening_journal_id IS NOT NULL;

-- numbering restarts (rows/prefixes kept)
UPDATE dbo.number_sequence SET last_value = 0 WHERE ISNULL(last_value, 0) <> 0;

-------------------------------------------------------------------------- 3. switch FKs back on WITH CHECK
-- if anything kept still points at deleted data this fails and the whole thing rolls back
SET @sql = N'';
SELECT @sql += N'ALTER TABLE dbo.' + QUOTENAME(name) + N' WITH CHECK CHECK CONSTRAINT ALL;' + CHAR(10) FROM @fkTables;
EXEC sys.sp_executesql @sql;

-------------------------------------------------------------------------- 4. commit or roll back
IF @Confirm = 1
BEGIN
    COMMIT TRANSACTION;
    PRINT N'Done - business data deleted, master data kept.';

    -- restart IDs at 1 on the emptied tables
    DECLARE c CURSOR LOCAL FAST_FORWARD FOR
        SELECT w.name FROM @wipe w
        JOIN sys.identity_columns ic ON ic.object_id = OBJECT_ID(N'dbo.' + QUOTENAME(w.name))
        WHERE ic.last_value IS NOT NULL;
    OPEN c; FETCH NEXT FROM c INTO @name;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @sql = N'DBCC CHECKIDENT (N''dbo.' + @name + N''', RESEED, 0) WITH NO_INFOMSGS;';
        EXEC sys.sp_executesql @sql;
        FETCH NEXT FROM c INTO @name;
    END
    CLOSE c; DEALLOCATE c;
END
ELSE
BEGIN
    ROLLBACK TRANSACTION;
    PRINT N'PREVIEW ONLY - nothing was deleted. Set @Confirm = 1 to run for real.';
END

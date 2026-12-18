/* =====================================================================================================
   Sedra Petrol - DELETE OPERATIONAL DATA (buildings, villas, restaurants and everything done on them)
   Schema: migration 20261217115221_ManagementReviewModules
   -----------------------------------------------------------------------------------------------------
   DELETES
     Sites       : ALL buildings, units, villas, restaurants, their tanks, signatories and cylinder prices
     Customers   : tenants, owners, restaurant customers (unless the same party is also a supplier / employee / driver)
     Contracts   : gas supply, delivery and AMC contracts with fees, terms, scope and instalments
     Operations  : meter readings / assignments / services / top-ups, refill requests and alerts, cylinder deliveries,
                   tanker movements, maintenance visits, service requests, Civil Defense certificates
     Finance     : ALL invoices, receipts, credit notes, refunds, supplier bills and payments, vouchers, journals,
                   bank transfers, statements and reconciliations, cash-flow items
     Other       : notifications, documents and activity log of the deleted records

   KEEPS
     company, branches, users, roles, permissions, all lookups and settings, contract term templates, tax rates,
     chart of accounts, account mappings, fiscal periods, company bank accounts (opening balance must be posted again),
     employees (+ salary and HR records), suppliers (+ contacts), drivers, vehicles, general assets,
     gas stations + their tanks and level history, meters (back to stock, unless @DeleteMeters = 1), the audit trail.

   HOW TO RUN (SSMS)
     1. Stop the API and take a full backup.
     2. Run as is: PREVIEW. It does the whole delete, shows the row counts, then rolls everything back.
     3. Set @Execute = 1 and @ConfirmDatabase = the database name, and run again: REAL DELETE, cannot be undone
        (only by restoring the backup). It refuses to run without a full backup from the last 24 hours.
     4. The last result lists the uploaded files of the deleted documents: move them out of App_Data/uploads.
   ===================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Execute         bit     = 0;      -- <<< 0 = preview (rolled back), 1 = really delete
DECLARE @ConfirmDatabase sysname = N'';    -- <<< for @Execute = 1: type the name of the database
DECLARE @DeleteMeters    bit     = 0;      -- <<< 0 = keep the meters and return them to stock, 1 = delete them too

-------------------------------------------------------------------------- 0. safety checks
IF OBJECT_ID(N'dbo.building') IS NULL OR OBJECT_ID(N'dbo.premises') IS NULL OR OBJECT_ID(N'dbo.gas_station_tank') IS NULL
    THROW 50001, N'This is not an up-to-date Sedra Petrol database. Choose the right database first.', 1;

IF @Execute = 1 AND @ConfirmDatabase <> DB_NAME()
    THROW 50002, N'To delete, set @ConfirmDatabase to the name of the database you are connected to.', 1;

IF @Execute = 1 AND NOT EXISTS (SELECT 1 FROM msdb.dbo.backupset
                                WHERE database_name = DB_NAME() AND type = 'D' AND backup_finish_date > DATEADD(HOUR, -24, GETDATE()))
    THROW 50003, N'No full backup of this database in the last 24 hours. Take a backup first.', 1;

DECLARE @log   TABLE (step int IDENTITY(1,1), tbl nvarchar(128), action nvarchar(40), row_count bigint);   -- survives the rollback
DECLARE @files TABLE (document_id bigint, entity_type nvarchar(100), entity_id bigint, file_name nvarchar(500), file_path nvarchar(1000));
DECLARE @sql nvarchar(max), @name sysname, @n bigint, @InStock bigint;

-------------------------------------------------------------------------- tables that are emptied completely
DECLARE @wipe TABLE (name sysname PRIMARY KEY);
INSERT @wipe (name) VALUES
 -- sites
 (N'building'),(N'building_owner'),(N'unit'),(N'premises'),(N'premises_villa_spec'),(N'premises_restaurant_spec'),
 (N'premises_signatory'),(N'premises_tank'),(N'premises_cylinder'),(N'premises_refill_invoice'),
 -- customers
 (N'party_customer'),
 -- contracts
 (N'contract'),(N'contract_supply_spec'),(N'contract_delivery_spec'),(N'contract_amc_spec'),(N'contract_fee'),
 (N'amc_payment_schedule'),(N'amc_scope_item'),
 -- operations
 (N'meter_assignment'),(N'meter_reading'),(N'meter_service'),(N'meter_topup'),
 (N'refill_alert'),(N'refill_request'),(N'refill_po'),(N'refill_schedule'),(N'refill_collection'),(N'refill_stage_history'),
 (N'refill_purchase_invoice'),(N'refill_supplier_payment'),(N'tank_refill'),
 (N'cylinder_delivery'),(N'cylinder_delivery_line'),(N'tanker_movement'),
 (N'maintenance_visit'),(N'visit_checklist_item'),(N'visit_finding'),(N'service_request'),(N'cd_certificate'),(N'cd_renewal'),
 -- finance
 (N'invoice'),(N'invoice_item'),(N'invoice_installment'),(N'payment'),(N'payment_allocation'),
 (N'credit_note'),(N'credit_note_line'),(N'credit_note_allocation'),(N'customer_refund'),(N'customer_refund_source'),
 (N'vendor_bill'),(N'vendor_bill_item'),(N'vendor_payment'),(N'vendor_payment_allocation'),(N'voucher'),
 (N'journal_entry'),(N'journal_line'),(N'journal_approval'),
 (N'bank_transfer'),(N'bank_statement_line'),(N'bank_reconciliation'),(N'cashflow_item'),
 -- other
 (N'notification');

-- a table that is not in this database is skipped
DELETE w FROM @wipe w WHERE OBJECT_ID(N'dbo.' + QUOTENAME(w.name)) IS NULL;

-- tables whose foreign keys are switched off during the delete: the emptied ones + those cleaned partly
DECLARE @fk TABLE (name sysname PRIMARY KEY);
INSERT @fk SELECT name FROM @wipe;
INSERT @fk VALUES (N'asset'),(N'asset_tank'),(N'asset_meter'),(N'tank_level_history'),(N'party'),(N'party_contact'),
                  (N'party_bank_account'),(N'contract_term'),(N'bank_account'),(N'document'),(N'activity_log');

DROP TABLE IF EXISTS #party, #asset, #doc, #act;
CREATE TABLE #party (id bigint PRIMARY KEY);   -- parties to KEEP
CREATE TABLE #asset (id bigint PRIMARY KEY);   -- assets to DELETE
CREATE TABLE #doc   (id bigint PRIMARY KEY);   -- documents to DELETE
CREATE TABLE #act   (id bigint PRIMARY KEY);   -- activity rows to DELETE

BEGIN TRY
    BEGIN TRANSACTION;

    ---------------------------------------------------------------------- 1. what stays, what goes
    INSERT #party SELECT party_id FROM dbo.party_vendor
            UNION SELECT party_id FROM dbo.employee
            UNION SELECT party_id FROM dbo.driver;

    INSERT #asset SELECT id FROM dbo.asset
    WHERE (asset_type = N'tank' AND id NOT IN (SELECT tank_id FROM dbo.gas_station_tank))
       OR (asset_type = N'meter' AND @DeleteMeters = 1);

    -- documents / activity stay only when they belong to a record that stays
    INSERT #doc SELECT id FROM dbo.document d
    WHERE NOT ((d.entity_type IN (N'party', N'vendor', N'supplier', N'employee', N'driver') AND d.entity_id IN (SELECT id FROM #party))
            OR (d.entity_type IN (N'asset', N'vehicle', N'meter', N'tank') AND d.entity_id IN (SELECT id FROM dbo.asset) AND d.entity_id NOT IN (SELECT id FROM #asset))
            OR d.entity_type IN (N'gas_station', N'company', N'branch', N'bank_account', N'user', N'app_user'));

    INSERT #act SELECT id FROM dbo.activity_log a
    WHERE a.building_id IS NOT NULL
       OR a.entity_type IN (N'building', N'unit', N'villa', N'restaurant', N'premises', N'tenant', N'contract', N'supply_contract', N'amc_contract',
                            N'delivery_contract', N'meter_service', N'refill_request', N'maintenance_visit', N'service_request',
                            N'cd_certificate', N'cd_renewal', N'invoice', N'payment', N'credit_note', N'customer_refund', N'vendor_bill',
                            N'vendor_payment', N'voucher', N'journal_entry', N'bank_transfer', N'cylinder_delivery')
       OR (a.entity_type IN (N'asset', N'vehicle', N'meter', N'tank') AND a.entity_id IN (SELECT id FROM #asset))
       OR (a.entity_type = N'party' AND a.entity_id NOT IN (SELECT id FROM #party));

    INSERT @files SELECT id, entity_type, entity_id, file_name, file_path
    FROM dbo.document WHERE id IN (SELECT id FROM #doc) AND file_path IS NOT NULL;

    ---------------------------------------------------------------------- 2. foreign keys off
    SET @sql = N'';
    SELECT @sql += N'ALTER TABLE dbo.' + QUOTENAME(name) + N' NOCHECK CONSTRAINT ALL;' FROM @fk;
    EXEC sys.sp_executesql @sql;

    ---------------------------------------------------------------------- 3. meters back to stock, kept assets unlinked
    SELECT @InStock = v.id FROM dbo.lookup_value v JOIN dbo.lookup_type t ON t.id = v.lookup_type_id
    WHERE t.code = N'METER_STATUS' AND v.code = N'in_stock';

    UPDATE dbo.asset SET status_id = @InStock
    WHERE @InStock IS NOT NULL AND asset_type = N'meter' AND id NOT IN (SELECT id FROM #asset)
      AND id IN (SELECT meter_id FROM dbo.meter_assignment WHERE to_date IS NULL);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'asset (meters)', N'back to stock', @n);

    -- the purchase bills and the ledger are deleted, so the link to the bill and the ledger position of the cost go too
    UPDATE dbo.asset SET building_id = NULL, purchase_bill_id = NULL, cost_location = NULL
    WHERE id NOT IN (SELECT id FROM #asset) AND (building_id IS NOT NULL OR purchase_bill_id IS NOT NULL OR cost_location IS NOT NULL);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'asset (kept)', N'unlinked', @n);

    ---------------------------------------------------------------------- 4. tables cleaned partly
    UPDATE dbo.tank_level_history SET tank_refill_id = NULL WHERE tank_refill_id IS NOT NULL AND tank_id NOT IN (SELECT id FROM #asset);
    DELETE FROM dbo.tank_level_history WHERE tank_id IN (SELECT id FROM #asset);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'tank_level_history', N'deleted', @n);
    DELETE FROM dbo.asset_tank WHERE asset_id IN (SELECT id FROM #asset);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'asset_tank', N'deleted', @n);
    DELETE FROM dbo.asset_meter WHERE asset_id IN (SELECT id FROM #asset);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'asset_meter', N'deleted', @n);
    DELETE FROM dbo.asset WHERE id IN (SELECT id FROM #asset);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'asset', N'deleted', @n);

    DELETE FROM dbo.contract_term WHERE contract_id IS NOT NULL;            -- the templates in Settings stay
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'contract_term', N'deleted', @n);
    DELETE FROM dbo.document WHERE id IN (SELECT id FROM #doc);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'document', N'deleted', @n);
    DELETE FROM dbo.activity_log WHERE id IN (SELECT id FROM #act);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'activity_log', N'deleted', @n);

    DELETE FROM dbo.party_contact WHERE party_id NOT IN (SELECT id FROM #party);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'party_contact', N'deleted', @n);
    DELETE FROM dbo.party_bank_account WHERE party_id NOT IN (SELECT id FROM #party);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'party_bank_account', N'deleted', @n);
    DELETE FROM dbo.party WHERE id NOT IN (SELECT id FROM #party);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'party', N'deleted', @n);

    ---------------------------------------------------------------------- 5. tables emptied completely
    DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT name FROM @wipe ORDER BY name;
    OPEN c; FETCH NEXT FROM c INTO @name;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @sql = N'DELETE FROM dbo.' + QUOTENAME(@name) + N'; SET @r = @@ROWCOUNT;';
        EXEC sys.sp_executesql @sql, N'@r bigint OUTPUT', @r = @n OUTPUT;
        INSERT @log VALUES (@name, N'deleted', @n);
        FETCH NEXT FROM c INTO @name;
    END
    CLOSE c; DEALLOCATE c;

    ---------------------------------------------------------------------- 6. ledger accounts, bank accounts, numbering
    -- own ledger accounts of the deleted customers (1202...), and any other party account nobody uses now
    DELETE a FROM dbo.account a JOIN dbo.account g ON g.id = a.parent_account_id
    WHERE g.account_code IN (N'1202', N'2102', N'1203') AND a.is_group = 0
      AND NOT EXISTS (SELECT 1 FROM dbo.party p WHERE p.account_id = a.id)
      AND NOT EXISTS (SELECT 1 FROM dbo.account_mapping m WHERE m.debit_account_id = a.id OR m.credit_account_id = a.id)
      AND NOT EXISTS (SELECT 1 FROM dbo.bank_account b WHERE b.gl_account_id = a.id);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'account (customers)', N'deleted', @n);

    UPDATE dbo.bank_account SET opening_journal_id = NULL WHERE opening_journal_id IS NOT NULL;
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'bank_account', N'opening journal unlinked', @n);

    -- numbering restarts, except for what is kept: parties, suppliers, employees, assets, gas stations, meters
    UPDATE dbo.number_sequence SET last_value = 0
    WHERE ISNULL(last_value, 0) <> 0
      AND prefix NOT IN (N'P', N'V', N'EMP', N'AST', N'GS')
      AND NOT (prefix = N'M' AND @DeleteMeters = 0);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'number_sequence', N'restarted', @n);

    ---------------------------------------------------------------------- 7. foreign keys on again, every row checked
    -- if a kept record still points at a deleted one, this fails and everything is rolled back
    SET @sql = N'';
    SELECT @sql += N'ALTER TABLE dbo.' + QUOTENAME(name) + N' WITH CHECK CHECK CONSTRAINT ALL;' FROM @fk;
    EXEC sys.sp_executesql @sql;

    ---------------------------------------------------------------------- 8. commit or roll back
    IF @Execute = 1
    BEGIN
        INSERT INTO dbo.audit_trail (occurred_at, transaction_id, user_name, action, table_name, entity_type, entity_id, branch_id, changes)
        SELECT SYSDATETIMEOFFSET(), NEWID(), SUSER_SNAME(), N'purge', N'building', N'Building', N'*', NULL,
               N'{"script":"delete_operational_data","rows":' + CAST(ISNULL((SELECT SUM(row_count) FROM @log WHERE action = N'deleted'), 0) AS nvarchar(20)) + N'}';
        COMMIT TRANSACTION;
    END
    ELSE
        ROLLBACK TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

-- result 1: what was deleted (or would be, in a preview)
SELECT CASE WHEN @Execute = 1 THEN N'DONE' ELSE N'PREVIEW - nothing changed' END AS mode, DB_NAME() AS [database],
       tbl AS [table], action, row_count AS [rows]
FROM @log WHERE row_count > 0 ORDER BY step;

-- result 2: rows in the database now (after a real delete the first three are 0)
SELECT (SELECT COUNT(*) FROM dbo.building) AS buildings, (SELECT COUNT(*) FROM dbo.premises) AS villas_restaurants,
       (SELECT COUNT(*) FROM dbo.invoice) AS invoices, (SELECT COUNT(*) FROM dbo.employee) AS employees,
       (SELECT COUNT(*) FROM dbo.party_vendor) AS suppliers, (SELECT COUNT(*) FROM dbo.asset_vehicle) AS vehicles,
       (SELECT COUNT(*) FROM dbo.gas_station) AS gas_stations, (SELECT COUNT(*) FROM dbo.asset_meter) AS meters,
       (SELECT COUNT(*) FROM dbo.app_user) AS users;

-- result 3: uploaded files of the deleted documents
SELECT document_id, entity_type, entity_id, file_name, file_path FROM @files ORDER BY document_id;

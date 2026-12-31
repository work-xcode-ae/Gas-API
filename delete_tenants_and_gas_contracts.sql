/* =====================================================================================================
   Sedra Petrol - DELETE TENANTS, GAS SUPPLY CONTRACTS AND THEIR ACCOUNTING
   Schema: migration 20261231090000_OpenEndedContracts
   -----------------------------------------------------------------------------------------------------
   DELETES
     Contracts   : everything on the «Gas Supply Contracts» page: unit, villa and restaurant contracts, with fees, terms and signed copies
                   (unit contracts only when @IncludeVillaRestaurant = 0)
     Tenants     : every customer who is not a building / villa / restaurant owner or an AMC customer, with contacts, bank accounts,
                   mobile-app login and own ledger account. A tenant who is also a supplier / employee / driver keeps that record.
     Accounting  : invoices, receipts, credit notes, refunds and journal entries of those tenants and contracts

   KEEPS
     buildings, units (set to vacant), meters and where they are installed, owners, AMC, Civil Defense, suppliers and their bills,
     vouchers, bank data, opening balances, every other invoice / receipt / journal, settings, numbering, activity log, audit trail.
     Meter readings stay as meter history but no longer belong to a tenant or an invoice (@DeleteReadings = 1 deletes them).

   STOPS WITHOUT CHANGING ANYTHING when a journal entry or a receipt mixes a deleted record with one that stays.

   HOW TO RUN (SSMS)
     1. Stop the API and take a full backup.
     2. Run as is: PREVIEW. It does the whole delete, shows the counts, then rolls everything back.
     3. Set @Execute = 1 and @ConfirmDatabase = the database name, run again: REAL DELETE. Only the backup can undo it.
        It refuses to run without a full backup from the last 24 hours.
   ===================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Execute                bit     = 0;      -- <<< 0 = preview (rolled back), 1 = really delete
DECLARE @ConfirmDatabase        sysname = N'';    -- <<< for @Execute = 1: type the name of the database
DECLARE @IncludeVillaRestaurant bit     = 1;      -- <<< 1 = the villa / restaurant gas contracts and their invoices too (the owners stay), 0 = unit contracts only
DECLARE @DeleteReadings         bit     = 0;      -- <<< 1 = also delete the meter readings taken under the deleted contracts

IF COL_LENGTH(N'dbo.contract_supply_spec', N'deposit_before_system') IS NULL
    THROW 50001, N'This database is not up to date (start the new API once), or it is the wrong database.', 1;
IF @Execute = 1 AND @ConfirmDatabase <> DB_NAME()
    THROW 50002, N'To delete, set @ConfirmDatabase to the name of the database you are connected to.', 1;
IF @Execute = 1 AND NOT EXISTS (SELECT 1 FROM msdb.dbo.backupset
                                WHERE database_name = DB_NAME() AND type = 'D' AND backup_finish_date > DATEADD(HOUR, -24, GETDATE()))
    THROW 50003, N'No full backup of this database in the last 24 hours. Take a backup first.', 1;

DECLARE @log   TABLE (step int IDENTITY(1,1), tbl nvarchar(128), action nvarchar(60), row_count bigint);   -- survives the rollback
DECLARE @files TABLE (document_id bigint, entity_type nvarchar(100), entity_id bigint, file_name nvarchar(500), file_path nvarchar(1000));
DECLARE @manual TABLE (journal_no nvarchar(30), entry_date date, description nvarchar(max));
DECLARE @n bigint, @r int, @msg nvarchar(2000), @villaContracts bigint, @keptCustomers bigint, @before decimal(18,2), @after decimal(18,2);

DROP TABLE IF EXISTS #contract, #tenant, #party, #acc, #inv, #pay, #cn, #ref, #je, #unit;
CREATE TABLE #contract (id bigint PRIMARY KEY);
CREATE TABLE #tenant   (id bigint PRIMARY KEY);   -- customers to delete
CREATE TABLE #party    (id bigint PRIMARY KEY);   -- parties to delete (tenants with no other role)
CREATE TABLE #acc      (id bigint PRIMARY KEY);   -- their own ledger accounts
CREATE TABLE #inv      (id bigint PRIMARY KEY);
CREATE TABLE #pay      (id bigint PRIMARY KEY);
CREATE TABLE #cn       (id bigint PRIMARY KEY);
CREATE TABLE #ref      (id bigint PRIMARY KEY);
CREATE TABLE #je       (id bigint PRIMARY KEY);
CREATE TABLE #unit     (id bigint PRIMARY KEY);

BEGIN TRY
    BEGIN TRANSACTION;

    ---------------------------------------------------------------------- 1. contracts and tenants
    INSERT #contract SELECT id FROM dbo.contract WHERE contract_type = N'supply' OR (@IncludeVillaRestaurant = 1 AND contract_type = N'delivery');
    SELECT @villaContracts = COUNT(*) FROM dbo.contract WHERE contract_type = N'delivery' AND id NOT IN (SELECT id FROM #contract);

    INSERT #tenant SELECT c.party_id FROM dbo.party_customer c
    WHERE NOT EXISTS (SELECT 1 FROM dbo.building_owner o WHERE o.party_id = c.party_id)
      AND NOT EXISTS (SELECT 1 FROM dbo.premises p WHERE p.owner_party_id = c.party_id)
      AND NOT EXISTS (SELECT 1 FROM dbo.contract_amc_spec a WHERE a.owner_party_id = c.party_id)
      AND NOT EXISTS (SELECT 1 FROM dbo.contract_delivery_spec d WHERE d.customer_party_id = c.party_id);
    SELECT @keptCustomers = COUNT(*) FROM dbo.party_customer WHERE party_id NOT IN (SELECT id FROM #tenant);

    INSERT #party SELECT id FROM #tenant t
    WHERE NOT EXISTS (SELECT 1 FROM dbo.party_vendor v WHERE v.party_id = t.id)
      AND NOT EXISTS (SELECT 1 FROM dbo.employee e WHERE e.party_id = t.id)
      AND NOT EXISTS (SELECT 1 FROM dbo.driver d WHERE d.party_id = t.id);

    INSERT #acc SELECT DISTINCT a.id FROM dbo.party p JOIN dbo.account a ON a.id = p.account_id
    WHERE p.id IN (SELECT id FROM #party) AND a.is_group = 0
      AND NOT EXISTS (SELECT 1 FROM dbo.party q WHERE q.account_id = a.id AND q.id NOT IN (SELECT id FROM #party))
      AND NOT EXISTS (SELECT 1 FROM dbo.account k WHERE k.parent_account_id = a.id)
      AND NOT EXISTS (SELECT 1 FROM dbo.account_mapping m WHERE m.debit_account_id = a.id OR m.credit_account_id = a.id)
      AND NOT EXISTS (SELECT 1 FROM dbo.bank_account b WHERE b.gl_account_id = a.id);

    -- also the units of ended contracts: they stay «occupied» until somebody ends the tenancy
    INSERT #unit SELECT DISTINCT unit_id FROM dbo.contract WHERE id IN (SELECT id FROM #contract) AND unit_id IS NOT NULL
      AND unit_id NOT IN (SELECT unit_id FROM dbo.contract WHERE id NOT IN (SELECT id FROM #contract) AND is_active = 1 AND unit_id IS NOT NULL);

    ---------------------------------------------------------------------- 2. their documents
    INSERT #inv SELECT id FROM dbo.invoice i
    WHERE i.tenant_id IN (SELECT id FROM #tenant) OR i.contract_id IN (SELECT id FROM #contract)
       OR EXISTS (SELECT 1 FROM dbo.premises_refill_invoice r WHERE r.invoice_id = i.id AND r.contract_id IN (SELECT id FROM #contract));

    INSERT #cn SELECT id FROM dbo.credit_note WHERE tenant_id IN (SELECT id FROM #tenant) OR invoice_id IN (SELECT id FROM #inv);

    -- receipts of the tenants; for a customer who stays (an owner who also rents), receipts used only for the deleted invoices
    INSERT #pay SELECT id FROM dbo.payment p
    WHERE p.tenant_id IN (SELECT id FROM #tenant)
       OR (EXISTS (SELECT 1 FROM dbo.payment_allocation a WHERE a.payment_id = p.id AND a.invoice_id IN (SELECT id FROM #inv))
           AND NOT EXISTS (SELECT 1 FROM dbo.payment_allocation a WHERE a.payment_id = p.id AND a.invoice_id NOT IN (SELECT id FROM #inv))
           AND p.amount = (SELECT SUM(a.amount) FROM dbo.payment_allocation a WHERE a.payment_id = p.id));

    INSERT #ref SELECT id FROM dbo.customer_refund r WHERE r.tenant_id IN (SELECT id FROM #tenant);

    ---------------------------------------------------------------------- 3. their journal entries
    INSERT #je
    SELECT journal_entry_id FROM dbo.invoice WHERE id IN (SELECT id FROM #inv) AND journal_entry_id IS NOT NULL
    UNION SELECT journal_entry_id FROM dbo.payment WHERE id IN (SELECT id FROM #pay) AND journal_entry_id IS NOT NULL
    UNION SELECT journal_entry_id FROM dbo.credit_note WHERE id IN (SELECT id FROM #cn) AND journal_entry_id IS NOT NULL
    UNION SELECT journal_entry_id FROM dbo.customer_refund WHERE id IN (SELECT id FROM #ref) AND journal_entry_id IS NOT NULL
    UNION SELECT id FROM dbo.journal_entry WHERE source_type = N'invoice' AND source_id IN (SELECT id FROM #inv)
    UNION SELECT id FROM dbo.journal_entry WHERE source_type IN (N'payment', N'deposit_offset') AND source_id IN (SELECT id FROM #pay)
    UNION SELECT id FROM dbo.journal_entry WHERE source_type = N'credit_note' AND source_id IN (SELECT id FROM #cn)
    UNION SELECT id FROM dbo.journal_entry WHERE source_type = N'customer_refund' AND source_id IN (SELECT id FROM #ref)
    UNION SELECT id FROM dbo.journal_entry WHERE source_type IN (N'deposit_refund', N'opening_deposit') AND source_id IN (SELECT id FROM #contract)
    UNION SELECT journal_entry_id FROM dbo.journal_line
          WHERE contract_id IN (SELECT id FROM #contract) OR tenant_id IN (SELECT id FROM #tenant) OR account_id IN (SELECT id FROM #acc);

    -- an entry and its reversal go together
    SET @r = 1;
    WHILE @r > 0
    BEGIN
        INSERT #je SELECT x.id FROM (
            SELECT j.reversed_entry_id AS id FROM dbo.journal_entry j WHERE j.id IN (SELECT id FROM #je) AND j.reversed_entry_id IS NOT NULL
            UNION SELECT j.id FROM dbo.journal_entry j WHERE j.reversed_entry_id IN (SELECT id FROM #je)) x
        WHERE x.id NOT IN (SELECT id FROM #je);
        SET @r = @@ROWCOUNT;
    END;

    ---------------------------------------------------------------------- 4. stop when something that stays would be damaged
    SET @msg = NULL;
    SELECT @msg = STRING_AGG(CAST(journal_no AS nvarchar(max)), N', ') FROM (SELECT DISTINCT TOP 30 j.journal_no
        FROM dbo.journal_line l JOIN dbo.journal_entry j ON j.id = l.journal_entry_id
        WHERE j.id IN (SELECT id FROM #je)
          AND (l.vendor_id IS NOT NULL
               OR (l.contract_id IS NOT NULL AND l.contract_id NOT IN (SELECT id FROM #contract))
               OR (l.tenant_id IS NOT NULL AND l.tenant_id NOT IN (SELECT id FROM #tenant) AND l.contract_id IS NULL
                   AND NOT (j.source_type IN (N'payment', N'deposit_offset') AND j.source_id IN (SELECT id FROM #pay))
                   AND NOT (j.source_type = N'invoice' AND j.source_id IN (SELECT id FROM #inv))
                   AND NOT (j.source_type = N'credit_note' AND j.source_id IN (SELECT id FROM #cn))))) x;
    IF @msg IS NOT NULL
    BEGIN
        SET @msg = N'Nothing was changed. These journal entries mix a tenant or contract to delete with another party; correct them first: ' + @msg;
        THROW 50010, @msg, 1;
    END;

    SELECT @msg = STRING_AGG(CAST(no AS nvarchar(max)), N', ') FROM (
        SELECT p.receipt_no AS no FROM dbo.payment p JOIN dbo.payment_allocation a ON a.payment_id = p.id
        WHERE (p.id IN (SELECT id FROM #pay) AND a.invoice_id NOT IN (SELECT id FROM #inv)) OR (p.id NOT IN (SELECT id FROM #pay) AND a.invoice_id IN (SELECT id FROM #inv))
        UNION
        SELECT c.credit_note_no FROM dbo.credit_note c JOIN dbo.credit_note_allocation a ON a.credit_note_id = c.id
        WHERE (c.id IN (SELECT id FROM #cn) AND a.invoice_id NOT IN (SELECT id FROM #inv)) OR (c.id NOT IN (SELECT id FROM #cn) AND a.invoice_id IN (SELECT id FROM #inv))
        UNION
        SELECT r.refund_no FROM dbo.customer_refund r JOIN dbo.customer_refund_source s ON s.refund_id = r.id
        WHERE r.id NOT IN (SELECT id FROM #ref) AND (s.payment_id IN (SELECT id FROM #pay) OR s.credit_note_id IN (SELECT id FROM #cn))) x;
    IF @msg IS NOT NULL
    BEGIN
        SET @msg = N'Nothing was changed. These receipts / credit notes / refunds belong partly to a deleted invoice and partly to one that stays; correct them first: ' + @msg;
        THROW 50011, @msg, 1;
    END;

    INSERT @manual SELECT journal_no, entry_date, description FROM dbo.journal_entry WHERE id IN (SELECT id FROM #je) AND ISNULL(source_type, N'manual') = N'manual';
    INSERT @files SELECT id, entity_type, entity_id, file_name, file_path FROM dbo.document
    WHERE (entity_type IN (N'supply_contract', N'delivery_contract', N'contract') AND entity_id IN (SELECT id FROM #contract))
       OR (entity_type IN (N'tenant', N'customer') AND entity_id IN (SELECT id FROM #tenant))
       OR (entity_type = N'party' AND entity_id IN (SELECT id FROM #party))
       OR (entity_type = N'invoice' AND entity_id IN (SELECT id FROM #inv))
       OR (entity_type = N'payment' AND entity_id IN (SELECT id FROM #pay));
    SELECT @before = ISNULL(SUM(ISNULL(debit, 0) - ISNULL(credit, 0)), 0) FROM dbo.journal_line WHERE journal_entry_id NOT IN (SELECT id FROM #je);

    ---------------------------------------------------------------------- 5. records that stay but point at deleted ones
    UPDATE dbo.unit SET status_id = (SELECT v.id FROM dbo.lookup_value v JOIN dbo.lookup_type t ON t.id = v.lookup_type_id WHERE t.code = N'UNIT_STATUS' AND v.code = N'vacant')
    WHERE id IN (SELECT id FROM #unit)
      AND status_id IN (SELECT v.id FROM dbo.lookup_value v JOIN dbo.lookup_type t ON t.id = v.lookup_type_id WHERE t.code = N'UNIT_STATUS' AND v.code = N'occupied')
      AND EXISTS (SELECT 1 FROM dbo.lookup_value v JOIN dbo.lookup_type t ON t.id = v.lookup_type_id WHERE t.code = N'UNIT_STATUS' AND v.code = N'vacant');
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'unit', N'set to vacant', @n);

    UPDATE dbo.invoice_item SET meter_reading_id = NULL WHERE invoice_id IN (SELECT id FROM #inv) AND meter_reading_id IS NOT NULL;
    IF @DeleteReadings = 1
    BEGIN
        DELETE FROM dbo.meter_reading WHERE contract_id IN (SELECT id FROM #contract);
        SET @n = @@ROWCOUNT; INSERT @log VALUES (N'meter_reading', N'deleted', @n);
    END;
    UPDATE dbo.meter_reading SET contract_id = CASE WHEN contract_id IN (SELECT id FROM #contract) THEN NULL ELSE contract_id END,
                                 invoice_id  = CASE WHEN invoice_id  IN (SELECT id FROM #inv) THEN NULL ELSE invoice_id END
    WHERE contract_id IN (SELECT id FROM #contract) OR invoice_id IN (SELECT id FROM #inv);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'meter_reading', N'kept, unlinked', @n);

    UPDATE dbo.meter_service SET contract_id = NULL WHERE contract_id IN (SELECT id FROM #contract);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'meter_service', N'kept, unlinked', @n);
    UPDATE dbo.meter_service SET fee_invoice_item_id = NULL WHERE fee_invoice_item_id IN (SELECT id FROM dbo.invoice_item WHERE invoice_id IN (SELECT id FROM #inv));
    UPDATE dbo.meter_topup SET payment_id = NULL WHERE payment_id IN (SELECT id FROM #pay);
    UPDATE dbo.service_request SET tenant_id = NULL WHERE tenant_id IN (SELECT id FROM #tenant);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'service_request', N'kept, unlinked', @n);
    UPDATE dbo.amc_payment_schedule SET invoice_id = NULL WHERE invoice_id IN (SELECT id FROM #inv);
    UPDATE dbo.cylinder_delivery SET invoice_id = NULL WHERE invoice_id IN (SELECT id FROM #inv);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'cylinder_delivery', N'kept, unlinked', @n);
    UPDATE dbo.bank_statement_line SET journal_line_id = NULL, status = N'unmatched', matched_at = NULL, matched_by = NULL
    WHERE journal_line_id IN (SELECT id FROM dbo.journal_line WHERE journal_entry_id IN (SELECT id FROM #je));
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'bank_statement_line', N'kept, unmatched again', @n);

    ---------------------------------------------------------------------- 6. delete
    DELETE FROM dbo.customer_refund_source WHERE refund_id IN (SELECT id FROM #ref);
    DELETE FROM dbo.credit_note_allocation WHERE credit_note_id IN (SELECT id FROM #cn);
    DELETE FROM dbo.payment_allocation WHERE payment_id IN (SELECT id FROM #pay);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'payment_allocation', N'deleted', @n);
    DELETE FROM dbo.credit_note_line WHERE credit_note_id IN (SELECT id FROM #cn);
    DELETE FROM dbo.customer_refund WHERE id IN (SELECT id FROM #ref);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'customer_refund', N'deleted', @n);
    DELETE FROM dbo.credit_note WHERE id IN (SELECT id FROM #cn);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'credit_note', N'deleted', @n);
    DELETE FROM dbo.payment WHERE id IN (SELECT id FROM #pay);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'payment (receipts)', N'deleted', @n);
    DELETE FROM dbo.premises_refill_invoice WHERE invoice_id IN (SELECT id FROM #inv) OR contract_id IN (SELECT id FROM #contract);
    DELETE FROM dbo.invoice_installment WHERE invoice_id IN (SELECT id FROM #inv);
    DELETE FROM dbo.invoice_item WHERE invoice_id IN (SELECT id FROM #inv);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'invoice_item', N'deleted', @n);
    DELETE FROM dbo.invoice WHERE id IN (SELECT id FROM #inv);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'invoice', N'deleted', @n);

    DELETE FROM dbo.journal_approval WHERE journal_entry_id IN (SELECT id FROM #je);
    DELETE FROM dbo.journal_line WHERE journal_entry_id IN (SELECT id FROM #je);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'journal_line', N'deleted', @n);
    UPDATE dbo.journal_entry SET reversed_entry_id = NULL WHERE id IN (SELECT id FROM #je) AND reversed_entry_id IS NOT NULL;
    DELETE FROM dbo.journal_entry WHERE id IN (SELECT id FROM #je);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'journal_entry', N'deleted', @n);

    DELETE FROM dbo.contract_term WHERE contract_id IN (SELECT id FROM #contract);
    DELETE FROM dbo.contract_fee WHERE contract_id IN (SELECT id FROM #contract);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'contract_fee', N'deleted', @n);
    DELETE FROM dbo.contract_supply_spec WHERE contract_id IN (SELECT id FROM #contract);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'contract (units)', N'deleted', @n);
    DELETE FROM dbo.contract_delivery_spec WHERE contract_id IN (SELECT id FROM #contract);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'contract (villas / restaurants)', N'deleted', @n);
    DELETE FROM dbo.contract WHERE id IN (SELECT id FROM #contract);

    DELETE FROM dbo.document WHERE id IN (SELECT document_id FROM @files);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'document', N'deleted', @n);
    DELETE FROM dbo.notification WHERE (entity_type = N'supply_contract' AND entity_id IN (SELECT id FROM #contract))
       OR (entity_type = N'tenant' AND entity_id IN (SELECT id FROM #tenant)) OR (entity_type = N'invoice' AND entity_id IN (SELECT id FROM #inv))
       OR (entity_type = N'payment' AND entity_id IN (SELECT id FROM #pay));

    DELETE FROM dbo.customer_session WHERE account_id IN (SELECT id FROM dbo.customer_account WHERE tenant_id IN (SELECT id FROM #tenant));
    DELETE FROM dbo.customer_account WHERE tenant_id IN (SELECT id FROM #tenant);
    DELETE FROM dbo.party_customer WHERE party_id IN (SELECT id FROM #tenant);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'tenant', N'deleted', @n);
    DELETE FROM dbo.party_contact WHERE party_id IN (SELECT id FROM #party);
    DELETE FROM dbo.party_bank_account WHERE party_id IN (SELECT id FROM #party);
    DELETE FROM dbo.party WHERE id IN (SELECT id FROM #party);
    DELETE FROM dbo.account WHERE id IN (SELECT id FROM #acc);
    SET @n = @@ROWCOUNT; INSERT @log VALUES (N'account (tenants)', N'deleted', @n);

    ---------------------------------------------------------------------- 7. checks, then commit or roll back
    IF EXISTS (SELECT 1 FROM dbo.journal_line GROUP BY journal_entry_id HAVING SUM(ISNULL(debit, 0)) <> SUM(ISNULL(credit, 0)))
        THROW 50020, N'An entry that stays is not balanced. Everything was rolled back.', 1;
    SELECT @after = ISNULL(SUM(ISNULL(debit, 0) - ISNULL(credit, 0)), 0) FROM dbo.journal_line;
    IF @after <> @before THROW 50021, N'The remaining ledger changed. Everything was rolled back.', 1;

    IF @Execute = 1
    BEGIN
        INSERT INTO dbo.audit_trail (occurred_at, transaction_id, user_name, action, table_name, entity_type, entity_id, branch_id, changes)
        SELECT SYSDATETIMEOFFSET(), NEWID(), SUSER_SNAME(), N'purge', N'contract', N'SupplyContract', N'*', NULL,
               N'{"script":"delete_tenants_and_gas_contracts","contracts":' + CAST((SELECT COUNT(*) FROM #contract) AS nvarchar(20))
               + N',"tenants":' + CAST((SELECT COUNT(*) FROM #tenant) AS nvarchar(20)) + N',"journals":' + CAST((SELECT COUNT(*) FROM #je) AS nvarchar(20)) + N'}';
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
SELECT CASE WHEN @Execute = 1 THEN N'DONE' ELSE N'PREVIEW - nothing changed' END AS mode, DB_NAME() AS [database], tbl AS [table], action, row_count AS [rows]
FROM @log WHERE row_count > 0 ORDER BY step;
-- result 2: what stays
SELECT @villaContracts AS villa_restaurant_gas_contracts_kept, @keptCustomers AS owner_customers_kept;
-- result 3: manual journal entries that are deleted because they name a tenant or a contract - check these
SELECT journal_no, entry_date, description FROM @manual ORDER BY entry_date;
-- result 4: uploaded files of the deleted documents (move them out of App_Data/uploads)
SELECT document_id, entity_type, entity_id, file_name, file_path FROM @files ORDER BY document_id;

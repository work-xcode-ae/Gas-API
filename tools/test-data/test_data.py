#!/usr/bin/env python3
"""
One TEST set (building, owner, unit, meter, tenant, contracts, readings, invoices) for testing the customer mobile app, and its removal.
Runs on the server, as root, next to usp_delete_building_data.sql:

    python3 test_data.py add --url https://api.example.com     creates it through the normal API (asks for a portal admin login)
    python3 test_data.py terms                                 adds the standard contract terms ("add" already does this)
    python3 test_data.py preview                               what a removal would delete; changes nothing
    python3 test_data.py remove                                deletes it in one transaction and sets the unused numbers back

Always back up the database first. The database connection comes from the settings of the running API service.
"""
import argparse, datetime, getpass, glob, json, os, re, subprocess, sys, urllib.error, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
STATE = os.path.join(HERE, 'test_data_state.json')
SERVICE = os.environ.get('GAS_SERVICE', 'gas-api.service')
NAME, OWNER, TENANT, EMAIL = 'TEST - Mobile App Building', 'TEST Owner', 'TEST Tenant', 'mobile.test@example.com'


# ------------------------------------------------------------------ database
def connection():
    show = lambda p: subprocess.run(['systemctl', 'show', SERVICE, '-p', p, '--value'], text=True, capture_output=True).stdout.strip()
    folder, pid = show('WorkingDirectory'), show('MainPID')
    if not os.path.isdir(folder) or pid in ('', '0'): sys.exit(f'{SERVICE} is not running')
    env = dict(x.split('=', 1) for x in open(f'/proc/{pid}/environ', 'rb').read().decode(errors='replace').split('\0') if '=' in x)
    name = env.get('ASPNETCORE_ENVIRONMENT') or env.get('DOTNET_ENVIRONMENT') or 'Production'
    cs = None
    for f in ('appsettings.json', f'appsettings.{name}.json'):
        p = os.path.join(folder, f)
        if os.path.exists(p):
            m = re.search(r'^\s*"SedraPetrol"\s*:\s*("(?:[^"\\]|\\.)*")', open(p, encoding='utf-8-sig').read(), re.M)
            if m: cs = json.loads(m.group(1))
    cs = env.get('ConnectionStrings__SedraPetrol') or cs
    if not cs: sys.exit('database connection not found in the settings')
    kv = {k.strip().lower(): v.strip().strip('"\'') for k, v in (x.split('=', 1) for x in cs.split(';') if '=' in x)}
    get = lambda *ks: next((kv[k] for k in ks if k in kv), None)
    return get('server', 'data source') or 'localhost', get('database', 'initial catalog'), get('user id', 'uid', 'user'), get('password', 'pwd')


def sql(text):
    """Runs a script (GO between batches) and returns its rows. Stops at the first error."""
    server, db, user, pw = connection()
    tool = next(iter(sorted(glob.glob('/opt/mssql-tools*/bin/sqlcmd'), reverse=True)), None) or 'sqlcmd'
    env = dict(os.environ)
    if pw: env['SQLCMDPASSWORD'] = pw
    cmd = [tool, '-C', '-I', '-b', '-S', server, '-d', db, '-h', '-1', '-W', '-s', '|'] + (['-U', user] if user else ['-E'])
    r = subprocess.run(cmd, input='SET NOCOUNT ON;\nGO\n' + text + '\nGO\n', env=env, text=True, capture_output=True)
    if r.returncode or re.search(r'^Msg \d+, Level 1[1-9]', r.stdout, re.M): sys.exit('DATABASE ERROR, nothing was changed:\n' + (r.stdout + r.stderr).strip())
    return [l.split('|') for l in r.stdout.splitlines() if l.strip()]


def real_totals():
    """Everything that is not TEST: must be the same before and after a removal."""
    return sql("SELECT 'buildings', COUNT(*), 0 FROM building WHERE ISNULL(name_en, '') NOT LIKE 'TEST%' UNION ALL "
               "SELECT 'customers', COUNT(*), 0 FROM party_customer c JOIN party p ON p.id = c.party_id WHERE ISNULL(p.name_en, '') NOT LIKE 'TEST%' UNION ALL "
               "SELECT 'invoices', COUNT(*), ISNULL(SUM(i.total_amount), 0) FROM invoice i JOIN party p ON p.id = i.tenant_id WHERE ISNULL(p.name_en, '') NOT LIKE 'TEST%' UNION ALL "
               "SELECT 'receipts', COUNT(*), ISNULL(SUM(i.amount), 0) FROM payment i JOIN party p ON p.id = i.tenant_id WHERE ISNULL(p.name_en, '') NOT LIKE 'TEST%'")


# ------------------------------------------------------------------ add
def add(url):
    if sql(f"SELECT id FROM building WHERE name_en = N'{NAME}'"): sys.exit('The TEST building already exists. Remove it first.')
    if sql(f"SELECT id FROM party WHERE email = N'{EMAIL}' OR name_en IN (N'{OWNER}', N'{TENANT}')"): sys.exit('A TEST customer or owner already exists. Check it first.')
    place = sql('SELECT TOP 1 branch_id, city_id FROM building WHERE is_deleted = 0 AND city_id IS NOT NULL ORDER BY id') or sql('SELECT TOP 1 b.id, c.id FROM branch b CROSS JOIN city c ORDER BY b.id, c.id')
    branch, city = map(int, place[0])
    token = None

    def call(method, path, body=None):
        head = {'Content-Type': 'application/json', 'User-Agent': 'test-data'}
        if token: head['Authorization'] = 'Bearer ' + token
        req = urllib.request.Request(url.rstrip('/') + '/api' + path, method=method, data=None if body is None else json.dumps(body).encode(), headers=head)
        try:
            with urllib.request.urlopen(req, timeout=60) as r:
                s = r.read(); return json.loads(s) if s else None
        except urllib.error.HTTPError as e:
            hint = '' if path == '/auth/login' else '\nPart of the TEST set may exist. Run "preview" and "remove", then try again.'
            sys.exit(f'FAILED: {method} {path} ({e.code}) {e.read().decode(errors="replace")[:400]}{hint}')

    email = input('Portal admin email: ').strip()
    token = call('POST', '/auth/login', {'email': email, 'password': getpass.getpass('Password (hidden): ')})['token']

    today = datetime.date.today().isoformat()
    state = dict(created=today, numbers={f'{p}|{y}': int(v) for p, y, v in sql("SELECT prefix, ISNULL(CAST([year] AS varchar(4)), ''), ISNULL(last_value, 0) FROM number_sequence WHERE is_deleted = 0 AND branch_id IS NULL")})
    save = lambda: json.dump(state, open(STATE, 'w'), indent=1)
    save()

    b = call('POST', '/buildings', dict(branchId=branch, nameEn=NAME, nameAr='اختبار - مبنى التطبيق', cityId=city, street='TEST Street', totalFloors=1, status='active',
        owners=[dict(party=dict(partyType='individual', nameEn=OWNER, nameAr='مالك اختبار', phone='0500000001', cityId=city), isPrimary=True, ownershipPercentage=100)],
        tanks=[dict(tankNo='TEST-T1', gasType='LPG', capacityLitres=1000, currentLevelLitres=800, serialNo='TEST-TANK-1')],
        units=[dict(no='101', floor=1, type='residential', area=90, bedrooms=2, bathrooms=1)]))['id']
    state['building'] = b; save()
    unit = call('GET', f'/units?buildingId={b}&pageSize=0')['items'][0]['id']
    meter = call('POST', '/meters', dict(branchId=branch, meterNo='TEST-M-101', serial='TEST-SN-101', unitId=unit, type='smart', brand='TEST', model='TEST', installDate='2026-10-01', initialReading=100))['id']
    t = call('POST', '/tenants', dict(branchId=branch, nameEn=TENANT, nameAr='مستأجر اختبار', phone='0500000002', email=EMAIL, cityId=city, emiratesId='784-1990-0000001-1', unitId=unit,
        contract=dict(unitId=unit, startDate='2026-10-01', durationMonths=12, autoRenew=False, openingReading=100, openingReadingDate='2026-10-01T10:00:00+04:00', depositAmount=500,
            status='active', usageType='residential', billByEmail=False, billingCycleMonths=1,
            fees=[dict(type='gas_price', cycle='per_m3', amount=10, effectiveFrom='2026-10-01'), dict(type='service', cycle='monthly', amount=10, effectiveFrom='2026-10-01')])))
    tenant, contract = t['id'], t['contractId']

    invoices = []
    for start, end, value in (('2026-10-01', '2026-10-31', 108), ('2026-11-01', '2026-11-30', 117), ('2026-12-01', '2026-12-31', 129)):
        call('POST', f'/meters/{meter}/readings', dict(readingValue=value, readingDate=end + 'T11:00:00+04:00', method='manual'))
        r = call('POST', f'/supply-contracts/{contract}/generate-invoice', dict(periodStart=start, periodEnd=end, issue=True, issueDate=today))
        if not r.get('created'): sys.exit(f'FAILED: the invoice of {start} was not created: {r}')
        invoices.append(r)
    pay = lambda inv, amount: call('POST', '/payments', dict(tenantId=tenant, amount=amount, date=today, method='cash', invoiceId=inv['id'], notes='TEST'))
    pay(invoices[0], invoices[0]['totalAmount']); pay(invoices[1], 50)
    yesterday = (datetime.date.today() - datetime.timedelta(days=1)).isoformat()
    call('POST', '/invoices', dict(tenantId=tenant, buildingId=b, contractId=contract, type='connection', issueDate=yesterday, dueDate=yesterday, issue=True, notes='TEST',
        items=[dict(itemType='connection', description='TEST connection', quantity=1, unitPrice=100, vatRate=5)]))
    periods = (('2027-01-01', '2027-06-30'), ('2027-07-01', '2027-12-31'), ('2028-01-01', '2028-06-30'), ('2028-07-01', '2028-12-31'))
    call('POST', '/amc-contracts', dict(buildingId=b, startDate='2027-01-01', endDate='2028-12-31', annualValue=1000, visitFrequency='quarterly', visitsTotal=None, emergencyIncluded=False, status='active',
        scope=['TEST'], generateVisits=True, autoPaymentSchedule=False,
        paymentSchedule=[dict(label=f'TEST {i + 1}', dueDate=s, amount=500, periodStart=s, periodEnd=e) for i, (s, e) in enumerate(periods)]))
    access = call('PUT', f'/tenants/{tenant}/mobile-access', dict(enabled=True))

    print('\nTEST building:', sql(f'SELECT code FROM building WHERE id = {b}')[0][0], ' unit 101, meter TEST-M-101')
    for no, total, paid, who in sql(f"SELECT i.invoice_no, i.total_amount, ISNULL((SELECT SUM(a.amount) FROM payment_allocation a WHERE a.invoice_id = i.id), 0), p.name_en FROM invoice i JOIN party p ON p.id = i.tenant_id WHERE i.building_id = {b} ORDER BY i.id"):
        print(f'  {no}  total {total}  paid {paid}  {who}')
    others = sql(f"SELECT COUNT(*) FROM customer_account WHERE is_enabled = 1 AND tenant_id <> {tenant}")[0][0]
    print(f'App sign-in email: {EMAIL}   app access: {"on" if access["enabled"] else "OFF"}   fixed test code: {"yes" if access["testMode"] else "NO - codes go by email, this address cannot receive them"}')
    if others != '0': print(f'WARNING: {others} other customer(s) also have app access. Switch it off in the portal while the fixed test code is in use.')
    terms()
    print('ADD DONE')


def terms():
    """The standard terms of Settings on the TEST gas contract, like a contract made in the portal. Safe to run again."""
    b = int(json.load(open(STATE))['building']) if os.path.exists(STATE) else 0
    n = sql(f"""DECLARE @c bigint = (SELECT MAX(c.id) FROM [contract] c JOIN contract_supply_spec s ON s.contract_id = c.id JOIN party p ON p.id = s.tenant_id JOIN unit u ON u.id = c.unit_id
        JOIN building b ON b.id = u.building_id WHERE b.id = {b} AND b.name_en = N'{NAME}' AND p.name_en = N'{TENANT}');
    IF @c IS NOT NULL AND NOT EXISTS (SELECT 1 FROM contract_term WHERE contract_id = @c)
        INSERT INTO contract_term (contract_type, contract_id, source_id, category, text_ar, is_custom, is_modified, is_default, is_active, is_deleted, sort_order, created_at, updated_at)
        SELECT contract_type, @c, id, category, text_ar, 0, 0, 0, 1, 0, sort_order, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET() FROM contract_term
        WHERE contract_id IS NULL AND contract_type = 'supply' AND is_active = 1 AND is_default = 1 AND is_deleted = 0;
    SELECT COUNT(*) FROM contract_term WHERE contract_id = @c;""")[0][0]
    print('Terms on the TEST gas contract:', n)


# ------------------------------------------------------------------ preview / remove
NUMBERS = """SELECT invoice_no AS no FROM invoice UNION ALL SELECT receipt_no FROM payment UNION ALL SELECT journal_no FROM journal_entry UNION ALL SELECT contract_no FROM [contract]
 UNION ALL SELECT visit_no FROM maintenance_visit UNION ALL SELECT code FROM building UNION ALL SELECT party_code FROM party UNION ALL SELECT credit_note_no FROM credit_note
 UNION ALL SELECT service_no FROM meter_service UNION ALL SELECT refund_no FROM customer_refund UNION ALL SELECT request_no FROM service_request"""
PREFIXES = ('INV', 'RCP', 'JE', 'GSC', 'AMC', 'MV', 'B', 'P', 'CN', 'MS', 'RF', 'SR')


def remove(execute):
    if not os.path.exists(STATE): sys.exit(f'{STATE} not found: nothing was added by this tool.')
    state = json.load(open(STATE))
    if 'building' not in state: sys.exit('No TEST building was created.')
    b = int(state['building'])
    row = sql(f"SELECT code FROM building WHERE id = {b} AND name_en = N'{NAME}'")
    if not row: sys.exit('The TEST building is not there any more, or its name was changed. Nothing was deleted.')
    code = row[0][0]
    strangers = sql(f"""SELECT DISTINCT p.name_en FROM party p WHERE ISNULL(p.name_en, '') NOT LIKE 'TEST%' AND p.id IN (
        SELECT s.tenant_id FROM contract_supply_spec s JOIN [contract] c ON c.id = s.contract_id WHERE c.building_id = {b} OR c.unit_id IN (SELECT id FROM unit WHERE building_id = {b})
        UNION SELECT tenant_id FROM invoice WHERE building_id = {b} UNION SELECT party_id FROM building_owner WHERE building_id = {b})""")
    if strangers: sys.exit('STOPPED: people who are not TEST are linked to this building: ' + ', '.join(r[0] for r in strangers))
    print(f'Building {code}: {NAME}')
    proc = open(os.path.join(HERE, 'usp_delete_building_data.sql'), encoding='utf-8-sig').read().replace('CREATE OR ALTER PROCEDURE dbo.usp_delete_building_data', 'CREATE PROCEDURE #delete_test')
    # invoices made in the portal for the TEST customer without choosing the building belong to the set too
    start = 'BEGIN TRANSACTION;'
    if proc.count(start) != 1: sys.exit('usp_delete_building_data.sql has changed: check this tool first.')
    proc = proc.replace(start, start + f" UPDATE dbo.invoice SET building_id = {b} WHERE building_id IS NULL AND tenant_id IN (SELECT id FROM dbo.party WHERE name_en IN (N'{TENANT}', N'{OWNER}'));")
    if 'customer_account' not in proc: sys.exit('usp_delete_building_data.sql is the old version.')
    run = f"EXEC #delete_test @BuildingId = {b}, @ConfirmCode = N'{code}', @Execute = {int(execute)}, @DeleteMeters = 1, @DeleteParties = 1;"
    if not execute:
        show(sql(proc + '\nGO\n' + run)); print('PREVIEW DONE - nothing was changed'); return

    before = real_totals()
    if input('Type REMOVE to delete the rows shown by "preview": ').strip() != 'REMOVE': sys.exit('Cancelled. Nothing was changed.')
    saved = ', '.join(f"(N'{k.split('|')[0]}', {k.split('|')[1] or 'NULL'}, {int(v)})" for k, v in state['numbers'].items() if k.split('|')[0] in PREFIXES) or "(N'-', NULL, 0)"
    # a number goes back only as far as the highest number that a remaining document uses, and never below the value saved before the test
    counters = f"""
DECLARE @saved TABLE (prefix nvarchar(20), [year] int, v int); INSERT INTO @saved VALUES {saved};
DECLARE @used TABLE (no nvarchar(60)); INSERT INTO @used SELECT no FROM ({NUMBERS}) x WHERE no IS NOT NULL;
WITH s AS (SELECT q.last_value, target = (SELECT MAX(v) FROM (
        SELECT v FROM @saved z WHERE z.prefix = q.prefix AND ISNULL(z.[year], 0) = ISNULL(q.[year], 0) UNION ALL SELECT 0 UNION ALL
        SELECT TRY_CAST(SUBSTRING(u.no, LEN(k.head) + 1, 20) AS int) FROM @used u WHERE LEFT(u.no, LEN(k.head)) = k.head) m)
    FROM number_sequence q CROSS APPLY (SELECT head = q.prefix + '-' + ISNULL(CAST(q.[year] AS varchar(4)) + '-', '')) k
    WHERE q.is_deleted = 0 AND q.branch_id IS NULL AND q.prefix IN ({', '.join(f"N'{p}'" for p in PREFIXES)}))
UPDATE s SET last_value = target WHERE target < last_value;
SELECT 'number counters set back', @@ROWCOUNT;"""
    show(sql(proc + '\nGO\nSET XACT_ABORT ON;\nBEGIN TRANSACTION;\nUPDATE number_sequence SET last_value = last_value;   -- no new numbers meanwhile\n' + run + counters + '\nCOMMIT TRANSACTION;'))
    after = real_totals()
    left = sql("SELECT (SELECT COUNT(*) FROM building WHERE name_en LIKE 'TEST%') + (SELECT COUNT(*) FROM party WHERE name_en LIKE 'TEST%') + (SELECT COUNT(*) FROM account WHERE name_en LIKE 'TEST %')")[0][0]
    print('Real data before:', ', '.join(' '.join(r) for r in before)); print('Real data after: ', ', '.join(' '.join(r) for r in after)); print('TEST records left:', left)
    os.rename(STATE, STATE + '.removed')
    print('REMOVE DONE' if before == after and left == '0' else 'REMOVED, BUT CHECK THE LINES ABOVE (a difference can also be real work saved at the same moment)')


def show(rows):
    for r in rows: print('  ' + '  '.join(r[2:] if r[0].startswith(('DONE', 'DRY RUN')) else r))


if __name__ == '__main__':
    a = argparse.ArgumentParser(); a.add_argument('action', choices=('add', 'terms', 'preview', 'remove')); a.add_argument('--url')
    o = a.parse_args()
    if o.action == 'add': add(o.url or sys.exit('--url is required'))
    elif o.action == 'terms': terms()
    else: remove(o.action == 'remove')

#!/usr/bin/env python3
"""Sends the app codes from the company mailbox. Run on the server as root: python3 setup_email.py

1. Signs in to the mail server and sends a test email. If that fails, nothing is changed.
2. After you confirm that it arrived: saves the mailbox in a private file (root only), switches off the fixed test code,
   replaces the default signing keys of appsettings.json, and restarts the API.
3. Checks the API. If it does not start, the previous settings are put back.

No password is printed, and none is kept in the code. Undo: python3 setup_email.py undo
"""
import base64, getpass, json, os, re, secrets, smtplib, ssl, subprocess, sys, time, urllib.request
from email.message import EmailMessage
from email.utils import formatdate, make_msgid

SERVICE = 'gas-api.service'
HOST, PORT = os.environ.get('MAIL_HOST', 'smtp.hostinger.com'), int(os.environ.get('MAIL_PORT', '587'))
SENDER, NAME = 'noreply@binsidragas.com', 'Bin Sidra Gas'
HEALTH = os.environ.get('HEALTH_URL', 'https://api.binsidragas.com/health')
SECRETS = os.environ.get('SECRETS_FILE', '/etc/gas-api/secrets.env')
DROPIN = os.environ.get('DROPIN_FILE', f'/etc/systemd/system/{SERVICE}.d/secrets.conf')


def sign_in(s, password):
    """The same commands as the API's mail client, so a working test email means that the API can send too."""
    b64 = lambda v: base64.b64encode(v.encode()).decode()
    s.ehlo()
    code, text = s.docmd('AUTH', 'login ' + b64(SENDER))
    if code == 334: code, text = s.docmd(b64(password))
    if code != 235: raise smtplib.SMTPAuthenticationError(code, text)


def show(p): return subprocess.run(['systemctl', 'show', SERVICE, '-p', p, '--value'], text=True, capture_output=True).stdout.strip()


def running():
    """The environment of the running API."""
    pid = show('MainPID')
    if pid in ('', '0'): return {}
    try: raw = open(f'/proc/{pid}/environ', 'rb').read().decode(errors='replace')
    except OSError: return {}
    return dict(x.split('=', 1) for x in raw.split('\0') if '=' in x)


def setting(env, section, key):
    """The value the API uses now: environment, then appsettings.<environment>.json, then appsettings.json."""
    if f'{section}__{key}' in env: return env[f'{section}__{key}']
    name = env.get('ASPNETCORE_ENVIRONMENT') or env.get('DOTNET_ENVIRONMENT') or 'Production'
    for f in (f'appsettings.{name}.json', 'appsettings.json'):
        p = os.path.join(show('WorkingDirectory'), f)
        if not os.path.exists(p): continue
        text = re.sub(r'^\s*//.*$', '', open(p, encoding='utf-8-sig').read(), flags=re.M)
        v = (json.loads(text).get(section) or {}).get(key)
        if v is not None: return v
    return ''


def quote(v): return '"' + re.sub(r'(["\\`$])', r'\\\1', v) + '"'


def write(path, text, mode):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    tmp = path + '.new'
    if os.path.exists(tmp): os.remove(tmp)
    with os.fdopen(os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_EXCL, mode), 'w') as f: f.write(text)
    os.replace(tmp, path)


def restart():
    subprocess.run(['systemctl', 'daemon-reload'], check=True)
    subprocess.run(['systemctl', 'restart', SERVICE])
    for _ in range(int(os.environ.get("WAIT", "45"))):
        time.sleep(1)
        try:
            if urllib.request.urlopen(HEALTH, timeout=5).status == 200 and running(): return True
        except OSError: pass
    return False


def put_back(old):
    for path, text in old.items():
        if text is None:
            if os.path.exists(path): os.remove(path)
        else: write(path, text, 0o600 if path == SECRETS else 0o644)
    return restart()


def main():
    if os.geteuid() != 0: sys.exit('Run it as root.')
    if not os.path.isdir(show('WorkingDirectory')) or not running(): sys.exit(f'{SERVICE} is not running. Nothing was changed.')
    old = {p: open(p).read() if os.path.exists(p) else None for p in (SECRETS, DROPIN)}

    if sys.argv[1:] == ['undo']:
        if old[DROPIN] is None: sys.exit('These settings are not in use. Nothing was changed.')
        if input('This goes back to TEST MODE and the default keys. Type UNDO: ').strip() != 'UNDO': sys.exit('Cancelled. Nothing was changed.')
        os.remove(DROPIN)
        print('UNDO DONE' if restart() else 'The API did not answer. Look at: journalctl -u ' + SERVICE + ' -n 50')
        return

    print(f'Mailbox: {SENDER}   server: {HOST}:{PORT}')
    password = getpass.getpass('Mailbox password (hidden): ')
    to = input('Send the test email to (an address you can open now): ').strip()
    if not password or not re.fullmatch(r'[^@\s]+@[^@\s]+\.[^@\s]+', to): sys.exit('The password or the address is missing. Nothing was changed.')
    if not (password.isascii() and password.isprintable()): sys.exit('The password may have only English letters, numbers and symbols. Change it at the mail provider first. Nothing was changed.')
    m = EmailMessage()
    m['From'], m['To'], m['Subject'] = f'{NAME} <{SENDER}>', to, 'Bin Sidra Gas: test email | رسالة تجريبية'
    m['Date'], m['Message-ID'] = formatdate(), make_msgid(domain=SENDER.split('@')[1])
    m.set_content('The system can send emails from this mailbox.\n\nيستطيع النظام إرسال الرسائل من هذا البريد.\n')
    try:
        with smtplib.SMTP(HOST, PORT, timeout=20) as s:
            s.starttls(context=ssl.create_default_context()); sign_in(s, password); s.send_message(m)
    except smtplib.SMTPAuthenticationError as e: sys.exit(f'FAILED: the mail server refused the sign-in ({e.smtp_code}). Check the password. Nothing was changed.')
    except (OSError, smtplib.SMTPException) as e: sys.exit(f'FAILED: {type(e).__name__}: {e}\nNothing was changed.')
    print('Test email sent. Look in the inbox, and in the spam folder.')
    if input('Did it arrive? Type YES to save the settings and switch off test mode: ').strip().upper() != 'YES': sys.exit('Stopped. Nothing was changed.')

    env = running()
    new = {'Email__Host': HOST, 'Email__Port': str(PORT), 'Email__User': SENDER, 'Email__Password': password, 'Email__From': SENDER, 'Email__FromName': NAME, 'Mobile__FixedOtp': ''}
    replaced = []
    for section, key, label in (('Jwt', 'Key', 'portal'), ('Mobile', 'JwtKey', 'mobile app')):
        v = setting(env, section, key)
        if not v or 'CHANGE-ME' in v: v = secrets.token_urlsafe(64); replaced.append(label)
        elif f'{section}__{key}' not in env: continue   # a private key in appsettings.<environment>.json stays there
        new[f'{section}__{key}'] = v
    write(SECRETS, '# Written by setup_email.py. Private: do not copy it into the code.\n' + ''.join(f'{k}={quote(v)}\n' for k, v in new.items()), 0o600)
    write(DROPIN, f'[Service]\nEnvironmentFile={SECRETS}\n', 0o644)

    ok = restart()
    got = running()
    wrong = [k for k, v in new.items() if got.get(k) != v]
    if not ok or wrong:
        print('FAILED:', 'the API did not start' if not ok else 'these settings did not reach the API: ' + ', '.join(wrong))
        print('The previous settings are back and the API is running.' if put_back(old) else 'The API still does not answer. Look at: journalctl -u ' + SERVICE + ' -n 50')
        sys.exit(1)
    print('\nSaved in', SECRETS, '(only root can read it)')
    print('Test mode: OFF, codes now go by email')
    print('New signing keys:', ', '.join(replaced) if replaced else 'not needed')
    print('API is running\nEMAIL SETUP DONE')


if __name__ == '__main__':
    main()

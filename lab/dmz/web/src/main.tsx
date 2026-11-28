import React, { useEffect, useState } from 'react';
import { createRoot } from 'react-dom/client';
import './styles.css';

type Role = 'Operator' | 'Supervisor' | 'Viewer';
type Session = {
  phone: string;
  displayName: string;
  role: Role;
  privileges: string[];
};
type Alert = {
  id: string;
  severity: string;
  title: string;
  message: string;
  entityName: string;
  contactName: string;
  status: string;
  createdAt: string;
  sentAt?: string;
  deliveredAt?: string;
  hotlinkToken: string;
};
type Entity = { id: string; name: string; credentialPrefix: string };
type Contact = { id: string; displayName: string; phone: string; isSupervisor: boolean };

function withJson(init: RequestInit, token?: string): RequestInit {
  const headers = new Headers(init.headers ?? {});
  if (!headers.has('Content-Type')) headers.set('Content-Type', 'application/json');
  if (token) headers.set('Authorization', `Bearer ${token}`);
  return { ...init, headers };
}

async function readResponse<T>(res: Response): Promise<T> {
  if (!res.ok) throw new Error(`${res.status} ${await res.text()}`);
  if (res.status === 204) return undefined as T;
  return (await res.json()) as T;
}

async function api<T>(path: string, init: RequestInit = {}): Promise<T> {
  const res = await fetch(path, withJson({ ...init, credentials: 'include' }));
  return readResponse<T>(res);
}

async function mobileApi<T>(path: string, token: string, init: RequestInit = {}): Promise<T> {
  const res = await fetch(path, withJson(init, token));
  return readResponse<T>(res);
}

function formatDate(value?: string): string {
  if (!value) return '—';
  return new Date(value).toLocaleString();
}

function badge(value: string): React.ReactNode {
  const key = value.toLowerCase();
  return <span className={`badge badge-${key}`}>{value}</span>;
}

function App() {
  const [session, setSession] = useState<Session | null>(null);
  const [loading, setLoading] = useState(true);
  const [route, setRoute] = useState(window.location.pathname);

  useEffect(() => {
    const onPop = () => setRoute(window.location.pathname);
    window.addEventListener('popstate', onPop);
    api<Session>('/web/auth/session')
      .then(setSession)
      .catch(() => setSession(null))
      .finally(() => setLoading(false));
    return () => window.removeEventListener('popstate', onPop);
  }, []);

  const navigate = (path: string) => {
    window.history.pushState({}, '', path);
    setRoute(path);
  };

  if (route.startsWith('/m/')) {
    return <MobileFallback token={route.split('/')[2] ?? ''} />;
  }
  if (loading) return <div className="center muted">Loading NotifyOps…</div>;
  if (!session) return <Login onLogin={setSession} />;
  return (
    <Dashboard
      session={session}
      route={route}
      navigate={navigate}
      onLogout={() => {
        api('/web/auth/logout', { method: 'POST' }).catch(() => undefined);
        setSession(null);
        navigate('/web/');
      }}
    />
  );
}

function Login({ onLogin }: { onLogin: (session: Session) => void }) {
  const [phone, setPhone] = useState('+15551234567');
  const [code, setCode] = useState('');
  const [step, setStep] = useState<'phone' | 'otp'>('phone');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const request = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError('');
    try {
      await api('/web/auth/otp/request', { method: 'POST', body: JSON.stringify({ phone }) });
      setStep('otp');
    } catch (err) {
      setError(String(err));
    } finally {
      setBusy(false);
    }
  };

  const verify = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError('');
    try {
      const session = await api<Session>('/web/auth/otp/verify', {
        method: 'POST',
        body: JSON.stringify({ phone, code }),
      });
      onLogin(session);
    } catch (err) {
      setError(String(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="center-page">
      <div className="card auth-card">
        <div className="brand">NotifyOps <span>lab</span></div>
        <h1>Operator sign in</h1>
        <p className="muted">OTP is delivered to the internal lab SMS gateway.</p>
        {step === 'phone' ? (
          <form onSubmit={request}>
            <label>Phone number</label>
            <input value={phone} onChange={(e) => setPhone(e.target.value)} placeholder="+15551234567" />
            <button className="primary" disabled={busy}>Send OTP</button>
          </form>
        ) : (
          <form onSubmit={verify}>
            <label>OTP code</label>
            <input value={code} onChange={(e) => setCode(e.target.value)} placeholder="6 digits" inputMode="numeric" />
            <button className="primary" disabled={busy}>Verify &amp; sign in</button>
            <button type="button" className="link" onClick={() => setStep('phone')}>Use a different number</button>
          </form>
        )}
        {error && <p className="error">{error}</p>}
        <p className="hint">
          Demo phones: <code>+15551234567</code> (operator), <code>+15557654321</code> (supervisor),{' '}
          <code>+15559990000</code> (viewer). Read the lab inbox at{' '}
          <a href="http://localhost:8099" target="_blank" rel="noreferrer">localhost:8099</a>.
        </p>
      </div>
    </div>
  );
}

function Dashboard({
  session,
  route,
  navigate,
  onLogout,
}: {
  session: Session;
  route: string;
  navigate: (path: string) => void;
  onLogout: () => void;
}) {
  const [alerts, setAlerts] = useState<Alert[]>([]);
  const [entities, setEntities] = useState<Entity[]>([]);
  const [contacts, setContacts] = useState<Contact[]>([]);
  const [error, setError] = useState('');

  const refresh = async () => {
    const [a, e, c] = await Promise.all([
      api<Alert[]>('/web/v1/alerts'),
      api<Entity[]>('/web/v1/entities'),
      api<Contact[]>('/web/v1/contacts'),
    ]);
    setAlerts(a);
    setEntities(e);
    setContacts(c);
  };

  useEffect(() => {
    refresh().catch((err) => setError(String(err)));
  }, []);

  const nav = (path: string) => (event: React.MouseEvent) => {
    event.preventDefault();
    navigate(path);
  };

  const detailId = route.match(/^\/web\/alerts\/([^/]+)$/)?.[1];

  let content: React.ReactNode;
  if (detailId) {
    content = <AlertDetail id={detailId} alerts={alerts} navigate={navigate} />;
  } else if (route.startsWith('/web/alerts/new')) {
    content = (
      <NewAlert
        entities={entities}
        contacts={contacts}
        canSend={session.privileges.includes('alerts:send')}
        onCreated={async () => {
          await refresh();
          navigate('/web/alerts');
        }}
      />
    );
  } else if (route.startsWith('/web/alerts')) {
    content = <AlertList alerts={alerts} navigate={navigate} />;
  } else if (route.startsWith('/web/entities')) {
    content = <EntityList entities={entities} contacts={contacts} />;
  } else {
    content = <Overview alerts={alerts} navigate={navigate} />;
  }

  return (
    <div className="shell">
      <header className="topbar">
        <button className="brand button-brand" onClick={nav('/web/')}>NotifyOps <span>lab</span></button>
        <nav>
          <a href="/web/" onClick={nav('/web/')}>Overview</a>
          <a href="/web/alerts" onClick={nav('/web/alerts')}>Alerts</a>
          <a href="/web/entities" onClick={nav('/web/entities')}>Entities</a>
        </nav>
        <div className="user">
          <span className="muted">{session.displayName} · {badge(session.role)}</span>
          <button className="link" onClick={onLogout}>Sign out</button>
        </div>
      </header>
      {error && <div className="banner error">{error}</div>}
      <main className="main">{content}</main>
      <footer className="footer muted">
        Static SPA in DMZ · API in backend zone · SMS via internal gateway · SQL Server 2022
      </footer>
    </div>
  );
}

function Overview({ alerts, navigate }: { alerts: Alert[]; navigate: (path: string) => void }) {
  const open = alerts.filter((a) => a.status === 'Open').length;
  const sent = alerts.filter((a) => a.status === 'Sent').length;
  const delivered = alerts.filter((a) => a.status === 'Delivered').length;
  return (
    <>
      <div className="page-head">
        <div>
          <h1>Overview</h1>
          <p className="muted">Manual alert intake and supervisor notification.</p>
        </div>
        <a className="button primary" href="/web/alerts/new" onClick={(e) => { e.preventDefault(); navigate('/web/alerts/new'); }}>
          New alert
        </a>
      </div>
      <div className="grid stats">
        <Stat label="Open" value={open} tone="open" />
        <Stat label="Sent" value={sent} tone="sent" />
        <Stat label="Delivered" value={delivered} tone="delivered" />
        <Stat label="Total" value={alerts.length} tone="total" />
      </div>
      <div className="card">
        <h2>Recent alerts</h2>
        <AlertTable alerts={alerts.slice(0, 8)} navigate={navigate} />
      </div>
    </>
  );
}

function Stat({ label, value, tone }: { label: string; value: number; tone: string }) {
  return (
    <div className={`card stat stat-${tone}`}>
      <div className="stat-value">{value}</div>
      <div className="stat-label">{label}</div>
    </div>
  );
}

function AlertList({ alerts, navigate }: { alerts: Alert[]; navigate: (path: string) => void }) {
  return (
    <>
      <div className="page-head">
        <div>
          <h1>Alerts</h1>
          <p className="muted">Operator-created alerts and their delivery state.</p>
        </div>
        <a className="button primary" href="/web/alerts/new" onClick={(e) => { e.preventDefault(); navigate('/web/alerts/new'); }}>
          New alert
        </a>
      </div>
      <div className="card">
        <AlertTable alerts={alerts} navigate={navigate} />
      </div>
    </>
  );
}

function AlertTable({ alerts, navigate }: { alerts: Alert[]; navigate: (path: string) => void }) {
  if (alerts.length === 0) return <p className="muted">No alerts yet. Create one to exercise the flow.</p>;
  return (
    <table className="table">
      <thead>
        <tr>
          <th>Severity</th>
          <th>Title</th>
          <th>Entity</th>
          <th>Supervisor</th>
          <th>Status</th>
          <th>Created</th>
        </tr>
      </thead>
      <tbody>
        {alerts.map((alert) => (
          <tr
            key={alert.id}
            className="clickable"
            onClick={() => navigate(`/web/alerts/${alert.id}`)}
          >
            <td>{badge(alert.severity)}</td>
            <td className="strong">{alert.title}</td>
            <td>{alert.entityName}</td>
            <td>{alert.contactName}</td>
            <td>{badge(alert.status)}</td>
            <td className="muted">{formatDate(alert.createdAt)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

function NewAlert({
  entities,
  contacts,
  canSend,
  onCreated,
}: {
  entities: Entity[];
  contacts: Contact[];
  canSend: boolean;
  onCreated: () => Promise<void>;
}) {
  const [severity, setSeverity] = useState('Warning');
  const [title, setTitle] = useState('');
  const [message, setMessage] = useState('');
  const [entityId, setEntityId] = useState('');
  const [contactId, setContactId] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    if (!entityId && entities.length > 0) setEntityId(entities[0].id);
    if (!contactId && contacts.length > 0) setContactId(contacts[0].id);
  }, [entities, contacts, entityId, contactId]);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    if (!canSend) {
      setError('Your role does not have alerts:send.');
      return;
    }
    setBusy(true);
    setError('');
    try {
      await api('/web/v1/alerts', {
        method: 'POST',
        headers: { 'Idempotency-Key': crypto.randomUUID() },
        body: JSON.stringify({ severity, title, message, entityId, contactId }),
      });
      setTitle('');
      setMessage('');
      await onCreated();
    } catch (err) {
      setError(String(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="card form-card">
      <div className="page-head">
        <div>
          <h1>New alert</h1>
          <p className="muted">Creates the alert, notification, hotlink and outbox row in one transaction.</p>
        </div>
      </div>
      <form onSubmit={submit}>
        <div className="form-grid">
          <div>
            <label>Severity</label>
            <select value={severity} onChange={(e) => setSeverity(e.target.value)}>
              <option value="Info">Info</option>
              <option value="Warning">Warning</option>
              <option value="Critical">Critical</option>
            </select>
          </div>
          <div>
            <label>Entity</label>
            <select value={entityId} onChange={(e) => setEntityId(e.target.value)}>
              {entities.map((entity) => (
                <option key={entity.id} value={entity.id}>{entity.name}</option>
              ))}
            </select>
          </div>
          <div className="full">
            <label>Title</label>
            <input value={title} onChange={(e) => setTitle(e.target.value)} placeholder="Checkout latency above threshold" />
          </div>
          <div className="full">
            <label>Message</label>
            <textarea value={message} onChange={(e) => setMessage(e.target.value)} rows={4} placeholder="What should the supervisor know?" />
          </div>
          <div className="full">
            <label>Supervisor recipient</label>
            <select value={contactId} onChange={(e) => setContactId(e.target.value)}>
              {contacts.filter((c) => c.isSupervisor).map((contact) => (
                <option key={contact.id} value={contact.id}>{contact.displayName} · {contact.phone}</option>
              ))}
            </select>
          </div>
        </div>
        {error && <p className="error">{error}</p>}
        <div className="actions">
          <button className="primary" disabled={busy}>Send alert</button>
          <span className="muted">The dispatcher sends SMS shortly after creation.</span>
        </div>
      </form>
    </div>
  );
}

function AlertDetail({
  id,
  alerts,
  navigate,
}: {
  id: string;
  alerts: Alert[];
  navigate: (path: string) => void;
}) {
  const alert = alerts.find((a) => a.id === id);
  if (!alert) return <div className="card"><p className="muted">Alert not found in the loaded list.</p></div>;
  return (
    <div className="card detail">
      <button className="link" onClick={() => navigate('/web/alerts')}>← Back to alerts</button>
      <div className="page-head">
        <div>
          <div className="row-gap">{badge(alert.severity)} {badge(alert.status)}</div>
          <h1>{alert.title}</h1>
          <p className="muted">{alert.entityName} · created {formatDate(alert.createdAt)}</p>
        </div>
      </div>
      <p className="message">{alert.message}</p>
      <dl className="facts">
        <div><dt>Supervisor</dt><dd>{alert.contactName}</dd></div>
        <div><dt>Sent</dt><dd>{formatDate(alert.sentAt)}</dd></div>
        <div><dt>Delivered</dt><dd>{formatDate(alert.deliveredAt)}</dd></div>
        <div>
          <dt>Hotlink token</dt>
          <dd><code>{alert.hotlinkToken}</code></dd>
        </div>
      </dl>
      <p className="hint">
        The SMS contains <code>http://localhost/n/{alert.hotlinkToken}</code>, which redirects to the supervisor mobile view.
      </p>
    </div>
  );
}

function EntityList({ entities, contacts }: { entities: Entity[]; contacts: Contact[] }) {
  return (
    <>
      <div className="page-head">
        <div>
          <h1>Entities &amp; credentials</h1>
          <p className="muted">Every entity has a credential prefix; values are seeded in the lab database.</p>
        </div>
      </div>
      <div className="grid two">
        <div className="card">
          <h2>Entities</h2>
          <table className="table">
            <thead><tr><th>Name</th><th>Kind</th><th>Credential</th></tr></thead>
            <tbody>
              {entities.map((entity) => (
                <tr key={entity.id}>
                  <td className="strong">{entity.name}</td>
                  <td>{entity.credentialPrefix}</td>
                  <td><code>{entity.credentialPrefix}/••••••</code></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <div className="card">
          <h2>Supervisor contacts</h2>
          <table className="table">
            <thead><tr><th>Name</th><th>Phone</th><th>Role</th></tr></thead>
            <tbody>
              {contacts.map((contact) => (
                <tr key={contact.id}>
                  <td className="strong">{contact.displayName}</td>
                  <td><code>{contact.phone}</code></td>
                  <td>{contact.isSupervisor ? badge('Supervisor') : badge('Contact')}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
    </>
  );
}

function MobileFallback({ token }: { token: string }) {
  const [mobileToken, setMobileToken] = useState(() => localStorage.getItem('notifyops_mobile_token') ?? '');
  const [phone, setPhone] = useState('+15557654321');
  const [code, setCode] = useState('');
  const [step, setStep] = useState<'phone' | 'otp'>(mobileToken ? 'otp' : 'phone');
  const [data, setData] = useState<{ alert: Alert; notification: { status: string; sentAt?: string; deliveredAt?: string } } | null>(null);
  const [alerts, setAlerts] = useState<Alert[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    if (!mobileToken) return;
    Promise.all([
      mobileApi<{ alert: Alert; notification: { status: string; sentAt?: string; deliveredAt?: string } }>(
        `/mobile/v1/notifications/by-token/${encodeURIComponent(token)}`,
        mobileToken,
      ),
      mobileApi<Alert[]>('/mobile/v1/alerts', mobileToken),
    ])
      .then(([detail, list]) => {
        setData(detail);
        setAlerts(list);
      })
      .catch((err) => {
        setError(String(err));
        if (String(err).includes('401')) {
          localStorage.removeItem('notifyops_mobile_token');
          setMobileToken('');
          setStep('phone');
        }
      });
  }, [mobileToken, token]);

  const request = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError('');
    try {
      await mobileApi('/mobile/auth/otp/request', '', {
        method: 'POST',
        body: JSON.stringify({ phone }),
      });
      setStep('otp');
    } catch (err) {
      setError(String(err));
    } finally {
      setBusy(false);
    }
  };

  const verify = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError('');
    try {
      const response = await mobileApi<{ token: string; role: string }>('/mobile/auth/otp/verify', '', {
        method: 'POST',
        body: JSON.stringify({ phone, code }),
      });
      localStorage.setItem('notifyops_mobile_token', response.token);
      setMobileToken(response.token);
    } catch (err) {
      setError(String(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="phone-page">
      <div className="phone">
        <div className="phone-bar">NotifyOps supervisor</div>
        {!mobileToken ? (
          <div className="phone-body">
            <h2>Sign in</h2>
            <p className="muted">Mobile API + OTP. Use the supervisor phone.</p>
            {step === 'phone' ? (
              <form onSubmit={request}>
                <label>Phone</label>
                <input value={phone} onChange={(e) => setPhone(e.target.value)} />
                <button className="primary" disabled={busy}>Send OTP</button>
              </form>
            ) : (
              <form onSubmit={verify}>
                <label>OTP code</label>
                <input value={code} onChange={(e) => setCode(e.target.value)} inputMode="numeric" />
                <button className="primary" disabled={busy}>Verify</button>
              </form>
            )}
            {error && <p className="error">{error}</p>}
            <p className="hint">OTP arrives at <a href="http://localhost:8099" target="_blank" rel="noreferrer">localhost:8099</a>.</p>
          </div>
        ) : (
          <div className="phone-body">
            <div className="row-gap">
              <span className="pill">Deep link</span>
              <span className="muted">token: <code>{token.slice(0, 12)}…</code></span>
            </div>
            {error && <p className="error">{error}</p>}
            {data ? (
              <>
                <div className="row-gap">{badge(data.alert.severity)} {badge(data.alert.status)}</div>
                <h2>{data.alert.title}</h2>
                <p className="muted">{data.alert.entityName} · {formatDate(data.alert.createdAt)}</p>
                <p className="message">{data.alert.message}</p>
                <dl className="facts">
                  <div><dt>SMS status</dt><dd>{badge(data.notification.status)}</dd></div>
                  <div><dt>Delivered</dt><dd>{formatDate(data.notification.deliveredAt)}</dd></div>
                  <div><dt>Supervisor</dt><dd>{data.alert.contactName}</dd></div>
                </dl>
              </>
            ) : (
              <p className="muted">Resolving hotlink…</p>
            )}
            <h3>All alerts</h3>
            <ul className="mobile-list">
              {alerts.map((alert) => (
                <li key={alert.id}>
                  <span>{badge(alert.severity)}</span>
                  <span className="strong">{alert.title}</span>
                  <span className="muted">{badge(alert.status)}</span>
                </li>
              ))}
            </ul>
            <button
              className="link"
              onClick={() => {
                localStorage.removeItem('notifyops_mobile_token');
                setMobileToken('');
                setStep('phone');
              }}
            >
              Sign out
            </button>
          </div>
        )}
      </div>
    </div>
  );
}

createRoot(document.getElementById('root')!).render(<App />);

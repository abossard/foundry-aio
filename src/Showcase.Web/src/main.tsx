import { StrictMode, useEffect, useState } from 'react';
import { createRoot } from 'react-dom/client';
import type { FormEvent } from 'react';
import './styles.css';
import { ACCESS_KEY_STORAGE, ACCESS_NEEDED_EVENT, request } from './api';
import { groupCapabilities, reportIds } from './capabilities';
import type { Capability } from './capabilities';
import { Chat } from './Chat';
import { Evaluation, HostedTracing, IdentityRoutine } from './Reports';

const SELECTED_KEY = 'foundry.selected-capability';

function Workspace({ capability }: { capability?: Capability }) {
  if (!capability) {
    return <section className="conversation awaiting-selection"><div className="empty-state"><h2>Choose what to explore.</h2></div></section>;
  }
  if (capability.id === 'batch-evaluation') return <Evaluation capability={capability} />;
  if (capability.id === 'hosted-tracing') return <HostedTracing capability={capability} />;
  if (capability.id === 'identity-routine') return <IdentityRoutine capability={capability} />;
  return <Chat capability={capability} />;
}

function App() {
  const [capabilities, setCapabilities] = useState<Capability[]>([]);
  const [selected, setSelected] = useState(() => sessionStorage.getItem(SELECTED_KEY) ?? '');
  const [error, setError] = useState('');
  const [health, setHealth] = useState('Checking service');

  useEffect(() => {
    request<Capability[]>('/api/capabilities')
      .then(data => {
        setCapabilities(data);
        setSelected(current => data.some(item => item.id === current) ? current : data[0]?.id ?? '');
      })
      .catch(error => setError(error.message));
    request('/api/health')
      .then(() => setHealth('Service connected'))
      .catch(() => setHealth('Service not ready'));
  }, []);

  function select(id: string) {
    setSelected(id);
    sessionStorage.setItem(SELECTED_KEY, id);
  }

  const capability = capabilities.find(item => item.id === selected);
  return (
    <>
      <header className="site-header">
        <a className="brand" href="/"><span className="brand-mark" aria-hidden="true">f.</span><span>foundry<span className="brand-divider">/</span><span className="brand-subtitle">showcase</span></span></a>
      </header>
      <main>
        <section className="intro">
          <div><p className="eyebrow"><span className="accent">●</span> AZURE AI FOUNDRY / CAPABILITY SHOWCASE</p><h1>Explore what<br /><span>agents can do.</span></h1></div>
          <div className="intro-aside"><p>Chat with agents, try tools and session files, or inspect read-only reports.</p></div>
        </section>
        <div className="workspace">
          <aside className="capability-panel" aria-labelledby="capabilities-title">
            <div className="panel-heading"><h2 id="capabilities-title">Explore capabilities</h2><span className="count">{capabilities.length}</span></div>
            {error && <div className="error-box" role="alert">{error}</div>}
            <div className="capability-list">
              {groupCapabilities(capabilities).map(group => (
                <section key={group.title} className="capability-group">
                  <h3>{group.title}</h3>
                  {group.capabilities.map(item => (
                    <button key={item.id} className={`capability-card ${selected === item.id ? 'selected' : ''}`} aria-pressed={selected === item.id} onClick={() => select(item.id)}>
                      <div className="card-topline">
                        <span className="card-kind">{reportIds.includes(item.id) ? 'Read-only report' : 'Conversation'}</span>
                        <span className="card-badges">{item.preview && <span className="preview-badge">Preview</span>}<span className={`readiness-dot ${item.status === 'ready' ? 'ready' : ''}`} />{item.status}</span>
                      </div>
                      <div className="card-title">{item.name}</div>
                      <p>{item.description}</p>
                    </button>
                  ))}
                </section>
              ))}
            </div>
          </aside>
          <Workspace key={capability?.id} capability={capability} />
        </div>
        <section className="privacy-note"><span className="eyebrow">SESSION ACCESS</span><p>A shared access key is required. Conversations are tied to this browser session. Backend data follows each service’s default retention. Avoid sharing sensitive information.</p></section>
      </main>
      <footer className="site-footer"><span>Built for curiosity.</span><span className={`health ${health === 'Service connected' ? 'connected' : ''}`} role="status"><i aria-hidden="true" />{health}</span></footer>
    </>
  );
}

function readAccessLink() {
  const key = new URLSearchParams(location.hash.slice(1)).get('access_key');
  if (key === null) return;
  sessionStorage.setItem(ACCESS_KEY_STORAGE, key);
  history.replaceState(null, '', location.pathname + location.search);
}

function AccessGate() {
  const [unlocked, setUnlocked] = useState(() => { readAccessLink(); return sessionStorage.getItem(ACCESS_KEY_STORAGE) !== null; });
  const [rejected, setRejected] = useState(false);
  const [entry, setEntry] = useState('');

  useEffect(() => {
    const lock = () => { setUnlocked(false); setRejected(true); };
    const link = () => { readAccessLink(); setUnlocked(sessionStorage.getItem(ACCESS_KEY_STORAGE) !== null); };
    window.addEventListener(ACCESS_NEEDED_EVENT, lock);
    window.addEventListener('hashchange', link);
    return () => {
      window.removeEventListener(ACCESS_NEEDED_EVENT, lock);
      window.removeEventListener('hashchange', link);
    };
  }, []);

  function unlock(event: FormEvent) {
    event.preventDefault();
    sessionStorage.setItem(ACCESS_KEY_STORAGE, entry.trim());
    setEntry('');
    setUnlocked(true);
  }

  if (unlocked) return <App />;
  return (
    <main className="unlock-page">
      <section className="conversation" aria-labelledby="unlock-title">
        <div className="eyebrow">FOUNDRY SHOWCASE</div>
        <h1 id="unlock-title">Access required.</h1>
        <p className="conversation-description">Open your access link or enter the shared access key.</p>
        <form className="unlock-form" onSubmit={unlock}>
          <label htmlFor="access-key">Access key</label>
          <input id="access-key" type="password" autoComplete="off" spellCheck={false} value={entry} onChange={event => setEntry(event.target.value)} />
          {rejected && <p className="error-box" role="alert">The access key was rejected.</p>}
          <button className="send-button" type="submit" disabled={!entry.trim()}>Unlock showcase</button>
        </form>
      </section>
    </main>
  );
}

createRoot(document.getElementById('root')!).render(<StrictMode><AccessGate /></StrictMode>);

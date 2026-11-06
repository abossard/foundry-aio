import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { request } from './api';
import type { Conversation, Message } from './api';
import type { Capability } from './capabilities';

type HostedNote = { exists: boolean; content?: string | null };

export function Chat({ capability }: { capability: Capability }) {
  const [messages, setMessages] = useState<Message[]>([]);
  const [draft, setDraft] = useState('');
  const [loading, setLoading] = useState(true);
  const [sending, setSending] = useState(false);
  const [error, setError] = useState('');
  const bottom = useRef<HTMLDivElement>(null);
  const path = `/api/conversations/${encodeURIComponent(capability.id)}`;

  useEffect(() => {
    request<Conversation>(path)
      .then(data => setMessages(data.messages))
      .catch(error => setError(error.message))
      .finally(() => setLoading(false));
  }, [path]);

  useEffect(() => bottom.current?.scrollIntoView({ block: 'nearest' }), [messages, sending]);

  async function send(event: FormEvent) {
    event.preventDefault();
    const message = draft.trim();
    if (!message) return;
    setSending(true);
    setError('');
    try {
      const data = await request<Conversation>(`${path}/messages`, { message });
      setMessages(data.messages);
      setDraft('');
    } catch (error) {
      setError((error as Error).message);
    } finally {
      setSending(false);
    }
  }

  return (
    <section className="conversation" aria-labelledby="chat-title">
      <header className="conversation-header">
        <div>
          <div className="eyebrow">YOUR WORKSPACE</div>
          <h2 id="chat-title">{capability.name}</h2>
        </div>
        <span className={`status ${capability.status === 'ready' ? 'ready' : ''}`}><i aria-hidden="true" />{capability.status}</span>
      </header>
      <p className="conversation-description">{capability.description}</p>
      {capability.error && <div className="capability-notice" role="note">{capability.error}</div>}
      <div className="messages" role="log" aria-live="polite">
        {loading ? (
          <div className="empty-state"><span className="loader" aria-hidden="true" /><p>Opening your conversation…</p></div>
        ) : messages.length === 0 ? (
          <div className="empty-state">
            <h3>Make room for a new idea.</h3>
            <p>Ask a question to explore this capability.</p>
          </div>
        ) : messages.map((message, index) => (
          <article className={`message ${message.role === 'user' ? 'from-user' : ''}`} key={index}>
            <div className="message-label">{message.role === 'user' ? 'You' : message.role === 'assistant' ? 'Foundry' : message.role}</div>
            <div className="message-content">{message.content}</div>
          </article>
        ))}
        {sending && <div className="thinking" role="status"><span className="loader" aria-hidden="true" />Working on your message…</div>}
        <div ref={bottom} />
      </div>
      {error && <div className="error-box" role="alert">{error}</div>}
      <form className="composer" onSubmit={send}>
        <label className="sr-only" htmlFor="chat-message">Message {capability.name}</label>
        <textarea id="chat-message" rows={2} placeholder="What would you like to explore?" value={draft}
          onChange={event => setDraft(event.target.value)} disabled={loading || sending} />
        <div className="composer-footer">
          <span>Only this browser session</span>
          <button className="send-button" type="submit" disabled={!draft.trim() || loading || sending}>
            {sending ? 'Sending…' : 'Send message'}<span aria-hidden="true">↗</span>
          </button>
        </div>
      </form>
      {capability.id === 'hosted-session' && <Note path={`${path}/note`} />}
      <p className="ai-note">AI can make mistakes. Check important information before using it.</p>
    </section>
  );
}

function Note({ path }: { path: string }) {
  const [note, setNote] = useState<HostedNote | null>(null);
  const [error, setError] = useState('');

  function read() {
    setError('');
    request<HostedNote>(path).then(setNote).catch(error => setError(error.message));
  }

  return (
    <div className="note">
      <button className="text-button" onClick={read}>Read session note</button>
      {error && <div className="error-box" role="alert">{error}</div>}
      {note && <pre className="message-content">{note.exists ? note.content : 'No note has been written yet.'}</pre>}
    </div>
  );
}

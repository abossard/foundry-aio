export type Message = { role: string; content: string };
export type Conversation = { messages: Message[] };

export const ACCESS_KEY_STORAGE = 'foundry.access-key';
export const ACCESS_NEEDED_EVENT = 'foundry-access-needed';

export function visitorSession(): string {
  let session = sessionStorage.getItem('foundry.visitor-session');
  if (!session) {
    session = crypto.randomUUID();
    sessionStorage.setItem('foundry.visitor-session', session);
  }
  return session;
}

export async function request<T>(path: string, body?: { message: string }): Promise<T> {
  const response = await fetch(path, {
    method: body ? 'POST' : 'GET',
    headers: {
      'X-Visitor-Session': visitorSession(),
      'X-Showcase-Access-Key': sessionStorage.getItem(ACCESS_KEY_STORAGE) ?? '',
      ...(body ? { 'Content-Type': 'application/json' } : {}),
    },
    body: body && JSON.stringify(body),
  });
  if (response.status === 401) {
    sessionStorage.removeItem(ACCESS_KEY_STORAGE);
    window.dispatchEvent(new Event(ACCESS_NEEDED_EVENT));
    throw new Error('Access is required.');
  }
  if (!response.ok) {
    const problem = await response.json().catch(() => null);
    throw new Error([problem?.title, problem?.detail].filter(Boolean).join(' ') || `Request failed (${response.status}).`);
  }
  return response.json();
}

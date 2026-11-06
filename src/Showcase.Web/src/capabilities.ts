export type Capability = {
  id: string;
  name: string;
  description: string;
  preview: boolean;
  status: string;
  error: string | null;
};

const goals = [
  { title: 'Talk to agents', ids: ['prompt-agent', 'hosted-agent'] },
  { title: 'Use tools and data', ids: ['search-rag', 'mcp-tool', 'a2a-tool'] },
  { title: 'Explore session files', ids: ['hosted-session'] },
  { title: 'Inspect results', ids: ['batch-evaluation', 'identity-routine', 'hosted-tracing'] },
];

export const reportIds = ['batch-evaluation', 'hosted-tracing', 'identity-routine'];

export function groupCapabilities(capabilities: Capability[]) {
  return goals
    .map(goal => ({ title: goal.title, capabilities: capabilities.filter(item => goal.ids.includes(item.id)) }))
    .filter(group => group.capabilities.length > 0);
}

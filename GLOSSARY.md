# Foundry showcase

A showcase of Azure AI Foundry capabilities and agent workflows.

## Language

**Visitor**:
An anonymous browser user of the showcase.

**Visitor session**:
An anonymous browser session's association with its conversations and agent sessions, not a verified identity.

**Visitor goal**:
An intended outcome for exploring related capabilities.

**Capability**:
A feature presented for exploration in the showcase.

**Report**:
A read-only presentation of an existing capability result.

**Conversation**:
The history of messages and tool calls exchanged with an agent.

**Prompt agent**:
An agent whose instructions and configuration are managed by Foundry.

**Hosted agent**:
An agent whose custom code runs in Foundry's hosted environment.

**Hosted-agent session**:
The execution context and associated file state of a hosted agent.

**Project connection**:
A Foundry project's configured link to an external service or MCP endpoint.
_Avoid_: Connector

## Relationships

- A **Visitor** can have multiple **Visitor sessions**.
- A **Visitor session** tracks a visitor's conversations and hosted sessions without holding their managed history or files.
- A **Visitor goal** groups **Capabilities**.
- A **Capability** can be explored through a **Conversation** or a **Report**.
- A **Hosted-agent session** belongs to a **Hosted agent**.
- A **Conversation** records interaction history separately from a **Hosted-agent session**'s execution state.

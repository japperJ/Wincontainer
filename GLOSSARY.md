# Wincontainer

The language Wincontainer uses for agent guidance and the boundary between local
repository workflows and workflows distributed to external agents.

## Language

**Operational Skill**:
An Agent Skill that teaches an agent how to deploy, diagnose, or operate Wincontainer.
Only **Operational Skills** are eligible for the **MCP Skill Catalog**.
_Avoid_: developer skill, editor skill

**Repository Skill**:
A skill used by contributors while changing Wincontainer itself. A **Repository
Skill** is not distributed to Wincontainer users unless it is deliberately also an
**Operational Skill**.
_Avoid_: app skill, built-in skill

**MCP Skill Catalog**:
The allowlisted set of **Operational Skills** published by a running Wincontainer
server to compatible external agents.
_Avoid_: tool list, prompt list

**MCP-Served Skill**:
An **Operational Skill** that a compatible external agent discovers from the
**MCP Skill Catalog**, approves through its host, and loads from Wincontainer.
_Avoid_: remote prompt, MCP tool

**In-App Assistant**:
Wincontainer's tool-calling agent for conversational container management inside
the application. It does not activate **MCP-Served Skills** or **Repository Skills**.
_Avoid_: MCP client, skill host

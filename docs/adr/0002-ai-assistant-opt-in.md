# Make the In-App Assistant opt-in and hide it outside Settings

Wincontainer ships the **In-App Assistant** off by default. A persisted `AiEnabled`
setting, exposed as **Enable AI assistant** in Settings → AI Assistant, controls it;
while off, the assistant has no UI surface outside that settings card, and the
pane-footer AI button and side panel do not exist. Enabling it restores the button
but does not open the panel. On upgrade, the migration runs only when the setting is
absent, and keeps the assistant on only for users with evidence of prior use (a
configured provider, non-empty chat history, or an open panel); an explicit off
choice is never overridden.

The **MCP server** remains an independent integration surface with its own switch,
because it serves external agents rather than the in-app chat. The assistant is
deliberately not discoverable during onboarding or anywhere else in the app: a
meaningful group of users do not want AI in the app at all, and hiding it is cheaper
for them than ignoring a button they never use. The cost is discoverability,
accepted because container management does not depend on the assistant. The first
time a user opens the enabled assistant without a configured provider, the existing
provider setup dialog opens; enabling the setting alone never interrupts the user.

## Considered options

- On by default with an opt-out: rejected because it still shows AI to every user who
  does not want it, which is the complaint in #154.
- Couple the switch to MCP: rejected because external-agent access is a separate
  integration surface; a user may want one without the other.
- Delete chat history and credentials when disabled: rejected because "off" is a
  visibility choice, not a data-destruction command; deletion stays explicit.
- Hard-reset every existing install to off: rejected because it silently removes a
  working feature from active users.

## Consequences

- The assistant is discoverable only through Settings; onboarding and the rest of
  the app stay silent.
- Existing users with no evidence of use start off.
- README and demo documentation must describe enabling the assistant in Settings
  before use, and the provider setup dialog on first open becomes reachable again.
- The MCP on/off switch remains independent and unchanged.

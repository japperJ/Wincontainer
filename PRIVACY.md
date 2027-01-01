# WinContainers Privacy Policy

**Effective date:** January 1, 2027

**Last updated:** January 1, 2027

WinContainers is a Windows desktop application published by Jan Petersen
(GitHub: [@japperJ](https://github.com/japperJ)) for managing Windows Subsystem
for Linux Containers (WSLC). It is an open-source local desktop utility, not a
hosted service, and it does not require a WinContainers account.

This policy explains what information WinContainers stores, how it is used,
when it can leave your device, and the choices you have. It applies to the
WinContainers application, installer, and optional in-app features.

## Summary

- WinContainers does **not** include telemetry, analytics, advertising, or
  tracking SDKs.
- Jan Petersen does not operate a server that collects or receives your
  application data. There is no WinContainers account, cloud sync, or
  developer-operated backend.
- Your settings, protected configuration, chats, and other app data are stored
  locally on your Windows device.
- Information leaves your device only through the network connections needed
  for the features you use, such as GitHub update checks, template catalog
  downloads, container image registries, your optional AI provider, custom
  template sources you configure, or API/MCP clients you connect.
- The optional AI assistant is off by default. With a local Ollama endpoint,
  prompts stay on your device. With an OpenAI-compatible endpoint, conversation
  content is sent to the endpoint you configure.
- The developer does not sell, rent, or share personal information.

## Information stored on your device

WinContainers stores the following data locally under your Windows user
profile. Some values are protected with Windows Data Protection API (DPAPI)
scoped to the current Windows user; other values are stored as ordinary local
files readable by your Windows user account.

| Data | Location | Purpose and details |
| --- | --- | --- |
| Application settings | `%LOCALAPPDATA%\WinContainers\settings.json` | API and MCP port, logging and confirmation toggles, remote-access settings, API bearer token, update channel, storage warnings, UI preferences, AI assistant provider/endpoint/model/API key, and custom Template Catalog source URLs or folder paths. The API bearer token and AI API key are DPAPI-protected; other settings are stored as plain JSON. |
| Container configuration | `%LOCALAPPDATA%\WinContainers\container-configs` | Image, ports, volumes, environment variables, network, entrypoint, command, and LAN-access state used to preserve and recreate containers. Environment values are DPAPI-protected; non-secret fields are stored as local JSON. |
| Compose Projects and Template installs | Local app storage and the WSLC runtime data store | Saved Compose Project definitions, desired configuration, applied snapshots, template run configuration, and non-secret template provenance. Secrets and configs staged for Compose are written locally in protected or read-only form. |
| Generated Compose files | `%USERPROFILE%\Documents\WinContainers\compose` | Files you explicitly ask the AI assistant to save with its `save_compose_file` tool. |
| AI chat history | `%LOCALAPPDATA%\WinContainers\chats` | Conversation messages, assistant replies, tool calls, and tool results, stored as per-session JSON files until you delete them. |
| Terminal history | `%LOCALAPPDATA%\WinContainers\terminal-history.json` | Commands entered in the in-app terminal, including favorites. |
| Template catalog cache | `%LOCALAPPDATA%\WinContainers\templates.yaml` and `templates.metadata.yaml` | Locally cached copies of the catalog and metadata downloaded from GitHub or your configured sources. |
| Diagnostics and error logs | Memory, and temporary files under `%TEMP%` | The Output pane keeps a bounded in-memory history that is not sent anywhere. Error logs such as `WinContainers-nav-error.log` and `WinContainers-Setup-error.log` may be written locally in `%TEMP%`. They are not uploaded automatically. |
| Container runtime data | WSLC / WSL storage | Containers, images, volumes, networks, logs, and volume contents you create through WinContainers are managed by Microsoft's WSLC/WSL runtime. WinContainers reads and controls them through `wslc.exe`; they remain in the WSLC runtime until you remove them there. |

The AI assistant may use current container and image information to answer
requests: container names, status, image names, ports, and image tags (up to 40
containers and 40 images in the system prompt). Tool calls can return container,
image, volume, or network details, logs, inspect output, command output, or
Compose content as needed to complete your request. This information is stored
in chat history if the conversation is saved locally.

## How information is used

WinContainers uses local data only to:

- provide container, image, volume, network, Compose Project, template, log,
  terminal, API, MCP, and optional AI features;
- remember your settings, project configuration, and preferences;
- protect secrets with Windows DPAPI and redact protected values from reviews,
  outcomes, logs, and API/MCP/AI responses;
- check for and install app or WSLC updates when you request or enable them;
- display readiness checks and container access information you request.

The developer does not use your data for advertising, profiling, or analytics,
and does not sell or rent it.

## When information is sent over the network

WinContainers is a network-capable desktop tool. The following connections may
occur when you use the related features. Standard HTTP request information,
such as your IP address and user agent, is necessarily visible to the server
you contact.

- **App updates:** The app checks GitHub Releases (`github.com` and its release
  asset hosts) for the Stable or Beta update channel you select. You can choose
  when to download and install an update. Update checks go to
  [japperJ/Wincontainer on GitHub](https://github.com/japperJ/Wincontainer/releases).
- **WSLC/WSL prerequisites and updates:** Onboarding and update checks request
  release information from GitHub's API for Microsoft's WSL repository
  (`api.github.com/repos/microsoft/WSL/releases`) and may download the official
  WSLC installer from the linked release asset. The downloaded installer is
  handled by Microsoft's installer.
- **Template Catalog:** The app downloads the first-party catalog files from
  GitHub (`raw.githubusercontent.com`, repository
  `japperj/wincontainer-templates`). If you add custom HTTP(S) template sources,
  the app requests those URLs. Local folder sources are read locally.
- **Container images, registries, and Docker Hub search:** Image pulls, builds,
  pushes, and authentication are performed by the WSLC runtime against the
  container registries you use. When you use the Docker Hub image search in the
  app, your search text is sent to `hub.docker.com`.
- **Optional AI assistant (off by default):**
  - **OpenAI-compatible provider:** If you enable the assistant and configure an
    OpenAI-compatible endpoint (by default `https://api.openai.com/v1`, or
    another provider/gateway you choose), the app sends your messages,
    conversation history, the container/image snapshot described above, tool
    calls, and tool results to that endpoint. Your API key is sent to that
    endpoint for authentication. The endpoint may process, log, or retain data
    under its own privacy policy and terms. Configure only an endpoint you
    trust.
  - **Local Ollama:** The app uses Ollama at `http://localhost:11434/v1` and
    probes `http://localhost:11434/api/tags`. Prompts are processed on your
    machine and are not sent to the developer. If you use the one-click Ollama
    setup, the WSLC runtime pulls the `ollama/ollama` image and the
    `qwen2.5:3b` model from the container registry, which requires network
    access. With a local Ollama model and local containers, AI conversation
    content does not leave your machine.
- **Local API and MCP server:** By default the in-process REST API and MCP
  server listen only on loopback (`127.0.0.1`). Local tools you connect can read
  or change container data through the API/MCP, depending on your settings.
  Remote API/MCP access is not enabled by default; if you explicitly configure a
  non-loopback listener, a bearer token, and an HTTPS certificate, remote
  clients can connect to the service and send or read data. You control those
  clients and their use of the service.
- **Readiness checks and container access:** Readiness checks and container
  access links may make TCP or HTTP requests to the container's own published
  address and port (locally or on your network) to verify that it is running.
- **Issue reports and security reports:** If you open a GitHub issue, pull
  request, or security advisory, the content you submit is hosted by GitHub and
  is public unless you use GitHub's private vulnerability reporting. Do not
  include secrets, tokens, personal data, or container logs containing sensitive
  information.

WinContainers does not send your locally stored settings, chat history,
credentials, or container data to Jan Petersen. Any data sent to the endpoints
listed above is handled under the applicable third party's privacy policy.

## Security

WinContainers is designed to run without administrator privileges. It uses
Windows DPAPI (`DataProtectionScope.CurrentUser`) to protect API bearer tokens,
AI API keys, container environment values, and protected configuration. The
local API and MCP server are loopback-only by default; remote access requires
an explicitly configured token and HTTPS certificate. The app redacts
protected values from logs, reviews, outcomes, and API/MCP/AI responses, and
does not log Build Arguments.

No method of storage or transmission is completely secure. Anyone who can sign
in as your Windows user or access your user profile may be able to read local
app data. One documented limitation: because `wslc.exe` has no `--env-file`
option, template secrets passed as command-line arguments can be briefly visible
to local process listings while a container is created; rotate a secret if that
local boundary matters to you. Third-party services and AI providers have their
own security and privacy practices.

## Retention and deletion

WinContainers keeps local data until you delete it or uninstall the app.

- Delete individual AI chat sessions in the app, or remove the
  `%LOCALAPPDATA%\WinContainers\chats` folder to delete all local chat history.
- Uninstalling WinContainers removes the app installation and the
  `%LOCALAPPDATA%\WinContainers` folder, including settings, container
  configuration records, chat history, terminal history, and cached catalog
  files.
- Generated Compose files under `%USERPROFILE%\Documents\WinContainers\compose`
  are not removed by uninstalling. Delete them manually if you no longer want
  them.
- Containers, images, volumes, networks, and their data remain in the WSLC/WSL
  runtime until you remove them in WinContainers, WSLC, or WSL. Uninstalling the
  app does not delete them.
- Temporary diagnostic logs in `%TEMP%` remain until deleted or cleaned up by
  Windows.
- Data sent to a third-party AI provider, registry, template source, or MCP/API
  client is subject to that service's retention and deletion practices.

Because Jan Petersen does not operate a server or maintain user accounts,
there is no developer-held account data to delete. You can contact the project
through GitHub Issues if you have a privacy question.

## Third-party services

The following categories of third parties may receive information as described
above and are governed by their own privacy policies:

- GitHub (application updates, WSLC release metadata, Template Catalog, issue
  and security reporting);
- Microsoft (WSL and WSLC runtime, installers, and Windows services);
- Docker Hub and container registries you choose to use;
- Any OpenAI-compatible AI endpoint or gateway you configure;
- Any custom template source, MCP client, API client, or network peer you
  connect.

This policy does not apply to those third-party services.

## Changes to this policy

This policy is maintained in the public repository at
[japperJ/Wincontainer/PRIVACY.md](https://github.com/japperJ/Wincontainer/blob/master/PRIVACY.md).
Changes are published there with an updated "Last updated" date and remain
visible in the repository history. If a change is material, the project will
describe it in release notes or the repository history. Continued use of
WinContainers after an updated policy is posted means the updated policy
applies to your use.

## Contact

Questions or concerns about this policy can be raised through the project's
GitHub Issues page:
<https://github.com/japperJ/Wincontainer/issues>.

For suspected security vulnerabilities, please use private vulnerability
reporting instead of a public issue:
<https://github.com/japperJ/Wincontainer/security/advisories/new>.

Please do not include API keys, tokens, passwords, personal data, or sensitive
container logs in public issues.

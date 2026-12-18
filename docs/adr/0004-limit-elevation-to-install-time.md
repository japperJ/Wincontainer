# Limit administrator elevation to install time

Wincontainers requests local administrator elevation only during installation
or onboarding, where one UAC-approved step installs the WSL and WSLC
prerequisites. The installed application runs with the standard user's
`asInvoker` token; normal operation never requires or prompts for elevation.

Running the application as an administrator was rejected: WSLC is designed to
run without administrator rights, and the app only landed in the elevated
`wslc-cli-admin-<user>` session because it was launched elevated. The runtime
therefore removes the administrator-only "Run as administrator" banner and
detection, and the install preview stops warning that host ports below 1024 may
require elevation.

WSLC updates that need administrator rights remain user-initiated. The update
surface in Settings explains that approval may be requested and raises UAC only
after explicit consent, never implicitly or from a background check. The
elevated-helper pattern from onboarding stays scoped to MSI prerequisites, and
the ProgramData staging contract stays setup-time only.

Existing containers are not migrated out of the administrator session store.
WSLC derives its session from the elevation level of the calling process, so
containers created by an elevated session live in an independent
`wslc-cli-admin-<user>` store that a non-elevated process cannot open
(`ERROR_ELEVATION_REQUIRED`); the non-elevated app uses `wslc-cli-<user>`.

## Considered options

- Continue running the application elevated: rejected because administrator
  rights are not needed for WSLC operation and would place the UI and its API
  surface on an elevated token.
- Migrate existing containers from the administrator session store: rejected
  because session stores are independent and migrating them adds a destructive,
  privileged operation for containers created only by the previous elevated
  launch.
- Let automatic WSLC updates request elevation: rejected because a background or
  implicit action must not raise a UAC prompt; updates stay user-initiated and
  consent-gated.
- Keep the sub-1024 host-port warning: rejected because the warning implies
  runtime elevation that this model removes.

## Consequences

- Onboarding keeps the one elevated prerequisite step; every other code path
  runs as the calling standard user.
- The application uses the non-elevated `wslc-cli-<user>` session by default;
  containers from the previous elevated session are not migrated.
- The "Run as administrator" banner, admin detection, and sub-1024 port warning
  are removed, and README, skill documentation, catalog text, and comments are
  updated to describe install-time-only elevation.

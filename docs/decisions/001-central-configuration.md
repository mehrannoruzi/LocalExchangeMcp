# 001 — Shared runtime configuration

The server, stdio host and smoke tool need the same non-secret settings and must work when launched from another directory. The user requested the exact filename `appSettings.json`.

Keep one file at the repository root. Each executable that consumes it links the file into build and publish output and loads it from its assembly directory. Environment variables and command-line overrides take precedence. Passwords are never command-line options. Only sections used by the current process are validated at startup.

Deployments can supply environment overrides independently. Linux images and published output must preserve the filename casing.

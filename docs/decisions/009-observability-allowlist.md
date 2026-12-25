# 009. Observability allowlist

Status: Accepted

Tool and audit events use fixed fields for the tool name, internal user ID,
outcome, correlation ID and duration. The application excludes HTTP and SDK
payload logs from the Serilog pipeline. Sentry gets a newly constructed
sanitized event. Dependencies and the dedicated metrics listener are checked
locally. External endpoints are opt-in and configured through deployment secrets.

The active-user gauge counts distinct authenticated mailbox IDs with a tool
invocation in progress on the current process. It exports the count without
mailbox labels. Multiple simultaneous calls by one user count once.

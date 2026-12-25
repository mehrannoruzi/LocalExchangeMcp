# 006 — Bind OAuth requests to the MCP resource and browser consent

OpenIddict 7.9 requires registering the resource and granting the client access to it. Register only the configured MCP URL and validate it as the access-token audience.

Use HTTPS redirect URI exact matches and literal loopback hosts for native clients. Validate S256 at the protocol and endpoint levels. Bind the short-lived consent ticket to the validated authorization request and credential revision. Persist the credential ciphertext using the SQL key ring protected by a deployment certificate. Ephemeral keys require an explicit Development setting.

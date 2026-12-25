# 005 — Share MCP handlers between HTTP and stdio

The public contract has explicit defaults and annotations. SDK 2.4.0 uses `SessionMode = HttpServerSessionMode.Stateless` and supports registering list and call handlers with explicit protocol objects.

Register the same handlers for both transports. Keep documented property names, default values and argument checks together. Test the transmitted tool list using an independent list of documented parameters.

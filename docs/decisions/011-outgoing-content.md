# 011. Render outgoing Markdown and scope optional signatures

Status: Accepted

Markdig renders Markdown with raw HTML disabled. The existing HTML sanitizer
cleans both rendered content and optional signature fragments. Images are
excluded to avoid remote tracking. A deployment can supply a signature under
the authenticated internal mailbox UUID. The template configuration contains
an empty signature map. A signature is applied only to newly created drafts
when requested by the MCP contract.

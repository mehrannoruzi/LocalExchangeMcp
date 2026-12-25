# 003 — Bind EWS connections to a credential revision

NTLM and Negotiate authenticate the connection. A handler that outlives a password change can otherwise retain the old identity.

Use a bounded LRU of clients keyed by the internal user ID and credential revision. Retire an expired, evicted or unauthorized client immediately for new requests. Dispose it after its active requests release their leases. Keep one HTTPS endpoint per process. Use normal TLS validation and disable redirects, cookies and proxy discovery on the EWS handler. Basic authentication requires an explicit configuration choice.

The resilience pipeline wraps SOAP parsing so it can honor Exchange’s BackOffMilliseconds on HTTP 200 or 500. Only the read entry point uses retries. Responses have a byte limit, and the XML reader rejects DTDs and disables external resolution. Exchange free-text diagnostic fields are never copied into exceptions.

Build the smoke image from portable publish output so its Docker context contains only the smoke binaries and non-secret configuration. The runtime image provides the Linux NTLM dependencies.

The mock tests exercise isolation, throttling and error mapping. Linux NTLM and the actual Exchange schema still require an approved smoke test. [EWS throttling](https://learn.microsoft.com/en-us/exchange/client-developer/exchange-web-services/ews-throttling-in-exchange) · [HTTP resilience](https://learn.microsoft.com/en-us/dotnet/core/resilience/http-resilience)

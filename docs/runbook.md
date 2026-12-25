# localexchange-mail operations runbook

## Prepare a release

1. Review test, application coverage, dependency scan, and container build results.
2. Publish an approved image in the organization registry. In the site overlays for both Kustomize roots, replace `localexchange-mail:release` with the same immutable image digest.
3. Provision SQL Server and Redis, ingress, a trusted TLS certificate for `mcp-mail.example.test`, metrics collection, and backups. Scope Redis access and require encrypted connections to external dependencies.
4. Provide `localexchange-mailmcp-site` as a ConfigMap with the known ingress IP addresses or narrow CIDRs under `Security__KnownProxyAddresses__0` and subsequent indices. Set any additional exact HTTPS client callback from the workspace settings.
5. Provision `localexchange-mailmcp-secrets` with runtime SQL/Redis connection strings, certificate passwords, and any enabled observability credentials. Provision `localexchange-mailmcp-migration` with a separate SQL connection authorized for schema changes. Mount `signing.pfx`, `encryption.pfx`, and `dp.pfx` from `localexchange-mailmcp-certificates`. The ingress TLS Secret is `localexchange-mailmcp-tls`.
6. Review the trust boundary for the ingress-to-pod hop. Use the cluster's network policy to restrict port 8080 to ingress and port 9090 to the observability namespace. Allow required egress to SQL, Redis, DNS, Exchange and enabled observability endpoints.

## Roll out after approval

1. Back up SQL and render both site overlays with `kubectl kustomize`. Inspect the namespace, certificates, destinations and image digest.
2. Create the rendered migration Job and wait for `condition=complete`. For each release, assign the overlay a unique migration Job name. If it fails, inspect the migration history, connectivity and permissions before retrying.
3. Apply the rendered application objects. Use `kubectl rollout status deployment/localexchange-mailmcp` and check the readiness and liveness probes.
4. Verify HTTPS, OAuth authorization metadata, and the 401 challenge from the public MCP path. Connect with the approved test account and run inbox, search and calendar reads. Send and invitation tests require separate approval and a test-only recipient.
5. Record the digest, UTC time, result and rollback reference. Keep secrets and mailbox data out of release records.

## Triage and rollback

| Symptom | Response |
| --- | --- |
| Unready replicas | Check SQL and Redis reachability, connection permissions and migration history. Check EWS probe status if explicitly enabled. |
| OAuth request rejected | Check forwarded HTTPS, public host, issuer, exact callback registration, PKCE and clock drift. Check health without dumping request payloads. |
| Exchange timeout, throttling or NTLM failure | Compare EWS timing and error counts with the Exchange administrator. Verify TLS, Exchange version and container NTLM setup using the authorized test mailbox. |
| Confirmation timed out | Check Sent Items or the calendar before starting a new preview. A missing client response can occur after Exchange accepts the operation. |
| Rollback needed | Restore the previous known image and settings after confirming SQL schema compatibility. Database rollback requires a recovery plan that accounts for writes since the backup. |
| Key rotation | Rotate signing, encryption and data-protection certificates together with an overlap plan. Preserve the keys needed to decrypt backed-up data and existing records. |

The metrics endpoint is on port 9090. Import `deploy/grafana/mailmcp.json` with the appropriate Prometheus data source and load `deploy/prometheus/mailmcp-rules.yml`. Check that expressions return time series and deliver a test notification in staging.

## Release acceptance evidence

| Check | Record |
| --- | --- |
| Exchange read-only smoke | Exchange version, authentication mode, result counts and elapsed time for the approved test mailbox. Supply credentials through `LOCAL_EXCHANGE_MAIL_USERNAME` and `LOCAL_EXCHANGE_MAIL_PASSWORD`. Use `dotnet run --project tools/EwsSmoke -- --live` only after approval. |
| Client authorization | For Claude.ai, Claude Desktop, ChatGPT and Claude Code, record successful discovery, sign-in and consent, followed by a read-only tool call. Record status and a sanitized correlation ID. |
| Send and invitation | Record a successful prepare and confirm against the approved test mailbox only. Keep separate approval and record only the outcome. |
| Monitoring | Verify a metrics scrape, dashboard queries, an alert notification, and audit retention in staging. |
| Deployment | Record the image digest, approved cluster and namespace, and rollout status. |

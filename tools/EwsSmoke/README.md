# EWS smoke test

Publish the portable tool from the repository root. Use the publish directory as the Docker build context.

```powershell
dotnet publish tools/EwsSmoke -c Release -o artifacts/ews-smoke /p:UseAppHost=false
docker build -f tools/EwsSmoke/Dockerfile -t localexchange-mail-ews-smoke:local artifacts/ews-smoke
docker run --rm --network none localexchange-mail-ews-smoke:local
```

The last command verifies that the Linux container starts and requires the explicit live flag. It prints usage and exits with code 2.

Run the read-only smoke against the approved Exchange test mailbox only after specific authorization. Set the two mailbox environment variables in the current process through the approved secret mechanism and forward their names to Docker.

```powershell
docker run --rm -e LOCAL_EXCHANGE_MAIL_USERNAME -e LOCAL_EXCHANGE_MAIL_PASSWORD localexchange-mail-ews-smoke:local --live
```

The live check reports the server schema and build, up to five recent inbox messages retrieved and the count of events for today. It reports no message subjects or content. The distinct `--live --invalid-login` mode makes one intentional invalid authentication attempt. Use that mode only with approval for the attempt and after verifying the account’s lockout policy.

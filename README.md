# LocalExchangeMcp

این سرور از طریق پروتکل MCP، دستیار هوش مصنوعی را به ایمیل و تقویم Microsoft Exchange داخلی متصل می‌کند. سرور درخواست‌های دستیار را به فراخوانی‌های EWS تبدیل می‌کند و نتیجه را در قالب دادهٔ ساخت‌یافته برمی‌گرداند.

## چه کارهایی می‌توان انجام داد؟

| نمونهٔ درخواست | ابزارهای مرتبط |
| --- | --- |
| ایمیل‌های خوانده‌نشدهٔ امروز را پیدا کن و آخرین مکالمه را خلاصه کن. | `mail_search`، `mail_get_thread` |
| فایل پیوست یک پیام را بگیر و یک پیش‌نویس پاسخ بساز. | `mail_get_attachment`، `mail_create_draft` |
| همکارم را در دفترچهٔ سازمان پیدا کن و زمان‌های آزاد مشترک را نشان بده. | `directory_search`، `calendar_find_free_slots` |
| برای زمان انتخاب‌شده دعوت جلسه آماده کن. | `calendar_create_event`، `action_confirm` |

ارسال ایمیل و تغییر جلسه دو مرحله دارند. ابتدا سرور پیش‌نمایش عملیات را برمی‌گرداند. دستیار باید پیش‌نمایش را نشان دهد و فقط پس از موافقت صریح کاربر، `action_confirm` را فراخوانی کند. با `action_cancel` می‌توان درخواست را لغو کرد. بعضی عملیات مانند جابه‌جایی ایمیل مستقیماً انجام می‌شوند.

## راه‌اندازی

برای ساخت پروژه، SDK مشخص‌شده در [global.json](global.json) را نصب کنید. تست‌های یکپارچه به Docker با کانتینرهای لینوکسی نیاز دارند.

```powershell
dotnet build
dotnet test --no-build
```

- **اجرای محلی با stdio** برای یک صندوق پستی است. متغیرهای `Ews__Url` و `Ews__DefaultDomain` را برای سرور خود تنظیم کنید و `LOCAL_EXCHANGE_MAIL_USERNAME` و `LOCAL_EXCHANGE_MAIL_PASSWORD` را از طریق مدیر اسرار به فرایند بدهید. در کلاینت MCP، پوشهٔ کاری را ریشهٔ مخزن و فرمان اجرا را `dotnet run --no-build --project src/LocalExchange.MailMcp.Stdio` قرار دهید.
- **اجرای چندکاربره با HTTP** از مسیر `/mcp` و OAuth با PKCE استفاده می‌کند. برای ورود و مدیریت دسترسی‌ها به HTTPS، گواهی‌ها، SQL Server و Redis نیاز دارید. جزئیات در [راهنمای استقرار](docs/runbook.md) آمده است.

نشانی‌های `example.test` و دامنهٔ `EXAMPLE` نمونه‌اند. مقادیر واقعی را با متغیرهای محیطی جایگزین کنید. اطلاعات ورود را در فایل‌های مخزن یا متن گفتگو وارد نکنید. تشخیص گیرندهٔ خارجی در نسخهٔ فعلی در `MailboxReader.External` به دامنهٔ نمونه وابسته است. پیش از استفادهٔ عملی این منطق را با دامنه‌های سازمان هماهنگ کنید.

برای اولین آزمایش، با حساب تست از دستیار بخواهید فقط پوشه‌های صندوق را فهرست کند. [فهرست ۲۶ ابزار و نمونهٔ ورودی و خروجی](docs/02-flows-and-tools.md) و [معماری سرور](docs/01-technical-spec.md) جزئیات بیشتری دارند.

## English setup guide
`LocalExchange.MailMcp` is a .NET 10 MCP server for on-premises Exchange. It exposes 26 tools and four prompts over Streamable HTTP and stdio. HTTP uses OAuth 2.1 authorization code with PKCE. The server hosts a Persian sign-in and consent page, validates the user's credentials through Exchange, and grants scoped access to that mailbox.

[Technical specification](docs/01-technical-spec.md) · [MCP contract](docs/02-flows-and-tools.md) · [Development evidence](docs/PROGRESS.md) · [Operations runbook](docs/runbook.md)

## Local development

Install the .NET SDK selected in `global.json` and Docker with Linux containers. From the solution root:

```powershell
dotnet build
dotnet test
./deploy/verify-coverage.ps1
```

The suite runs Exchange fixtures and WireMock.Net with disposable SQL Server and Redis containers. The test suite creates its own synthetic users and credentials.

Build and verify the runtime image locally with `docker build --file deploy/Dockerfile --tag localexchange-mail:local .` and `./deploy/verify-image.ps1`. The image smoke test runs with Docker networking disabled.

For a local HTTP health check, run:

```powershell
dotnet run --no-launch-profile --project src/LocalExchange.MailMcp.Server -- --urls http://127.0.0.1:8080
```

Check `http://127.0.0.1:8080/health/live`. To start only the local SQL and Redis services, supply `MAILMCP_DEV_SQL_PASSWORD` as a process environment variable and run `docker compose -f deploy/docker-compose.dev.yml up -d sql redis`. To exercise OAuth against synthetic EWS and live disposable databases, run the `OAuthFlowTests` test class in the MCP test project.

For single-mailbox stdio, launch `dotnet run --no-launch-profile --project src/LocalExchange.MailMcp.Stdio` from a process with `LOCAL_EXCHANGE_MAIL_USERNAME` and `LOCAL_EXCHANGE_MAIL_PASSWORD` set for an approved test mailbox. A tool call uses `Ews__Url` or the configured Exchange endpoint. Set a synthetic HTTPS EWS endpoint when working offline.

## Configuration

Defaults live in `appSettings.json`. Environment variables use double underscores for nested keys.

| Variable | Purpose |
| --- | --- |
| `Server__PublicBaseUrl`, `OAuth__Issuer` | Public HTTPS origin and issuer |
| `Ews__Url`, `Ews__AuthMode`, `Ews__DefaultDomain` | Exchange SOAP endpoint, authentication and domain |
| `ConnectionStrings__Sql`, `ConnectionStrings__Redis` | OAuth and audit storage, confirmation and rate limiting |
| `OAuth__Enabled`, `Security__KnownProxyAddresses__0` | Enable OAuth and trust the ingress address or CIDR |
| `OAuth__SigningCertificatePassword`, `OAuth__EncryptionCertificatePassword`, `DataProtection__KeyProtectionCertificatePassword` | Passwords for the PKCS#12 files mounted at `/certs` |
| `OAuth__AllowedRedirectUriPrefixes__5` | Additional exact HTTPS OAuth callback, when applicable |
| `MailboxSignatures__<mailbox-uuid-without-hyphens>` | Optional HTML signature for an individual mailbox, supplied through secret configuration |
| `Observability__ElasticsearchEndpoint`, `Observability__ElasticsearchApiKey`, `Observability__OtlpEndpoint`, `Sentry__Dsn` | Optional telemetry exporters |
| `LOCAL_EXCHANGE_MAIL_USERNAME`, `LOCAL_EXCHANGE_MAIL_PASSWORD` | Single-mailbox credentials for stdio and explicitly authorized smoke tests |

To generate the three development PKCS#12 certificates, set
`MAILMCP_DEV_CERTIFICATE_PASSWORD` in the process environment and run
`./deploy/dev-setup.ps1`. Set the certificate paths and passwords through environment overrides when using those files.

## Connect clients

After the approved service is available on HTTPS, use the URL `https://mcp-mail.example.test/mcp`. Enter Exchange credentials on the sign-in page at `mcp-mail.example.test`, then review the requested permissions and give consent. Start with a read-only inbox or calendar request.

- **Claude.ai and Claude Desktop** — Add a custom connector in Claude's connector settings. If asked how to identify the OAuth client, choose automatic registration. Team and Enterprise owners can add the connector for the organization before users connect. [Anthropic remote MCP setup](https://support.claude.com/en/articles/11175166-get-started-with-custom-connectors-using-remote-mcp)
- **ChatGPT** — In an eligible workspace, use **Add custom MCP server**, select OAuth and choose dynamic client registration when offered. Ask the workspace and server administrators to align the exact callback URI shown in the connection settings with the server's allowlist before authorizing. [OpenAI custom MCP setup](https://developers.openai.com/api/docs/guides/custom-mcp-server) · [OpenAI OAuth requirements](https://developers.openai.com/plugins/build/auth)
- **Claude Code** — Add the remote HTTP connector with the command below. Open `/mcp` inside Claude Code to start sign-in. [Claude Code MCP setup](https://code.claude.com/docs/en/mcp)

```shell
claude mcp add --transport http localexchange-mail https://mcp-mail.example.test/mcp
```

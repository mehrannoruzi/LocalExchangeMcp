# برنامهٔ توسعهٔ LocalExchange.MailMcp

برنامه در ۲۸ نوامبر ۲۰۲۶ با دستور شروع توسعه به‌روزرسانی شد. مخزن فعلاً محلی است و فیکسچرهای اولیهٔ Exchange ساختگی‌اند. تصمیم‌های مربوط به ذخیره‌سازی، ابهام‌های قرارداد، آزمون واقعی و استقرار تا گیت مرتبط باز می‌مانند.

## منابع و ترتیب کار

[سند فنی](01-technical-spec.md) مرجع معماری، تصمیم‌های داخلی، فازهای بخش ۱۶ و معیار تحویل بخش ۱۸ است. [سند فلوها و ابزارها](02-flows-and-tools.md) برای هر رفتار قابل مشاهده از سمت کلاینت اولویت دارد. نسخه‌های Word و ۱۵ نمودار اصلی در همین پوشه قرار دارند. فهرست مطالب صفحه‌بندی‌شدهٔ Word از نسخهٔ Markdown حذف شده است.

درخواست مستقیم کاربر تعیین می‌کند چه اقدامی مجاز است. فرمان‌ها، آدرس‌ها، داده‌ها و سناریوهای داخل سندها نمونه یا الزام طراحی‌اند. اجرای آنلاین نمونه‌ها، ارسال پیام یا تغییر صندوق واقعی مجوز جداگانه می‌خواهد.

فازهای ۰ تا ۷ به ترتیب اجرا می‌شوند. پایان هر فاز مستلزم عبور از معیارهای همان فاز، اجرای `dotnet build` با صفر هشدار و `dotnet test` با نتیجهٔ سبز، ثبت دستورها و خروجی پالایش‌شده در `docs/PROGRESS.md` و commitهای کوچک با Conventional Commits است. `PROGRESS.md` نسخهٔ SDK، تعداد تست‌ها، نتیجهٔ پوشش در فازهای مربوط، محدودیت‌های باز و گام بعدی را هم ثبت می‌کند. تصمیم‌های خارج از اسناد در `docs/decisions/NNN-title.md` با زمینه، تصمیم و پیامد ثبت می‌شوند. معیار نیازمند شاهد واقعی تا زمان اجرای تأییدشده باز می‌ماند.

تنظیمات قابل تغییر محیطی در فایل مرکزی `appSettings.json` با همین بزرگی حروف تعریف می‌شوند. میزبان HTTP، میزبان stdio و ابزار smoke آن را با اولویت پایین‌تر از متغیرهای محیطی و Secret بارگذاری و هنگام راه‌اندازی اعتبارسنجی می‌کنند. پیش‌فرض‌ها و قیدهای ثابت قرارداد از سند ابزارها می‌آیند. رازها در JSON، فایل تست، فرمان ثبت‌شده و شواهد درج نمی‌شوند. اعتبارنامهٔ صندوق تست فقط از `LOCAL_EXCHANGE_MAIL_USERNAME` و `LOCAL_EXCHANGE_MAIL_PASSWORD` به فرایند می‌رسد.

نسخه‌های پایدار مشاهده‌شده برای بررسی اولیه `ModelContextProtocol.AspNetCore` و `ModelContextProtocol` نسخهٔ 2.4.0 و `OpenIddict.AspNetCore` نسخهٔ 7.9.0 هستند. در فاز استفاده، نسخه‌های همان خانواده، سازگاری با .NET 10 و API واقعی ثبت ابزار، schema، انتقال، اعتبارسنجی و PKCE دوباره بررسی و در مدیریت مرکزی بسته‌ها تثبیت می‌شوند. هر تفاوت نمونهٔ سند با API واقعی در ADR می‌آید. [انتشار SDK](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v2.4.0) · [راهنمای SDK](https://csharp.sdk.modelcontextprotocol.io/) · [بستهٔ OpenIddict](https://www.nuget.org/packages/OpenIddict.AspNetCore/7.9.0) · [راهنمای PKCE](https://documentation.openiddict.com/configuration/proof-key-for-code-exchange)

## فاز ۰ — اسکلت پروژه

- **کارها و فایل‌ها.** مقداردهی Git محلی در صورت تأیید مقصد. ایجاد `LocalExchange.MailMcp.sln`، `global.json`، `Directory.Build.props`، `Directory.Packages.props`، `.editorconfig` و `.gitignore`. ایجاد هفت پروژهٔ `src/LocalExchange.MailMcp.{Domain,Application,Infrastructure.Ews,Infrastructure,Identity,Server,Stdio}` و چهار پروژهٔ `tests/LocalExchange.MailMcp.{UnitTests,Ews.ContractTests,IntegrationTests,McpTests}` با جهت وابستگی بخش ۳. فعال‌سازی Nullable، تحلیلگرها و TreatWarningsAsErrors. ایجاد `Program.cs` و بررسی تنظیمات در Server، فایل مرکزی `appSettings.json`، تنظیم اولیه Serilog، `deploy/docker-compose.dev.yml` و `docs/PROGRESS.md`. Compose در این فاز یک مصرف‌کنندهٔ محلی پیکربندی است. تصویر production در فاز ۷ نهایی می‌شود.
- **تست و پذیرش.** `dotnet --version` برای SDK نسل ۱۰، `dotnet sln list` برای ساختار، `dotnet build` با صفر هشدار، `dotnet test` با تست لایونِس و اعتبارسنجی پیکربندی. اجرای میزبان روی loopback و درخواست محلی `GET /health/live` با انتظار ۲۰۰ و بدون وابستگی به Exchange، SQL یا Redis. اجرای `docker compose -f deploy/docker-compose.dev.yml config --quiet` با مقادیر ساختگی. شاهد اولیهٔ محیط: SDK 10.0.404 نصب است و وضعیت daemon داکر هنوز بررسی نشده است.

## فاز ۱ — کلاینت EWS

- **کارها و فایل‌ها.** `Application/Abstractions/IExchangeGateway.cs` و DTOهای عملیات این فاز، `Infrastructure.Ews/EwsHttpClientFactory.cs`، `EwsSoapClient.cs`، `EwsErrorMapper.cs`، `ExchangeGateway.cs` و `Requests/` و `Parsers/`. پیاده‌سازی GetMailboxInfo، ListFolders، FindMessages، GetMessage، GetCalendarView و ResolveNames با SOAP ساخته‌شده از XElement، عبور امن NTLM/Basic/Negotiate، کش handler جداگانه برای هر کاربر و نسخهٔ اعتبارنامه، timeout، circuit breaker و backoff فقط برای خواندن. اعتبارسنجی نسخهٔ SOAP، شکل Restriction/AQS و fallbackِ Preview در برابر شواهد. افزودن `tools/EwsSmoke/` و Dockerfile لینوکسی smoke با ملزومات NTLM، و `tests/LocalExchange.MailMcp.Ews.ContractTests/Fixtures/` و آزمون‌های درخواست/پاسخ.
- **تست و پذیرش.** بررسی ساختار درخواست و تجزیهٔ پاسخ‌ها برای شش متد و عملیات SOAP متناظر. پوشش خطا، paging و escaping، isolation، backoff، شکست قطعی و عدم retry روی ۴۰۱. ثبت پوشش خط تجزیه‌گرها با `dotnet test --project tests/LocalExchange.MailMcp.Ews.ContractTests --coverlet` و فیلتر parser با آستانهٔ بالای ۸۰٪. پس از اجازهٔ صریح، smoke از کانتینر لینوکسی با همان حساب تست، نسخهٔ Exchange، دریافت پنج مورد آخر و جلسات امروز را با شمار پالایش‌شده نشان می‌دهد. آزمون رمز نادرست به `AUTH_EXPIRED` می‌رسد. برای اجرای واقعی آن سقف قفل حساب و مجوز همان تلاش بررسی می‌شود. هیچ readiness probe یا اجرای پیش‌فرض تست قبل از این مجوز به EWS واقعی وصل نمی‌شود.

## فاز ۲ — MCP و ابزارهای خواندن

- **کارها و فایل‌ها.** تکمیل `Server/Program.cs`، `Stdio/Program.cs`، `Server/Tools/{AccountTools,MailTools,CalendarTools,DirectoryTools}.cs`، `Server/Filters/ToolPipeline.cs`، `Application/{Mail,Calendar,Directory,Content}/` و `Infrastructure/Redis/IdShortener.cs`. انتقال Streamable HTTP بدون حالت و stdio با خروجی پروتکل روی stdout. DevApiKey فقط در Development. کوتاه‌سازی شناسه‌ها و جداسازی کاربر، cursor، فارسی و تاریخ شمسی، بدنه و پیوست نامطمئن، کش پوشه و حساب، و EWS خواندن thread، attachment و event. ابزارها: `account_whoami`، `mail_list_folders`، `mail_list_messages`، `mail_search`، `mail_get_message`، `mail_get_thread`، `mail_get_attachment`، `calendar_list_events`، `calendar_get_event` و `directory_search`.
- **تست و پذیرش.** در `tests/LocalExchange.MailMcp.McpTests/` کلاینت رسمی SDK هر ده ابزار این فاز را در HTTP و stdio فهرست و فراخوانی می‌کند. fixture قرارداد مستقل از خروجی سرور است و نام‌ها، ورودی، defaults، required، enum، خروجی و annotations را از سند ابزارها تثبیت می‌کند. WireMock.Net سناریوهای EWS را اجرا می‌کند. Testcontainers برای Redis در تست‌های شناسه، cursor و تفکیک کاربران استفاده می‌شود. شواهد دستی شامل فهرست و فراخوانی همین ابزارها در MCP Inspector و خلاصهٔ ایمیل خوانده‌نشدهٔ امروز در Claude Code با stdio است. آزمون تغییر وضعیت با `markAsRead=true` روی EWS شبیه‌سازی‌شده انجام می‌شود.

## فاز ۳ — OAuth و چندکاربری

- **گیت.** دریافت تأیید صریح کاربر و واحد امنیت پیش از شروع پیاده‌سازی این فاز، به‌ویژه دربارهٔ رمز رمزنگاری‌شده و داده‌های توکن.
- **تجربهٔ ورود.** افزودن کانکتور در Claude یا ChatGPT جریان OAuth را شروع می‌کند و مرورگر را به صفحهٔ ورود سازمانی هدایت می‌کند. کاربر نام کاربری و رمز Exchange خودش را فقط در آن صفحه وارد می‌کند. پس از اعتبارسنجی و رضایت، ابزارهای MCP با دامنه‌های مجاز به صندوق همان کاربر دسترسی می‌گیرند.
- **کارها و فایل‌ها.** `Identity/OpenIddictSetup.cs`، `Identity/Endpoints/` برای DCR، discovery، authorize، token، revoke و account، `Identity/Pages/` برای ورود و رضایت فارسی، `Infrastructure/Persistence/MailMcpDbContext.cs`، `Persistence/Migrations/` و `Infrastructure/Credentials/CredentialStore.cs`. کد مجوز یک‌بارمصرف با PKCE S256، تطبیق دقیق redirect URI، audience منبع، رضایت scope، چرخش و ابطال توکن، حذف دسترسی با تغییر رمز، تفکیک HTTP و stdio و محدودیت ورود سراسری با Redis. Data Protection با گواهی مستقل از SQL و Secret جداگانه.
- **تست و پذیرش.** `tests/LocalExchange.MailMcp.IntegrationTests/` با SQL Server و Redis در Testcontainers و EWS در WireMock.Net. اجرای DCR → authorize → token → /mcp → refresh و سپس ابطال، رد PKCE ناقص، audience اشتباه، replay، redirect خارج از allowlist و دسترسی بدون scope. آزمون قفل ورود و نبود درخواست EWS پس از سقف، جداسازی کاربران حتی با شناسه‌های خام، و اسکن داده‌های پایدار برای نبود رمز و توکن خام. ثبت نتیجهٔ ورود OAuth با MCP Inspector.

## فاز ۴ — تغییر صندوق و تأیید ارسال

- **کارها و فایل‌ها.** گسترش `Server/Tools/MailTools.cs` و افزودن `ActionTools.cs`، `Application/Actions/ConfirmationService.cs`، `Application/Policies/SendPolicy.cs`، `Infrastructure/Redis/{PendingActionStore,RateLimiter}.cs` و request/parser عملیات نوشتن. ابزارها: `mail_mark_read`، `mail_move`، `mail_delete`، `mail_create_draft`، `mail_send_draft`، `mail_send`، `mail_reply`، `mail_forward`، `action_confirm`، `action_cancel` و `action_list_pending`. حذف از طریق MoveToDeletedItems، آماده‌سازی ایمیل در Drafts، پذیرش فقط `confirmationId` در تأیید، بررسی user/client/scope، claim اتمیک Pending، تطبیق هش محتوای کامل و ChangeKey با وضعیت جاری، سیاست گیرنده و سقف ارسال، و تبدیل و پاک‌سازی متن با جهت RTL. نتیجهٔ نامعلوم EWS پس از شروع ارسال دوباره ارسال نمی‌شود.
- **تست و پذیرش.** از طریق HTTP، stdio و WireMock.Net ثابت می‌شود قبل از تأیید هیچ SendItem صادر نمی‌شود، دو تأیید هم‌زمان از دو instance فقط یک SendItem دارند، دادهٔ اضافه در action_confirm پیش از اجرا رد می‌شود، شناسهٔ منقضی `CONFIRMATION_EXPIRED`، عملیات اجراشده `ALREADY_DONE` و پیش‌نویس تغییریافته `PREVIEW_CHANGED` می‌دهد. تغییر بعد از کاراکتر ۵۰۰، تغییر گیرنده، پیوست و رقابت با cancel هم پوشش داده می‌شوند. درخواست‌ها برای batch failure، نقل‌قول، پیوست فوروارد، RTL و نبود حذف دائمی بررسی می‌شوند. تست واقعی RTL و ارسال ایمیل صرفاً به صندوق تست پس از اجازهٔ جداگانه با شاهد پالایش‌شده.

## فاز ۵ — تقویم کامل و پرامپت‌ها

- **کارها و فایل‌ها.** تکمیل `Application/Calendar/`، `Server/Tools/CalendarTools.cs`، `Server/Prompts/MailPrompts.cs` و builder/parserهای تقویم. افزودن `calendar_find_free_slots`، `calendar_create_event`، `calendar_update_event`، `calendar_cancel_event` و `calendar_respond`، بررسی برگزارکننده و recurrence، مدیریت attendee و unknown availability، و مسیرهای محلی مشخص‌شده در قرارداد. ثبت چهار پرامپت دقیق با آرگومان‌ها و defaults مستند.
- **تست و پذیرش.** در MCP و WireMock.Net، زمان آزاد مشترک برای سه همکار ساختگی در هفتهٔ آینده، ساخت جلسه با دعوت پس از تأیید، پذیرش دعوت، پاسخ بدون ارسال، تکرارها و جلوگیری از اعلان ناخواسته. تست fixture مستقل `tools/list` برای هر ۲۶ ابزار و `prompts/list` و `prompts/get` برای هر چهار پرامپت، به همراه فراخوانی همهٔ ابزارها و تطبیق نمونه‌های خروجی و خطا. آزمون دعوت/پذیرش واقعی فقط در محدودهٔ صندوق تست و پس از مجوز مستقل. نحوهٔ تأمین دعوت آزمون از قبل باید روشن شود.

## فاز ۶ — سخت‌سازی

- **کارها و فایل‌ها.** `Server/Observability/` برای Serilog→ELK، OpenTelemetry→Prometheus و Sentry پالایش‌شده، `Server/Security/` برای Host/Origin و هدرها، `Infrastructure/Audit/` و `Infrastructure/Maintenance/`، سلامت readiness، `deploy/grafana/`، `deploy/prometheus/` و `tests/load/`. بازبینی تمام کنترل‌های §۱۲.۱، بدون وارد کردن بدنهٔ SOAP، محتوای ایمیل یا token به telemetry. readiness آنلاین تنها پس از مجوز تماس EWS فعال می‌شود.
- **تست و پذیرش.** آزمون بار ۵۰ کاربر هم‌زمان روی EWS شبیه‌سازی‌شده با گزارش p95 ابزارهای خواندن زیر ۲ ثانیه و تفکیک نمونه‌های EWS بالاتر از ۱.۵ ثانیه. Capture و اسکن لاگ‌ها، audit، telemetry و رخدادهای Sentry با نشانه‌های ساختگی برای password، token، body، subject، recipient و attachment. سناریوی تزریق با پیام ساختگی، آزمون محدودیت نرخ و احراز هویت، بررسی داشبورد Grafana و قواعد هشدار و سنجش پوشش خط `Application` بالای ۸۰٪. هر اجرای تزریق با ارسال واقعی به صندوق تست مجوز جداگانه می‌خواهد.

## فاز ۷ — استقرار و اتصال کلاینت‌ها

- **گیت.** دریافت مجوز جداگانه پیش از هر استقرار. آزمون اتصال خارجی به سرویس آزمایشی پس از تأیید محیط و سیاست پردازش دادهٔ سازمان.
- **کارها و فایل‌ها.** `deploy/Dockerfile` نهایی با کاربر غیر root و ملزومات NTLM، `deploy/k8s/` شامل Deployment، Service، Ingress، HPA، ConfigMap، مراجع Secret، probes، metrics داخلی و Job مهاجرت. افزودن `deploy/dev-setup.ps1`، خط لولهٔ CI با restore/build/test/security scan/image، `README.md` و `docs/runbook.md` برای راه‌اندازی محلی، گواهی و rotation، رفع incident و rollback. مسیرهای Claude.ai، Claude Desktop، ChatGPT و Claude Code در زمان اجرا با راهنمای رسمی و خود کلاینت بررسی می‌شوند.
- **تست و پذیرش.** `dotnet list package --vulnerable --include-transitive`، تست و build، ساخت و اسکن تصویر، بررسی مانیفست و smoke readiness پس از rollout تأییدشده. ورود OAuth واقعی از Claude.ai، Claude Desktop و ChatGPT و مسیرهای HTTP/stdio در Claude Code. اجرای شش سناریوی بخش ۱۵ با دادهٔ تست و ثبت شواهد. برای سناریوهای ارسال و دعوت، تأیید مجزای عملیاتی و محدودیت صندوق تست پابرجاست.

## معیار تحویل نهایی

گزارش فاز ۷ برای هر مورد شاهد ارائه می‌کند.

- انطباق ۲۶ ابزار، annotations، schema، چهار پرامپت و خطاها با قرارداد ثابت از طریق تست کلاینت SDK.
- همهٔ تست‌ها سبز با build بدون هشدار، پوشش Application بالای ۸۰٪ و آزمون قرارداد هر عملیات EWS روی XML ناشناس.
- شاهد آزمون عدم ارسال پیش از تأیید، رقابت هم‌زمان، انقضا و تغییر پیش‌نمایش.
- اتصال OAuth در Claude.ai، Claude Desktop و ChatGPT و شواهد مسیرهای Claude Code.
- گزارش اسکن عدم افشای رمز، توکن و محتوای حساس در SQL، Redis، لاگ و Sentry طبق سیاست مصوب.
- داشبورد، هشدار، runbook عملیاتی و دستورهای اجرای محلی و اتصال کلاینت‌ها.
- محدودیت‌های عملیاتی باقی‌مانده، راه برگشت و فهرست ADRها.

## پرسش‌ها و تصمیم‌های باز

1. **مخزن.** کاربر Git محلی بدون remote را برای شروع تأیید کرد. افزودن remote و push تا اعلام مقصد و دستور بعدی باز است.
2. **شواهد EWS.** کاربر شروع با نمونه‌های ساختگی را تأیید کرد. Exchange build، روش‌های مجاز احراز هویت و حد قفل حساب تست هنگام گیت فاز ۱ بررسی می‌شوند. پس از مجوز، فقط پاسخ‌های پالایش‌شدهٔ عملیات خواندنی صندوق تست وارد fixture می‌شوند. برای عملیات نوشتنی خارج از محدودهٔ تست واقعی، fixture ناشناس از محیط مجاز لازم است.
3. **دامنهٔ منع ذخیره‌سازی.** آیا ممنوعیت، هر نوع ذخیرهٔ بازیابی‌پذیر رمز، توکن و محتوای حساس را شامل می‌شود؟ §۵ رمز دامنهٔ رمزنگاری‌شده و توکن ارجاعی می‌خواهد. §۱۰ وجود پیش‌نویس در Exchange و دادهٔ موقت جلسه در Redis را فرض می‌کند. پیشنهاد برای بررسی امنیتی: پیش‌نویس فقط در صندوق Exchange، وضعیت و شناسه/هش تأیید در Redis، بدون رمز یا bearer token خام در زیرساخت برنامه. نگهداری رمز رمزنگاری‌شده و هر payload موقت بازیابی‌پذیر نیازمند تصمیم کتبی است. در صورت ممنوعیت مطلق، جریان اعتبارنامه و دادهٔ موقت باید پیش از فاز ۳ بازطراحی شود.
4. **قرارداد عمومی.** آیا برداشت‌های زیر را مبنای fixture قرار دهیم؟ اگر شکاف نیاز به تعریف فیلد یا تغییر قرارداد داشته باشد، schema مربوطه جداگانه برای تأیید ارائه می‌شود.
   - §۱۱.۵ فیلد `instruction` را برای همهٔ envelopeها لازم می‌داند و نمونهٔ `mail_send` آن را ندارد. پیشنهاد: فیلد از پاکت مشترک بیاید و هشدار گیرندهٔ بیرونی مطابق نمونه‌های سند ابزارها در `warnings` ظاهر شود. افزودن فیلد عمومی جدید برای `externalRecipients` نیازمند تصمیم است.
   - `markAsRead=true` در `mail_get_message` با برچسب ReadOnly و scope `mail.read` همراه است. پیشنهاد: schema و annotations طبق جدول و اجرای تغییر فقط با `mail.write`. این تصمیم روی رفتار قابل مشاهده اثر دارد.
   - ایجاد جلسهٔ شخصی و `calendar_respond(sendResponse=false)` طبق سند ابزارها مستقیم اجرا می‌شوند. لغو جلسه و تغییر جلسه با اثر بیرونی از مسیر تأیید می‌گذرند. برای `calendar_update_event` بدون شرکت‌کننده، پیشنهاد محافظه‌کارانه پیروی از پاکت توصیف‌شده در مرجع همان ابزار است. scope لغو یک pending action مطابق جدول، `mail.write` است.
   - `PREVIEW_CHANGED` نیازمند نمایش پیشنویس جدید است، اما قالب خطا محل آن را مشخص نمی‌کند. پیشنهاد: تأیید قبلی نامعتبر شود و کاربر عملیات آماده‌سازی را دوباره فراخوانی کند. اگر خروجی خطا باید خودش preview تازه بدهد، جای فیلد باید تعیین شود.
   - برخی خروجی‌ها نیمه‌ساخت‌یافته یا متناقض‌اند، از جمله متادیتای پیوست، preview تقویم و پاسخ‌های نهایی confirm، موقعیت `retryAfterSeconds`، و فیلدهای شمسی در مواردی که نمونهٔ اختصاصی آن‌ها را ندارد. پیشنهاد: تعریف صریح همان ابزار برای نام و شکل فیلدهای اختصاصی اولویت داشته باشد و قراردادهای مشترک برای envelope و زمان اعمال شوند. گزینه‌های null و حذف فیلد، و شکل دقیق خروجی‌های توصیفی در fixture هر فاز برای بازبینی مشخص شوند.
   - برای رمز تغییر‌یافته، پیشنهاد: روی HTTP مطابق فلوی ۱۰.۱ و سناریوی ۶ پاسخ ۴۰۱ با چالش OAuth، در تشخیص داخلی و smoke کد `AUTH_EXPIRED`. تطبیق stdio با رفتار قابل مشاهدهٔ لازم هنگام فاز ۲ بررسی می‌شود.
5. **معیارهای آزمون واقعی.** برای smoke، شمار و ردیف پالایش‌شدهٔ پنج ایمیل و جلسات امروز به‌همراه نسخهٔ Exchange کافی است؟ برای فازهای ۴ و ۵، آیا ایجاد draft/جلسه و پذیرش یک دعوت از پیش آماده در همان صندوق تست مجاز خواهد بود؟ دعوت و پاسخ به اشخاص دیگر خارج از دامنهٔ فعلی است. سناریوی سه همکار با دادهٔ ساختگی اجرا می‌شود. اگر Exchange خوددعوتی را پشتیبانی نکند، محیط یا شاهد مورد قبول برای آزمون واقعی دعوت باید مشخص شود.
6. **استقرار و کلاینت‌ها.** پیش از فاز ۷ باید مقصد CI/registry، کلاستر و namespace، ingress یا YARP، DNS/TLS، مدیریت گواهی و Secret، مقصد ELK/Prometheus/Sentry و حساب‌های دارای دسترسی connector مشخص شوند. تأیید سیاست سازمان برای پردازش دادهٔ صندوق تست توسط Claude و ChatGPT نیز لازم است. این موارد می‌توانند تا گیت مربوط باز بمانند.

## فرض‌های برنامه

- پروژه روی یک checkout محلی و بدون انتشار خودکار شروع می‌شود. SQL Server 2022، Redis 7، Docker لینوکسی و کانتینرهای آزمون به‌عنوان محیط توسعه در نظر گرفته شده‌اند.
- پوشش قراردادی در فازهای ۲ و ۴ فقط سطح پیاده‌شدهٔ همان فاز را assert می‌کند. در پایان فاز ۵ قرارداد کامل ۲۶ ابزار روی هر دو انتقال آزموده می‌شود.
- تنظیمات Proof of Concept در توسعه از محیط تولید جدا هستند. فقط Exchange شبیه‌سازی‌شده در مسیر پیش‌فرض تست و CI قرار می‌گیرد. Fixtureها منشأ ثبت‌شده دارند و نتیجهٔ شبیه‌سازی به‌عنوان شاهد اجرای واقعی گزارش نمی‌شود.
- پیش‌فرض فاز ۱ NTLM روی HTTPS است. Basic به تغییر خودکار یا دور زدن اعتبارسنجی TLS منجر نمی‌شود. وضعیت Linux NTLM، نسخهٔ واقعی Exchange، پشتیبانی از قابلیت‌های EWS و callbackهای کلاینت دادهٔ آزمون‌اند.
- فایل fixtures شامل مقادیر نمونه و دادهٔ ساختگی است. شواهد واقعی با شمار، نسخه، کد خطا و دادهٔ بی‌نام ثبت می‌شوند. پایهٔ audit می‌تواند از فاز OAuth برای schema ایجاد شود و پیکربندی نهایی ابزارها و retention در فاز ۶ کامل می‌شود.

# پیشرفت LocalExchange.MailMcp

## فاز ۰ — تکمیل شد

مخزن Git محلی است و remote ندارد. Solution شامل هفت پروژهٔ توسعه و چهار پروژهٔ تست است. تمام پروژه‌ها روی `net10.0` با Nullable، تحلیلگرها، TreatWarningsAsErrors و مدیریت مرکزی بسته‌ها تنظیم شده‌اند. میزبان HTTP پیکربندی مشترک `appSettings.json`، اعتبارسنجی تنظیمات سرور، Serilog و liveness مستقل از سرویس‌های بیرونی را دارد.

| معیار | دستور و نتیجه |
| --- | --- |
| SDK و Solution | `dotnet --version` → `10.0.404`. `dotnet sln list` → ۱۱ پروژه |
| ساخت بدون هشدار | `dotnet build` → `Build succeeded. 0 Warning(s), 0 Error(s)` |
| تست‌ها | `dotnet test` → `Passed! total: 3, failed: 0, succeeded: 3, skipped: 0`. liveness و رد دو تنظیم نامعتبر هنگام startup |
| میزبان واقعی روی loopback | اجرای DLL میزبان با `dotnet` و `--urls http://127.0.0.1:<ephemeral-port>`، سپس `Invoke-WebRequest` → `GET /health/live -> HTTP 200 Healthy` |
| فایل Compose | `docker compose -f deploy/docker-compose.dev.yml config --quiet` با ورودی محیطی ساختگی → خروجی ۰ |

Docker Compose نصب است. `docker version --format '{{.Server.Version}}'` نشان داد موتور Linux Docker Desktop در دسترس نیست. در نتیجه صحت ساختاری Compose بررسی شد و اجرای سرویس‌های کانتینری در این فاز تأیید نشده است. این محدودیت بر معیارهای لایونِس، build و تست پایه اثر نداشت. باقی پروژه‌ها متناسب با ترتیب فازها در این مرحله فقط ساختار Solution را دارند.

گام بعدی فاز ۱، پیاده‌سازی کلاینت EWS و آزمون با فیکسچر ساختگی است. تماس با Exchange واقعی مجوز جداگانه می‌خواهد.

## فاز ۱ — پیاده‌سازی و آزمون محلی پایان یافت، پذیرش واقعی باز است

کلاینت SOAP با ساخت درخواست از `XElement`، حالت‌های NTLM، Negotiate و Basic روی HTTPS، نگاشت خطا و تاب‌آوری خواندن پیاده شد. شش متد GetMailboxInfo، ListFolders، FindMessages، GetMessage، GetCalendarView و ResolveNames پشت `IExchangeGateway` قرار دارند. نمونه‌های XML از داده‌های ساختگی استفاده می‌کنند. ابزار `EwsSmoke` برای خواندن فقط از صندوق تست آماده است و بدون `--live` پیش از خواندن متغیرهای اعتبارنامه خارج می‌شود.

| معیار | دستور و نتیجه |
| --- | --- |
| ساخت بدون هشدار | `dotnet build` → `Build succeeded. 0 Warning(s), 0 Error(s)` |
| تست‌ها | `dotnet test` → `Passed! total: 37, failed: 0, succeeded: 37, skipped: 0`. شامل ۳۴ تست قرارداد EWS و ۳ تست میزبان |
| پوشش خط تجزیه‌گرها | `dotnet test --project tests/LocalExchange.MailMcp.Ews.ContractTests --coverlet --coverlet-include '[LocalExchange.MailMcp.Infrastructure.Ews]LocalExchange.MailMcp.Infrastructure.Ews.Parsers.*' --coverlet-output-format cobertura` → ۱۵۸ از ۱۶۵ خط، **۹۵٫۷۶٪** |
| نگاشت احراز هویت | شبیه‌سازی پاسخ HTTP 401 در `ReadFailureTests.UnauthorizedMapsToAuthExpiredWithoutRetryOrParsingResponse` → `AuthExpired`، یک فراخوانی، بدون retry |
| آماده‌سازی ابزار smoke | `dotnet publish tools/EwsSmoke -c Release --no-restore -o artifacts/ews-smoke /p:UseAppHost=false` → موفق. اجرای DLL بدون پرچم live → پیام usage و exit code 2 |
| ساخت تصویر Linux | `docker build -f tools/EwsSmoke/Dockerfile -t localexchange-mail-ews-smoke:local artifacts/ews-smoke` → تصویر محلی ساخته شد. تغییر مخزن بسته‌های Ubuntu به HTTPS، توقف مکرر دانلود شاخص بسته‌ها در مسیر HTTP را برطرف کرد. `docker image inspect` → `linux/amd64`، UID `1654` |
| اجرای آفلاین کانتینر | `docker run --rm --network none localexchange-mail-ews-smoke:local` → usage و exit code 2. با همان ایزولاسیون، تنظیم `Ews__Url` به loopback بسته، اعتبارنامهٔ ساختگی و پرچم `--live` → `EWS smoke failed: Unavailable` و exit code 1. این آزمون بارگذاری تنظیمات و اجرای کلاینت در کانتینر را بررسی می‌کند |
| smoke واقعی در کانتینر | باز، نیازمند اجازهٔ صریح تماس با Exchange. خواندن پنج پیام اخیر، جلسات امروز و گزارش نسخهٔ سرور هنوز اجرا نشده‌اند |
| رمز نادرست روی Exchange واقعی | باز، نیازمند تأیید جداگانه برای یک تلاش پس از بررسی سیاست قفل حساب تست |

فیکسچر ساختگی، رفتار نسخهٔ نصب‌شدهٔ Exchange و handshake احراز هویت روی Linux را ثابت نمی‌کند. تصمیم‌های اتصال، پردازش پاسخ و محدودیت فیلدهای FindItem در [ADR 003](decisions/003-ews-connection-lifecycle.md) و [ADR 004](decisions/004-ews-read-response-shapes.md) ثبت شده‌اند.

کاربر توسعهٔ انجام‌شده را تأیید کرد و اجازه داد برای اطلاعات و آزمون‌های در دسترس نبودنی از دادهٔ ساختگی استفاده شود. در این دور، پذیرش محلی فاز ۱ مبنای ادامهٔ توسعه است. smoke واقعی و فیکسچر ثبت‌شده از Exchange همچنان در شواهد باز می‌مانند.

## فاز ۲ — میزبان‌ها و ابزارهای خواندن

`/mcp` روی Streamable HTTP بدون‌حالت و میزبان `stdio` از همان catalog و pipeline استفاده می‌کنند. ۱۰ ابزار خواندن، کوتاه‌سازی شناسه، cursor وابسته به کاربر و جستجو، تاریخ شمسی، پالایش HTML و نشان اعتماد محتوا اضافه شدند. کلید توسعه فقط در محیط Development پذیرفته می‌شود. توسعهٔ عمومی پاسخ و نگاشت خطاها بر SDK 2.4.0 استوار است.

- `dotnet build` → صفر هشدار، صفر خطا.
- `dotnet test` → ۳۹ موفق، صفر ناموفق و صفر skipped. SDK رسمی همهٔ ده ابزار را با دادهٔ ساختگی از HTTP فراخوانی کرد. فرایند واقعی stdio با SDK فهرست ابزارها را ارائه کرد. درخواست HTTP بدون کلید ۴۰۱ و ورودی خارج از قرارداد `VALIDATION` داد.
- بررسی Claude Code با صندوق واقعی، قابلیت‌های همان نسخهٔ Exchange و آزمون یکپارچهٔ Redis همچنان باز هستند. مرحلهٔ بعد، OAuth با حساب ساختگی است.

## فاز ۳ — OAuth و چندکاربری

OpenIddict 7.9، DCR، discovery با audience ثابت MCP، صفحهٔ ورود و رضایت فارسی، PKCE S256، حفاظت CSRF، چرخش refresh token، رمزنگاری اعتبارنامه و مسیر ابطال اضافه شدند. داده‌های تست ساختگی‌اند. کلید موقت فقط با تنظیم صریح در محیط توسعه فعال می‌شود.

- `dotnet build` → صفر هشدار و خطا. مهاجرت `InitialIdentity` با EF Core تولید شد و روی SQL Server کانتینری در تست اعمال شد.
- `dotnet test` → ۴۰ موفق از ۴۰. تست با Testcontainers SQL Server و Redis مسیر DCR → authorize → token → /mcp → refresh را طی کرد. درخواست بدون توکن ۴۰۱ و نشانی discovery گرفت. تلاش چهارم ناموفق ورود ۴۲۹ شد. تفکیک شناسه در Redis و نبود رمز خام در ستون اعتبارنامه بررسی شدند.
- کلاینت واقعی، اعتبارنامهٔ واقعی و بازبینی گردش عملیاتی گواهی در محیط استقرار همچنان بازند. مرحلهٔ بعد، عملیات نوشتن و تأیید ارسال است.

## فاز ۴ — نوشتن ایمیل و تأیید

۱۱ ابزار تغییر صندوق، پیش‌نویس، ارسال و مدیریت تأیید اضافه شدند. پیش‌نویس در Exchange می‌ماند و ذخیرهٔ تأیید شامل شناسه، هش و اطلاعات مجوز است. اجرای تأیید در Redis اتمیک و حذف فقط MoveToDeletedItems است.

- `dotnet build` → صفر هشدار و خطا. `dotnet test` → ۴۱ موفق، صفر ناموفق.
- کلاینت رسمی MCP با Redis کانتینری و Exchange ساختگی ثابت کرد `SendItem` پیش از تأیید فراخوانی نمی‌شود، دو تأیید هم‌زمان فقط یک ارسال ایجاد می‌کنند و پارامتر اضافه `VALIDATION` است.
- تغییر محتوای بعد از بخش پیش‌نمایش `PREVIEW_CHANGED` و تأیید بعد از مهلت `CONFIRMATION_EXPIRED` داد. پیش‌نویس فارسی `dir="rtl"` داشت. ارسال آزمون واقعی باز است.

## فاز ۵ — تقویم و پرامپت‌ها

پنج ابزار تقویم و چهار پرامپت اضافه شدند. تغییر تقویم با اثر بیرونی از gate تأیید عبور می‌کند و payload موقت تقویم رمزنگاری و زمان‌دار است. EWS برای مجموعهٔ تکرارشونده master را resolve می‌کند.

- `dotnet build` → صفر هشدار و خطا. `dotnet test` → ۴۵ موفق، صفر ناموفق.
- در تست تقویم، سه همکار ساختگی و خود کاربر زمان مشترک داشتند. ایجاد، ویرایش، لغو و پاسخ همراه اعلان فقط بعد از تأیید اجرا شدند. پاسخ بدون اعلان مستقیم ثبت شد.
- تست SDK نام و پارامتر و annotations هر ۲۶ ابزار را در HTTP و stdio مقایسه کرد و ۴ پرامپت را دید. فیکسچرهای SOAP مسیرهای نوشتن ایمیل، پیوست و گفتگو، و دستورات تقویم را هم بررسی کردند.
- دعوت و پذیرش واقعی هنوز اجرا نشده‌اند. مرحلهٔ بعد سخت‌سازی و مشاهده‌پذیری است.

## فاز ۶ — سخت‌سازی و مشاهده‌پذیری

- `dotnet build` → صفر هشدار و صفر خطا. `dotnet test` → ۴۶ موفق، صفر ناموفق و صفر ردشده.
- اجرای Coverlet روی تست‌های MCP پوشش خطی Application را ۸۴٫۳۲٪ گزارش کرد (۶۳۵ از ۷۵۳ خط).
- آزمون ۵۰ خوانندهٔ هم‌زمان با SDK رسمی و صندوق‌های ساختگی، صدک ۹۵ را ۳۳۶٫۱ میلی‌ثانیه گزارش کرد. آزمون وجود رخدادهای لاگ را بررسی کرد و نشان داد رمز، توکن، متن، موضوع و آدرس آزمایشی وارد آن‌ها نمی‌شوند.
- تست یکپارچه با SQL Server و Redis کانتینری و WireMock.Net به‌جای Exchange اجرا شد. تست‌های تأیید، سیاست دسترسی، جداسازی کاربر و محتوای تزریق‌شده هم موفق بودند.
- ثبت ممیزی SQL، نگهداری دوره‌ای ممیزی، متریک Prometheus، صادرکننده OpenTelemetry، اتصال اختیاری ELK/Sentry، هدرهای امنیتی و داشبورد نمونه اضافه شدند. ارسال داده به سرویس‌های بیرونی و اعتبارسنجی داشبورد در محیط عملیاتی هنوز باز است. مرحلهٔ بعد بسته‌بندی و مستندات انتشار است.

## فاز ۷ — بستهٔ انتشار و پذیرش محلی

- `dotnet build` و `dotnet build -c Release` → صفر هشدار و صفر خطا. `dotnet test` و `dotnet test --no-build -c Release` → هرکدام ۴۷ موفق، صفر ناموفق و صفر ردشده. `./deploy/verify-coverage.ps1` → پوشش خطی Application برابر ۸۴٫۱۲٪، معادل ۶۴۱ از ۷۶۲ خط.
- SDK رسمی روی HTTP و stdio نام، نوع ورودی، الزام و پیش‌فرض‌های صریح ۲۶ ابزار را با بند ۱۲ سند ابزارها مقایسه کرد. annotations و کشف چهار پرامپت نیز بررسی شدند. شکل‌های تو‌در‌توی همهٔ خروجی‌ها به‌طور جامع با snapshot تأیید نشده‌اند.
- آزمون OAuth با تنظیمات Production، سه گواهی ساختگی، اجرای جداگانهٔ `--migrate`، SQL Server و Redis کانتینری و WireMock موفق شد. آزمون هم‌خوانی issuer در discovery و پاسخ موفق و ناموفق OAuth، PKCE S256، ورود، تمدید توکن، رمزنگاری کلید Data Protection در SQL و جداسازی صندوق‌ها را بررسی کرد.
- `docker build --file deploy/Dockerfile --tag localexchange-mail:local .` برای نسخهٔ اولیهٔ بسته موفق شد. بازسازی از آخرین کد در این محیط با خطای دسترسی Docker به NuGet یا Microsoft Container Registry روبه‌رو شد. برای بررسی آخرین کد، خروجی `dotnet publish -c Release --no-restore` روی همان لایهٔ runtime لینوکس اجرا شد. `./deploy/verify-image.ps1 -Image localexchange-mail:validated-rc` → `linux/amd64` با UID `1654` و NTLM نصب‌شده، liveness برابر ۲۰۰، readiness بدون وابستگی برابر ۵۰۳، metrics روی ۹۰۹۰ برابر ۲۰۰ با `mailmcp_active_users{} 0` و روی ۸۰۸۰ برابر ۴۰۴. شناسهٔ ایمیج آزمون `sha256:c4d0548d6f63dac9ec78ed6c217f82ac3677c3b26a0faf2e54ca43285e85687c` است. ساخت تمیز نسخهٔ قابل انتشار باید در CI تکرار شود.
- اسکن وابستگی روی مجموعهٔ فعلی نسخه‌ها یک‌بار بدون advisory گزارش‌شده تمام شد. اجرای مجدد `./deploy/verify-dependencies.ps1` در این نوبت به‌خاطر خطای TLS در دسترسی به NuGet خروجی ۱ داد. اسکن تازه و موفق در CI هنوز لازم است.
- `kubectl kustomize deploy/k8s` → هفت منبع برنامه. `kubectl kustomize deploy/k8s/jobs` → یک Job مهاجرت. فایل GitHub Actions برای ساخت، تست، پوشش، اسکن مستقیم و گذرا و ساخت و smoke ایمیج آماده است. اجرای Actions منوط به دسترسی مخزن به GitHub است.
- راه‌اندازی، اتصال کلاینت‌ها، ترتیب migration و rollout، بازگشت نسخه و چک‌لیست پذیرش در [README](../README.md) و [Runbook](runbook.md) ثبت شدند. تصمیم‌های انتشار و بدنهٔ خروجی در [ADR 010](decisions/010-release-migrations.md) و [ADR 011](decisions/011-outgoing-content.md) ثبت شدند.

**پذیرش محیط هدف باز است.** kubeconfig مقصد فعالی ندارد و متغیرهای صندوق تست در محیط تنظیم نشده‌اند. smoke واقعی Exchange، سازگاری NTLM با سرور نصب‌شده، ارسال و دعوت تأییدشده، چهار کلاینت واقعی، و مقصدهای مانیتورینگ باید در محیط مجاز بررسی شوند. هیچ استقرار یا push انجام نشده است.

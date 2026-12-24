using System.Globalization;
using System.Reflection;
using FogSoft.Web.Components;
using FogSoft.Web.Infrastructure;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.DataAccess;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.FileProviders;

// Кодовые страницы Windows: выгрузка сетки для эфира (DJin) пишется в windows-1251
// (DJinParam.Encoding). В .NET Framework они встроены, в .NET — только через провайдер.
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

var builder = WebApplication.CreateBuilder(args);

// На проде — служба Windows (Deploy/web-deploy.md): отвечает диспетчеру служб на
// старт и остановку. При обычном запуске (dotnet run, отладчик) ничего не делает.
// Content root у службы — папка приложения: текущий каталог службы System32, и
// хост в этом случае сам берёт AppContext.BaseDirectory.
builder.Services.AddWindowsService();

// Предупреждения и ошибки ASP.NET — в лог приложения (logs/qd2-web.log), см. AspNetLogBridge.
builder.Logging.AddProvider(new AspNetLogBridge());
builder.Logging.AddFilter<AspNetLogBridge>((string?)null, LogLevel.Warning);

// Вход только с компьютеров с сертификатом (раздел ClientCertificate в appsettings.json,
// docs/tasks/web-internet-access.md). Выключено — всё как раньше.
ClientCertificateOptions certificateOptions =
    builder.Configuration.GetSection(ClientCertificateOptions.Section).Get<ClientCertificateOptions>() ?? new();
ClientCertificateGate? certificateGate = certificateOptions.Required
    ? new ClientCertificateGate(certificateOptions, builder.Environment.ContentRootPath)
    : null;
if (certificateGate != null)
{
    builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureHttpsDefaults(https =>
    {
        https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
        https.ClientCertificateValidation = (certificate, _, _) => certificateGate.Check(certificate) != null;
    }));
}
// Задержка после неверных паролей — общая на процесс, а не на вкладку.
builder.Services.AddSingleton(new LoginThrottle(TimeProvider.System));

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// --- Контекст пользователя ---------------------------------------------
// Сеанс живёт столько же, сколько circuit (вкладка браузера). Подробности,
// почему именно так, — в комментарии к CircuitServicesAccessor.
builder.Services.AddScoped<UserSession>();
// Scoped — то есть свой на circuit: диалог одного пользователя не должен
// быть виден другому.
builder.Services.AddScoped<DialogService>();
// Карточку объекта показывают двое — журнал и кнопка «Создать» у objectPicker,
// поэтому цикл «показать → проверить → сохранить» вынесен в общий сервис.
builder.Services.AddScoped<PassportDialog>();
// Именованные паспорта (iPassport) — «Добавить тариф массово», «Изменить похожие
// тарифы» и подобные формы без своей сущности. См. NamedPassportDialog.
builder.Services.AddScoped<NamedPassportDialog>();
// Действия над объектами (замена контекстного меню десктопа) и само
// всплывающее меню — тоже свои на circuit, как диалоги.
builder.Services.AddScoped<TableDialog>();
// Интервал дат (аналог FrmDateSelector) и долгая операция с прогрессом (аналог
// ProgressForm) — генерация и удаление рекламных окон.
builder.Services.AddScoped<PeriodDialog>();
builder.Services.AddScoped<ProgressDialog>();
// Сохранение файлов на компьютер пользователя диалогом браузера (выгрузка сеток для эфира).
builder.Services.AddScoped<FileSaver>();
// Проигрыватель роликов: один на circuit, зовут журналы и действия строк. См. RollerPlayer.
builder.Services.AddScoped<RollerPlayback>();
builder.Services.AddScoped<ObjectActions>();
builder.Services.AddScoped<AdminCommands>();
builder.Services.AddScoped<ActionMenuService>();
// Курсор ожидания на время долгой загрузки — тоже свой на circuit.
builder.Services.AddScoped<BusyService>();
builder.Services.AddSingleton<CircuitServicesAccessor>();
builder.Services.AddScoped<CircuitHandler, CircuitServicesHandler>();
// Кэш метаданных сущностей — тоже на circuit, и это вопрос не скорости, а прав:
// в метаданные вшито dbo.IsActionEnabled(@userID, …), см. WebEntityCache.
builder.Services.AddScoped<CircuitEntityCacheState>();
// Меню пользователя и вытекающий из него доступ к экранам — тоже на circuit.
builder.Services.AddScoped<MenuAccess>();
// Применённый отбор экранов — на время сеанса, см. FilterMemory.
builder.Services.AddScoped<FilterMemory>();
// Цвета рядов и «скрыть диаграмму» в статистике — на время сеанса, см. ChartMemory.
builder.Services.AddScoped<ChartMemory>();
// Последнее размещение на странице акции («Рекламные окна» или «Модули», одна запись на акцию) — для «Отменить последнее», см. PlacementUndo.
builder.Services.AddScoped<PlacementUndo>();
// Строки «Показать модули» вкладки «Модули» и созданные ею кампании — на время сеанса, см. ModuleRowsMemory.
builder.Services.AddScoped<ModuleRowsMemory>();
// Расчёт «Калькулятора цены» (параметры, правки, отметки) — на время сеанса, см. PriceCalculatorMemory.
builder.Services.AddScoped<PriceCalculatorMemory>();

var app = builder.Build();

// --- Инициализация ядра -------------------------------------------------
// log4net: на .NET Core секция app.config не читается, конфигурация грузится
// явно из файла. Формат строки и путь к логу те же, что у десктопа.
log4net.Config.XmlConfigurator.Configure(
    log4net.LogManager.GetRepository(Assembly.GetEntryAssembly()),
    new FileInfo(Path.Combine(AppContext.BaseDirectory, "log4net.config")));

certificateGate?.CheckConfiguration();

// Метаданные называют сборку доменных классов "Merlin" (это Merlin.exe,
// десктоп). В вебе те же классы лежат в FogSoft.Core — заявляем соответствие,
// иначе Entity.CreateObject не поднимет класс сущности. Регистрировать нужно
// до первого обращения к метаданным.
DomainAssemblyResolver.Register();

// Подстановка хранилища пользователя — тот самый шов из этапа 0.2.
// С этого момента весь код ядра, спрашивающий SecurityManager.LoggedUser,
// получает пользователя текущего circuit, а не общего на всех.
SecurityManager.SetLoggedUserStorage(
    new WebLoggedUserStorage(app.Services.GetRequiredService<CircuitServicesAccessor>()));

// Тот же шов, но для кэша сущностей. Без него проверка прав ниже читала бы
// права первого вошедшего в процесс пользователя: EntityInfoRetrieve снимает
// метаданные под конкретный @userID, а кэш в ядре — статический.
EntityManager.SetEntityCache(
    new WebEntityCache(app.Services.GetRequiredService<CircuitServicesAccessor>()));

// Формат дат, чисел и валюта — одни на всю установку (App.config, Culture), не
// зависят ни от ОС сервера, ни от языка пользователя. Язык интерфейса — отдельно,
// в сеансе пользователя: docs/tasks/web-i18n.md.
CultureInfo culture = CultureInfo.GetCultureInfo(
    System.Configuration.ConfigurationManager.AppSettings["Culture"] is { Length: > 0 } name ? name : "ru-RU");
CultureInfo.DefaultThreadCurrentCulture = culture;
CultureInfo.DefaultThreadCurrentUICulture = culture;
WebLanguage.PseudoEnabled = app.Environment.IsDevelopment();
var translator = new WebTranslator(app.Services.GetRequiredService<CircuitServicesAccessor>());
Tr.SetTranslator(translator);
// Тот же язык — процедурам с параметром @languageCode (подписи, которые собирает SQL).
DataAccessor.SetLanguageCodeProvider(() => translator.Current);

// Права на действия начинают проверяться на исполнении, а не только гасить
// кнопки, как в десктопе: в вебе адрес вызывается напрямую, минуя меню.
// docs/tasks/web-migration.md, раздел 7 п.1.
DataAccessor.SetActionAuthorization(new WebActionAuthorization());

// Configure the HTTP request pipeline.
// Раньше всего остального: без принятого сертификата не отдаётся ничего, включая статику.
ClientConnection.Use(app, certificateGate);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

// Справка веера (В-15): файл заказчика Client/Help/veer.html из папки Help рядом с exe (FogSoft.Web.csproj).
// Без папки (неполный пакет на сервере) веб работает, кнопка «Справка» отвечает 404.
string helpFolder = Path.Combine(AppContext.BaseDirectory, "Help");
if (Directory.Exists(helpFolder))
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(helpFolder),
        RequestPath = "/help",
        // Адрес без отпечатка: без no-cache браузер днями показывал бы прежнюю справку после замены файла.
        OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
    });

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

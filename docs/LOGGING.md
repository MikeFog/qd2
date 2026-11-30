# Логирование в qd2

## Стек

- **log4net** — единственный логер в проекте
- Конфигурация: `Client\app.config`, секция `<log4net>`
- Лог-файл: `logs/qd2.log` (RollingFileAppender, 5 МБ × 5 файлов)
- Веб (`FogSoft.Web/log4net.config`): `logs/qd2-web.log` — отдельное имя, чтобы копии логов не путались
- Веб: предупреждения и ошибки самого ASP.NET (`Warning` и выше, в том числе необработанные исключения Blazor и отказ запуска в `app.Run()`) пишет в тот же файл `Infrastructure/AspNetLogBridge.cs`; такая запись начинается с имени класса (`Microsoft.…: …`). Не попадает то, что случилось до настройки log4net в `Program.cs` (в том числе при `builder.Build()`), и исключения, брошенные мимо `ILogger`
- Формат строки: `2026-06-05 14:32:01.123 INFO  [1] [user] [cid] - сообщение`

## Уровни (root по умолчанию)

| Уровень | Когда пишется | Примеры |
|---------|--------------|---------|
| `INFO`  | Всегда (root = Info) | Итог генерации по шаблону, медленные SP |
| `DEBUG` | Только если логгер явно выставлен в Debug | Время C#-операций (OperationScope), DAL-детали |
| `WARN`  | Всегда | Нарушение ограничения SQL (`547`/`2627`/`2601`); отказ по бизнес-правилу (`RAISERROR('Ключ', 16, 1)`) |
| `ERROR` | Всегда | Необработанные исключения, таймауты, дедлоки, `InternalError`/`TransactionError` |

## Два слоя измерения времени

### Слой 1 — SQL (готов, всегда активен)

Класс: `FogSoft.WinForm\DataAccess\DbExecutionScope.cs`  
Логгер: `FogSoft.WinForm.DataAccess.DbExecutionScope`  
Уровень: `INFO`  
Порог: `StoredProcExecutionTimeThresholdMS` из `app.config` (сейчас `1` мс — пишет всё)

Покрытие: каждый вызов `DataAccessor.LoadDataSet` / `ExecuteNonQuery` / `ExecuteScalar` / `DoAction`.  
Пример записи — воспроизводимый скрипт вызова, который можно скопировать в SSMS:
```
INFO  - EXEC	[dbo].[stat_Balance]
		@theDate = N'20.08.2026 00:00:00'  ,
		@IsGroupByAgency = 1  ,
		@loggedUserID = 3  
 5419ms timeout=1800 rows=513
```

Скрипт строится в `DataAccessor.BuildExecScript` **до** обращения к SQL, поэтому пишется и при
ошибке, и при таймауте. `rows=` появляется только у успешных вызовов. У `OUTPUT`-параметров
в скрипт попадает имя параметра, у `INPUT`/`INPUT OUTPUT` — входное значение (не результат).

Если в строке вместо `EXEC ...` стоит голое имя процедуры — значит вызов идёт мимо
`SetExecScript`; это дефект, а не режим работы.

Чтобы видеть только медленные SP, поставить порог:
```xml
<add key="StoredProcExecutionTimeThresholdMS" value="1000" />
```

---

### Слой 2 — C#-операции (добавлен 2026-06-05)

Класс: `FogSoft.WinForm\Classes\OperationScope.cs`  
Логгер: `FogSoft.WinForm.Classes.OperationScope`  
Уровень: `DEBUG` — **по умолчанию не пишется**

Покрытие — точки входа в бизнес-операции:

| Метод | Что измеряет |
|-------|-------------|
| `RollerIssuesGrid3.AddIssue` | Линейный клик: BeginTx → IssueIUD → Recalculate → CommitTx → RefreshSingleCell |
| `TariffWithRangeGrid.AddIssuesRange` | Веерный клик: AddRangeIssues → (опц.) Recalculate |
| `TariffWithRangeGrid.AddIssuesRangeTimePeriod` | Веерный TimePeriod-слот: фильтр слотов + N × AddIssuesRange |

Пример записи:
```
DEBUG - AddIssue date=2026-06-10 09:00 143ms
DEBUG - AddIssuesRange date=2026-06-10 09:00 recalc=True 95ms
DEBUG - AddIssuesRangeTimePeriod date=2026-06-10 q=0/2p/1np 312ms
```

---

### Слой 2b — итоговое время генерации по шаблону

Класс: `FrmGenerator`  
Логгер: `Merlin.Forms.FrmGenerator`  
Уровень: `INFO` — **пишется всегда**

```
INFO  - Generate completed in 4821ms success=42 fail=0
```

Записывается в `finally` после полного прохода шаблона, до `RecalculateAction`.

---

## Как включить OperationScope.Debug

В `app.config`, внутри секции `<log4net>`:

```xml
<!-- Детальное время C#-операций (включать при профилировании) -->
<logger name="FogSoft.WinForm.Classes.OperationScope">
  <level value="DEBUG" />
</logger>
```

После этого в лог будут попадать все `OperationScope` записи без какого-либо порога.

## Как добавить логирование в новый метод

Паттерн полностью аналогичен `DbExecutionScope`:

```csharp
// 1. Поле класса (один раз)
private static readonly ILog Log = LogManager.GetLogger(typeof(МойКласс));

// 2. Оборачиваем метод
using (OperationScope.Start("ИмяОперации param=значение"))
{
    // ... тело метода
    return result;  // return внутри using работает корректно
}
```

Для одиночных `Log.Info` без измерения времени — просто:
```csharp
Log.Info($"Сообщение {переменная}");
```

## Диагностика ошибки SQL: что искать в логе

Одна ошибка процедуры даёт **четыре записи подряд**, и параметры вызова лежат не там,
где их обычно ищут.

```
INFO  - EXEC	[dbo].[stat_Balance]          ← 1. скрипт вызова + время (DbExecutionScope)
		@IsGroupByAgency = 1  ...
 39534ms timeout=1800
ERROR - Ошибка в процедуре stat_Balance      ← 2. имя процедуры
ERROR - System.Data.SqlClient.SqlException…  ← 3. текст ошибки + стек (~50 строк)
ERROR - {HelpLink.ProdName=…, Parameter: theDate=…, Parameter: IsGroupByAgency=True, …}
                                             ← 4. параметры, одной длинной строкой
```

Записи 2–4 пишет `ErrorManager.PublishError` ([ErrorManager.cs](../FogSoft.WinForm/Classes/ErrorManager.cs)).
Практические особенности:

- **Запись 4 легко пропустить.** Она отделена от заголовка полусотней строк стека, а параметры
  идут после мусора `HelpLink.*` от SQL Server. Это `Log.Error(ex.Data)`; log4net рендерит
  `IDictionary` как `{ключ=значение, …}`. Ищи по подстроке `Parameter: `.
- **Параметры здесь — прикладные, а не SQL-ные.** В `ex.Data` их кладёт `DataAccessor` из
  входного словаря (`entityid`, `actionname`, имена без `@`), а в записи 1 — реальные
  `SqlParameter` после `AssignSqlParameters`. Для воспроизведения бери запись 1.
- **`SqlException.Procedure` пуст**, если ошибка возникла внутри `sp_executesql`
  (динамический SQL) — имя процедуры тогда берётся из `ex.Data["Procedure"]`, который
  проставляет `DataAccessor`. Если и его нет, в записи 2 будет `<неизвестна>` — значит вызов
  шёл мимо `DataAccessor`.

Ошибки нарушения ограничений (`547`, `2627`, `2601`) показываются пользователю через
`MessageAccessor` и дальше не всплывают, но `ErrorManager.PublishError` пишет по ним
запись уровня `WARN` (имя процедуры, текст ошибки и `ex.Data` с прикладными параметрами).
Если сам показ сообщения упал — добавляются обычные `ERROR`-записи.

### Отказ по бизнес-правилу (`RAISERROR('Ключ', 16, 1)`)

`IssueIUD`, `hlp_IssueVerify`, `ModuleIssueIUD` и т.п. отклоняют действие пользователя
через `RAISERROR` с ключом-сообщением (`WindowOverflow`, `DeadLineViolation`,
`TimeBonusExceed`, …), который есть в таблице `iMessage`. UI это ловит и просто
показывает пользователю (`ErrorManager.PublishError` такие не логирует).

`DataAccessor.ExecuteNonQuery` для таких отказов пишет **одну строку `WARN`** без стека
и без `execScript`:
```
WARN  - Отклонено бизнес-правилом. Процедура: IssueIUD — WindowOverflow
```
Признак (`DataAccessor.IsHandledBusinessMessage`): `SqlException.Number == 50000`,
`Class == 16`, ключ есть в `MessageAccessor`. Исключения — `InternalError` и
`TransactionError` (`_businessMessagesKeptAsError`): они в `iMessage` есть, но означают
реальный сбой, поэтому остаются `ERROR` со стеком и `execScript`.

Второе исключение в сторону WARN — дубль кампании в акции: `2627`/`2601` по индексу `UIX_Campaign`
(`CampaignIUD` не проверяет его сам, а `ActionOnMassmedia.AddCampaigns` показывает пользователю
текст `iMessage.UIX_Campaign`), если ключ есть в `MessageAccessor`. Остальные нарушения
ограничений — по-прежнему `ERROR`.

Настоящие ошибки IUD-процедуры (таймаут, дедлок, нарушение ограничения, необработанное
исключение внутри SP) по-прежнему пишутся как `ERROR`:
```
ERROR - ExecuteNonQuery failed. Procedure: IssueIUD
        EXEC	[dbo].[IssueIUD] @issueID = NULL OUTPUT, ...       ← execScript
        System.Data.SqlClient.SqlException ...                    ← текст + стек
```

### Ошибки чтения (`LoadDataSet`)

`DataAccessor.LoadDataSet` логирует ошибку по тем же правилам (`WARN` для бизнес-отказа,
иначе `ERROR` с `execScript` и стеком), только с префиксом `LoadDataSet failed.`:
```
ERROR - LoadDataSet failed. Procedure: rpt_GenericBill
        EXEC	[dbo].[rpt_GenericBill] @actionId = 186260, ...    ← execScript
        System.Data.SqlClient.SqlException ...                    ← текст + стек
```
Логирование сделано **в самом DAL**, потому что до `ErrorManager.PublishError` исключение
чтения доходит не всегда. Пример: данные отчёта грузятся внутри обработчика события
Crystal Reports `InitReport` (`GenericReport`), и движок гасит исключение — приложение
продолжает работать, а в логе остаётся только INFO-строка `DbExecutionScope` **без
`rows=`**. Отсутствие `rows=` у чтения — сам по себе признак упавшего вызова.

Побочный эффект: ошибка чтения, которая всё-таки доходит до UI, пишется дважды — из DAL
и из `ErrorManager.PublishError`. Это осознанный размен: у `ExecuteNonQuery` так же.

## Существующие логгеры в проекте

| Логгер | Файл | Уровень |
|--------|------|---------|
| `FogSoft.WinForm.DataAccess.DbExecutionScope` | DbExecutionScope.cs | INFO (с порогом) |
| `FogSoft.WinForm.Classes.ErrorManager` | ErrorManager.cs | ERROR |
| `FogSoft.WinForm.Classes.ConfigurationUtil` | ConfigurationUtil.cs | ERROR |
| `Merlin.Forms.FrmGenerator` | FrmGenerator.cs | INFO |
| `FogSoft.WinForm.Classes.OperationScope` | OperationScope.cs | DEBUG (выключен) |
| `Merlin.Forms.GridReport.*` | GridReportCreator.cs | INFO |
| `DAL` | (конфиг app.config) | DEBUG — особый логгер |

## Файлы

```
Client\
  app.config                 — log4net конфигурация
FogSoft.WinForm\
  DataAccess\
    DbExecutionScope.cs      — SQL-layer timing scope
    DataAccessor.cs          — BuildExecScript, наполнение ex.Data при ошибке
  Classes\
    ErrorManager.cs          — разбор SqlException, три ERROR-записи
    ConfigurationUtil.cs     — StoredProcExecutionTimeThresholdMS
    OperationScope.cs        — C#-layer timing scope
logs\
  qd2.log                    — текущий лог (в папке рядом с exe)
  qd2.log.1 … qd2.log.5     — ротированные копии
  qd2-web.log (+ .1 … .5)   — то же у веба
FogSoft.Web\
  log4net.config             — log4net конфигурация веба
  Infrastructure\AspNetLogBridge.cs — предупреждения и ошибки ASP.NET в тот же лог
```

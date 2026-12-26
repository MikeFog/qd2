# Кандидаты на улучшение

Здесь фиксируются наблюдения, которые **не являются ошибками**, но заслуживают внимания при рефакторинге или оптимизации.
Каждый пункт содержит: область, суть, обоснование, указатели на код.

Для настоящих багов (не улучшений) — отдельные файлы в `docs/tasks/`, ссылка здесь как указатель:

- [Попутные дефекты и задачи на потом](tasks/side-defects.md) — найденные по ходу других работ и отложенные: замена ролика обнуляет цену спонсорского выпуска, журнал удалённых при удалении акции, генерация по шаблону без BEGIN, дни недели в тарифе, гонка `MessageAccessor` в вебе, НДС 2027 и др.; с текстами заданий для отдельных сессий
- [Веб: новый объект отправлял в процедуру только тронутые поля](tasks/web-passport-new-object-fields.md) — «Добавить тариф» в вебе не работало никогда (NULL в duration_total); дефект движка карточки, а не тарифа; найдено и исправлено 22.09.2026, остались два вопроса владельцу.
- [`stat_VolumesByPaymentTypes` падает на акциях дороже ~1 млн ₽](tasks/stat-volumes-by-payment-types-overflow.md) — переполнение `decimal(8,2)` при `@groupByPaymentType = 0`; найдено 11.09.2026, исправлено 19.10.2026 (`Deploy/57`, не на проде).

---

## UI / Performance

### [RANGE-01] Полный RefreshGrid() после каждого клика в веерном гриде

**Область:** `TariffWithRangeGrid` / веерное размещение  
**Суть:** После добавления выпуска вызывается `RefreshGrid()` — полный перезаброс грида из БД (`TariffWindowWithRange`). В линейном сценарии (`RollerIssuesGrid3`) обновляется только одна ячейка (`RefreshSingleCell`).  
**Почему важно:** При большом числе радиостанций в акции или широком диапазоне дат полный перечёт блокирует UI-поток на каждый клик.  
**Где смотреть:**
- `Client\Controls\TariffWithRangeGrid.cs` — метод `AddIssuesRange(DataGridViewCell)`, строка `RefreshGrid()`
- `Client\Controls\RollerIssuesGrid3.cs` — метод `RefreshSingleCell` (образец точечного обновления)
- `ArtvisDB\dbo\Stored Procedures\TariffWindowWithRange.sql` — SP, которую вызывает `populateGrid`

**Возможное направление:** После `AddRangeIssues` перечитывать только затронутую ячейку (строку/колонку), аналогично `RefreshSingleCell` в линейном сценарии.

---

### [UI-02] ~290 мс на клик добавления выпуска уходит в перебиндинг двух SmartGrid деталей окна

**Область:** `CampaignForm.ShowWindowIssues` / `TariffGrid.FireCellClicked`
**Суть:** После оптимизаций ветки `feature/recalc-join-fix` тёплый клик добавления выпуска в простой линейной акции = ~335 мс, из которых SQL-часть (`IssueIUD` + `ActionRecalculate` + `Campaigns` + `WindowIssuesRetrieve`) — суммарно ~40 мс, а `CampaignStatusChanged` после фикса `ReloadData` — ~25 мс. Оставшиеся ~290 мс — чисто клиентский рендеринг в `FireCellClicked`:
- `grdIssues.Clear()` + `grdCurrentCampaignIssues.Clear()` + пересоздание `Entity` (Clone) + перебиндинг двух `SmartGrid` в `ShowWindowIssues`;
- два подряд `Application.DoEvents()` — в `TariffGrid.FireCellClicked` и в `CampaignForm.grid_CellClicked` — прокачивают всю очередь перерисовки грида;
- в логе видно окном ~260 мс между закрытием `UpdateDB` и первым `WindowIssuesRetrieve`, где нет ни одного вызова БД.

**Почему важно:** Это теперь доминирующая доля клика. При этом окно деталей часто даже не смотрят во время расстановки. Дешёвых и безрисковых вариантов нет — правка лезет в биндинг `SmartGrid` и в порядок `DoEvents`.
**Где смотреть:**
- `Client\Controls\TariffGrid.cs` — `FireCellClicked` (стр. ~463), `GetCell(ITariffWindow)` — O(строк×колонок) скан
- `Client\Forms\CampaignForm.cs` — `grid_CellClicked` (стр. ~491), `ShowWindowIssues` (стр. ~551)

**Возможное направление:** (а) не перестраивать `grdIssues`/`grdCurrentCampaignIssues` на каждый клик добавления, а только когда пользователь реально смотрит панель деталей / по отдельному действию; (б) убрать лишний `Application.DoEvents()`; (в) кэшировать клонированные `Entity`. Браться только если заказчик после отгрузки `feature/recalc-join-fix` всё ещё жалуется на отклик расстановки.

---

### [UI-03] Комбо-модули: ~2 с клиентского рендеринга после каждой операции в гриде

**Область:** `ComboModuleGrid` / форма размещения комбо-модулями
**Суть:** Замер 30.08.2026 на восстановленном проде (лог sveta): один клик добавления модульного выпуска в комбо-модулях = ~2 с, из которых SQL — <150 мс (`ModuleIssueIUD` + `ActionRecalculate` 20–30 мс после join-фикса + `Actions1` + `IsModuleExist` + `CampaignIUD`). Оставшиеся ~1,9 с — окно в логе без единого вызова БД между `Actions1` и следующим `ComboModuleFreeTimeRetrieve`. После каждой операции (и просто навигации по гриду) форма перечитывает три источника — `ComboModuleContentRetrieve` + `ComboModuleFreeTimeRetrieve` + `ComboModuleIssuesRetrieve` — и полностью перестраивает грид на клиенте. Те же ~2 с повторяются на каждом шаге.
**Состояние на 17.10.2026:** источников на каждое обновление теперь два — `ComboModuleIssuesRetrieve` (строки грида с Д-7 форма строит из выпусков и кампаний акции, те же выпуски идут в панель и счётчик без второго чтения: `ComboModulePlacementForm.cs:326-401`, `:1312-1321`) и `ComboModuleFreeTimeRetrieve` (`ComboModuleGrid.cs:454`); состав комбо-модуля читается один раз за открытие формы (`ComboModulePlacementForm.cs:303-311`), кампании акции (`Campaigns`) — после создания или удаления кампании. Полная перестройка грида на каждое обновление и листание (П-14 в `docs/tariffgrid.md`) и `_action.Refresh()` в `ShowStatistics` (`:1357`) остались.
**Почему важно:** Комбо-модули — активная зона разработки, и это ощущается как «тормозит» даже сейчас, когда SQL уже дешёвый. Родственно [RANGE-01] и [UI-02]: узкое место — полная клиентская перестройка грида вместо точечного обновления.
**Где смотреть:**
- `Client\Controls\ComboModuleGrid.cs` — `OnGridCellClick` (стр. ~792), путь обновления после `ModuleIssueIUD`
- SP `ComboModuleFreeTimeRetrieve` — отдельно кандидат [SQL-02] (до 21 с в пике 29.08.2026), но в этом замере <100 мс; ускорена `Deploy/50` (см. [SQL-02])
- `Client\Classes` — где `campaign.Action.Refresh()` (`Actions1`) зовётся по каждому модульному выпуску (аналог убранного в `RollerIssuesGrid3.UpdateDB`)

**Возможное направление:** после добавления/удаления одного модульного выпуска обновлять только затронутую ячейку/строку, а полный `ComboModule*Retrieve` + перестройку грида делать один раз в конце пакетной операции и при явной смене контекста. Убрать пер-элементный `campaign.Action.Refresh()`. Браться после отгрузки join-фикса, если жалобы на отклик комбо-модулей останутся.

---

### [UI-04] После удаления объекта дерево перечитывается из БД (`RebuildCurrentNode`), хотя узел уже убран

**Область:** `SmartGrid.OnObjectDeleted` / `SmartGrid.DeleteSelectedObjects` (хвост `RunSingleDeleteTail`) / `TreeView2.RebuildTree`
**Суть:** Когда слева дерево, а справа `SmartGrid` с содержимым раскрытого узла, удаление объекта делает подряд два независимых действия над деревом. Первое: `ObjectDeleted` -> `TreeView2.OnGridObjectDeleted` -> `DeleteNode` убирает узел из дерева в памяти (поиск по `PresentationObject.Equals`, то есть по ID и `Entity.Id`) и чистит кэш родителя. Второе: `RebuildCurrentNode` -> `TreeView2.RebuildTree` вызывает `CurrentObject.Refresh()` (запрос к БД), сворачивает узел, очищает детей и кэш контейнера, заново загружает содержимое из БД и разворачивает узел обратно с сохранением раскрытых веток. Получается, что узел удалён дважды: сначала «по-честному», потом перечитыванием всего.
**Почему важно:** Объект уже удалён процедурой в БД, ошибки не пришло — состояние известно, перепроверять его перечитыванием не нужно. Это лишние обращения к БД на каждое удаление, а на проде уже бывают дедлоки (см. память по дедлокам): чем меньше лишних чтений рядом с записью, тем лучше. Предположительная история: `RebuildCurrentNode` когда-то добавили как «перечитать всё из базы, чтобы точно построилось верно», когда не удавалось корректно обновить дерево точечно (владелец кода, 20.09.2026). Единственное, что `RebuildTree` делает сверх `DeleteNode` — перечитывает самого родителя (`CurrentObject.Refresh()`), т. е. обновляет его агрегаты (счётчики, суммы), если они есть; какие именно родители от этого зависят — не проверено.
**Где смотреть:**
- `FogSoft.WinForm\Controls\SmartGrid.cs` — `OnObjectDeleted` (одиночный путь: `DeleteRow` с событием, `RefreshDependantGrid`, `RebuildCurrentNode`), `RunSingleDeleteTail` (массовый путь по флагу `iEntity.isMassDeleteAllowed` повторяет то же самое: `ObjectDeleted` по каждому, затем один раз `RefreshDependantGrid` и `RebuildCurrentNode`)
- `FogSoft.WinForm\Controls\TreeView2.cs` — `DependantGrid` (подписки), `OnGridObjectDeleted`/`DeleteNode`/`FindNode`, `RebuildTree(PresentationObject)`
- аналогичные пары есть и в `OnObjectChanged` (`UpdateRow` + `RefreshDependantGrid` + `RebuildCurrentNode`)

**Возможное направление:** Убрать `RebuildCurrentNode` из пути удаления, оставив точечное `DeleteNode` (плюс `ClearCache` родителя, он уже есть). Если у каких-то родителей агрегаты в дереве действительно зависят от детей — обновлять их точечно и только для этих сущностей (например, флаг или переопределение), а не перечитывать весь узел на каждое удаление. `RefreshDependantGrid` тоже перечитывает содержимое из БД и тоже стоит проверить: в гриде строка уже удалена через `DeleteRow`. Перед изменением проверить на форме «дерево + грид» с раскрытым узлом: одиночное и массовое удаление, состав узлов, счётчики родителя, раскрытость веток. Меняет общий код всех ExplorerForm/MasterDetailForm, поэтому — отдельной задачей.

---

## C# / Domain

### [ISSUE-01] ModuleIssue переопределяет Delete(), но не Delete(bool) — теряется пересчёт акции

**Область:** `Merlin.Classes.ModuleIssue`, `FogSoft.WinForm.Classes.PresentationObject`  
**Суть:** В `PresentationObject` два разных виртуальных метода удаления: `Delete()` и `Delete(bool silenceFlag)`. `Delete()` просто зовёт `Delete(false)`, то есть переопределение одного из них **не** влияет на другой. `ModuleIssue` переопределяет только `Delete()` — и именно там после удаления пересчитывает акцию (`campaign.Action.Recalculate()`).  
**Почему важно:** Пересчёт выполняется только на путях, которые зовут `Delete()` без параметров — это удаление через контекстное меню (`PresentationObject.DoAction` → `case Delete: Delete();`). А `SmartGrid.DeleteSelectedObjects` и любой код массового удаления зовут `Delete(true)` — там пересчёта нет, и суммы акции остаются старыми, пока её не пересчитает кто-то ещё. Симптом: удалил выпуски по Delete — стоимость акции не изменилась. В форме размещения комбо-модулями это обошли явным вызовом `_action.Recalculate()` в общем хвосте удаления (как это давно делает `CampaignForm.ProcessCurrentCampaignIssuesDelete`), но сама ловушка осталась и может выстрелить в других местах, работающих с `ModuleIssue`.  
**Где смотреть:**
- `FogSoft.WinForm\Classes\PresentationObject.cs` — `Delete()` и `Delete(bool)`, `DoAction` (ветка `EntityActions.Delete`)
- `Client\Classes\ModuleIssue.cs` — `override bool Delete()` с пересчётом
- `FogSoft.WinForm\Controls\SmartGrid.cs` — `DeleteSelectedObjects` (зовёт `Delete(true)`), `DeleteCurrentObject` (зовёт `DoAction`)
- `Client\Forms\CreateActionMaster\ComboModulePlacementForm.cs` — `AfterIssuesDeleted` как пример обхода

**Возможное направление:** Перенести пересчёт из `Delete()` в `Delete(bool)` — тогда он отработает на всех путях, потому что `Delete()` делегирует туда же. Изменение затрагивает все экраны модульных кампаний, поэтому требует проверки, не появится ли двойной пересчёт там, где вызывающий код уже пересчитывает акцию сам.

---

### [ISSUE-02] `ReloadData()` обходит переопределения `Refresh()` — развилка в сбросе кэшей дочерних объектов

**Область:** `FogSoft.WinForm.Classes.PresentationObject`
**Суть:** `ReloadData()` (добавлен в ветке `feature/recalc-join-fix` для перезагрузки объекта без `ObjectChanged`) зовёт **приватный** `Refresh(InterfaceObjects, bool notify)`, минуя `public virtual bool Refresh()`. А `Refresh()` переопределяют семь классов, и все — чтобы сбросить кэш дочерних объектов: `ActionOnMassmedia` (`user`), `ModuleIssue` (`_roller`), `ModulePricelist`, `PackModuleIssue`, `PackModulePricelist`, `StudioOrder`, `StudioOrderAction`. Для этих типов `ReloadData()` перезагрузит строку данных, но оставит протухший кэш — тихая ошибка.
**Почему важно:** Сейчас не стреляет (`Campaign` не переопределяет `Refresh()`, единственный вызыватель — `CampaignForm.CampaignStatusChanged`). Но это публичный метод базового класса фреймворка, и его позовут для других типов. Doc-комментарий сейчас предупреждает словами — этого мало.
**Где смотреть:**
- `FogSoft.WinForm\Classes\PresentationObject.cs` — `ReloadData()`, приватный `Refresh(InterfaceObjects, bool)`, `public virtual bool Refresh()`
- семь `override bool Refresh()` (grep по решению)

**Возможное направление:** Вынести сброс кэшей в `protected virtual void OnDataReloaded()`, вызывать его из общего приватного `Refresh` после `Init(...)`, а семь переопределений `Refresh()` заменить на переопределения этого хука. Тогда `ReloadData()` и `Refresh()` идут через одну точку сброса, развилки нет. Проверить, что ни одно из семи переопределений не делает в `Refresh()` ничего, кроме сброса кэша + `base.Refresh()`.

---

### [GRANT-01] Режим «грантор» не использовался ни в одной базе — кандидат на удаление целиком

**Область:** `CampaignForm` (кнопка `toolStripButtonGrantor`, свойство `Grantor`), `Utils.AskConfirmation` / `FrmConfirmation`, гриды (`IRollerGrid.Grantor`), SQL-параметр `@grantorID`
**Суть:** режим позволяет менеджеру работать с выпусками под правами грантора или администратора (тот вводит свой логин и пароль): `AskConfirmation` → `Grantor` → `grantorID` в `IssueIUD` / `ModuleIssueIUD` / `PackModuleIssueID` / `AddRangeIssues` / `MasterIssueDelete`; `hlp_GetMainUserCredentials` берёт права (`isAdmin`, `rightToGoBack`, `rightForMinus`) у грантора; выпуск хранит `Issue.grantorID`; `ActionActivate` смотрит `fn_IsRightForMinus(i.grantorID)`. Журнал `ConfirmationHistory` удалён 2026-09-20 (ветка `cleanup/confirmation-history`); след «кто подтвердил» остался только в `Issue.grantorID` самого выпуска.
**Данные** (копии ArtvisDev, Artvis, Artvis2, Belgorod, Tumen на 2026-09-20): `Issue.grantorID IS NOT NULL` — **0 выпусков из ~10,5 млн** (3,44 / 3,39 / 3,39 / 3,39 / 0,27 млн). Это вся история, а не месячное окно `DeleteHistory`. Значит, режим не использовался никогда или не пережил ни один выпуск. При этом 4 из 40 активных пользователей ArtvisDev помечены `isGrantor = 1`.
**Живой остаток — это другая ветка «подтверждения»:** `ManagerDiscountForm.cs:132` зовёт `AskConfirmation`, чтобы администратор авторизовал скидку сверх лимита (`ActionForm.cs:303` → `SetFinalPrice(..., grantor, reasonId)`). Её судьба решается отдельно; решение 2026-08-21 — в веб не переносится (`docs/tasks/web-migration-dialogs.md`, §8 п.1).
**Почему важно:** веб режима не получит, то есть это функция десктопа, которой в вебе не будет. Параметр `@grantorID` и логика прав грантора лежат в самых горячих процедурах выпусков. Это мёртвая (по данным) ветка в критичном коде.
**Где смотреть:**
- C#: `Client\Forms\CampaignForm.cs` (~стр. 1336, 1654–1665), `Client\Classes\Utils.WinForms.cs` (`AskConfirmation`), `Client\Forms\FrmConfirmation.cs`, `Client\Controls\{IRollerGrid,RollerIssuesGrid3,PackModuleGrid,TariffWithRangeGrid}.cs`, `Client\Classes\Campaign.cs`, `FogSoft.WinForm\Classes\SecurityManager.cs` (`IsGrantor`)
- SQL: `hlp_GetMainUserCredentials`, `IssueIUD`, `ModuleIssueIUD`, `PackModuleIssueID`, `AddRangeIssues`, `MasterIssueDelete`, `ActionActivate`, `CampaignImportGrammofon`, `CampaignImportMediaPlus`, `GetUserData`, `UserIUD`, `vUser`, `f_IsGrantor`, колонки `User.isGrantor` и `Issue.grantorID` (с FK)

**Возможное направление:** решение владельца продукта — режим не нужен. Тогда убрать кнопку и `Grantor` в гридах, `@grantorID` из процедур выпусков и импорта, ветку грантора в `hlp_GetMainUserCredentials`, `f_IsGrantor`/`isGrantor`, затем колонку `Issue.grantorID`; `AskConfirmation` для скидок оставить или убрать отдельным решением. Технически дёшево, но задевает горячие процедуры: делать по образцу `cleanup/*` (скрипт правит процедуры из `OBJECT_DEFINITION`, а не из репозитория) и проверять на ArtvisDev и Belgorod. Перед этим стоит спросить у пользователей с `isGrantor = 1`, не нужна ли им эта возможность.

---

### [ENTITY-01] `EntityCampaign.Equals` считает равными пять разных сущностей кампаний

**Область:** `Client\Classes\EntityCampaign.cs`, `FogSoft.WinForm\Controls\SmartGrid.cs` (`IsAllowedEntity`)
**Суть:** `Equals` переопределён так, что любая сущность-кампания (78, 91, 92, 93; 171 тоже `EntityCampaign`, но в списке id её нет) равна любой другой. `GetHashCode` остался базовым, так что контракт нарушен: «равные» объекты дают разные хеши. Сравнение несимметричное, потому что работает, только когда слева стоит `EntityCampaign`.
**Кто на это опирается:** дерево (`TreeView2.RebuildTree`) больше не опирается: с 2026-09-26 оно ищет предка по условию `po => po is Campaign`. Остаётся `SmartGrid.IsAllowedEntity` (`entityCandidate.Equals(entity)`): удалённая кампания одного типа убирается из грида, настроенного на сущность другого типа (например, объект 91 в гриде на 78 в `ActionForm`). Если снять переопределение, в таких гридах строка после удаления останется.
**Почему важно:** это мина для любого будущего кода, который сравнивает сущности или кладёт их в `Dictionary`/`HashSet`.
**Возможное направление:** в `IsAllowedEntity` явно проверять «та же семья сущностей» (например, кампания ↔ кампания через `presentationObject is Campaign`-подобный признак, передаваемый гриду), после чего удалить `EntityCampaign.Equals`/`GetHashCode`, а если класс опустеет — и сам `EntityCampaign` вместе со строками `iEntity.entityClassName`.

---

## SQL / Architecture

### [SQL-01] Дублирование логики расчёта цены за период (GetPriceByPeriod) внутри stat_Bonuses

**Область:** `dbo.GetPriceByPeriod`, `dbo.stat_Bonuses`  
**Суть:** `GetPriceByPeriod` — краеугольная функция расчёта стоимости кампании за период (используется во многих процессах). Раньше `stat_Bonuses` вызывала её построчно через курсор (RBAR): ~500+ вызовов `EXEC` на один отчёт, из-за чего процедура работала 10–99 секунд. Чтобы исправить производительность, логику `GetPriceByPeriod` (ветки по `campaignTypeID` 1–4, `isSpecial`, `showBlack`) пришлось **скопировать и переписать в set-based виде прямо внутри `stat_Bonuses`** — теперь она нигде не вызывает `GetPriceByPeriod`, а держит собственную копию той же математики.  
**Почему важно:** Теперь есть два места с одной и той же бизнес-логикой расчёта цены. Если `GetPriceByPeriod` изменится (новый `campaignTypeID`, другая формула, новый параметр), `stat_Bonuses` это изменение не подхватит автоматически — нужно будет руками синхронизировать копию. Риск рассинхронизации будет расти с каждым изменением тарифной логики.  
**Где смотреть:**
- `ArtvisDB\dbo\Stored Procedures\GetPriceByPeriod.sql` — оригинальная scalar-процедура (по одной кампании за вызов)
- `dbo.stat_Bonuses` (не в системе контроля версий, живёт прямо в БД) — set-based копия той же логики, ветка `@selectByCreateDate = 0`

**Возможное направление:** Превратить `GetPriceByPeriod` в inline table-valued function (один `SELECT` с `CASE`/`UNION ALL` по `campaignTypeID`, без временных таблиц — ветку типа 4 с `#tmp` переписать через оконные функции `SUM(...) OVER (PARTITION BY campaignID)`). Inline TVF SQL Server встраивает в план запроса, поэтому:
- одиночные вызыватели (UI, пересчёт при клике) продолжают дёргать `GetPriceByPeriod` — она становится тонкой обёрткой над той же функцией;
- массовые/отчётные вызыватели (`stat_Bonuses` и подобные) используют `CROSS APPLY` по множеству кампаний за один set-based проход.

Так расчётная математика будет жить в одном месте. Перед тем как браться — надо найти все текущие вызовы `GetPriceByPeriod` в коде и метаданных, оценить масштаб и риски переписывания multi-statement-логики.

---

### [SQL-02] Аудит: тот же паттерн join `Issue` × `TariffWindow` по диапазону дат в других процедурах

**Область:** процедуры, соединяющие выпуски с окнами по `originalWindowID` + фильтр `TariffWindow.dayOriginal BETWEEN ...`
**Суть:** В `GetIssuesPrice` и `SetIssueRatio` (исправлено в ветке `feature/recalc-join-fix`) прямой `INNER JOIN Issue → TariffWindow` с диапазоном по `dayOriginal` оптимизатор строил как `Hash Match`, вычитывая в build-фазу **весь срез `TariffWindow` за период по всем СМИ** (~165 тыс. строк на месяц, ~2 млн на год), чтобы сматчить его с десятками выпусков одной кампании. Замер на восстановленном проде: 30 мс против 0,2 мс на вызов; на кампании в 4380 выпусков за год — 164 мс против 16 мс. Логических чтений при этом мало (индекс `UX_TariffWindow_dayOriginal_windowID` узкий), поэтому по `STATISTICS IO` проблема не видна — она видна только по CPU. Лечится переписыванием на `CROSS APPLY (SELECT TOP 1 ...)`: `windowId` — PK `TariffWindow`, совпадение не более одного, семантика не меняется, хинты не нужны.
**Почему важно:** Паттерн почти наверняка повторяется. `GetIssuesPrice` была №2 в топе прода по суммарному времени — то есть цена такой формы плана измеряется часами процессорного времени в месяц. Кандидаты по grep (`dayOriginal` + `originalWindowID` в одном теле), в порядке приоритета по известным жалобам:
- `ComboModuleFreeTimeRetrieve` — до 21 с в логе 29.08.2026. **Сделано 15.10.2026, `Deploy/50`** (другим приёмом —
  связи `Issue` × `TariffWindow` по диапазону там нет): окна модулей читаются из `TariffWindow` один раз в табличную
  переменную и сиком по (`tariffId`, `dayOriginal`) при любом плане (`WITH (FORCESEEK)`), `maxCapacity` — `OUTER APPLY`
  по ней же (`ComboModuleFreeTimeRetrieve.sql:123-202`, `:265-271`). Месяц комбо-модуля 174–199 → 123–149 мс, чтений
  80 → 27 тыс.; старая процедура, скомпилированная на маленькой акции, считала тот же месяц 2,1 с — вероятная причина
  выбросов прода. Сверка — `Deploy/README.md`, запись 50
- `Grid`, `IssuesDays`
- `stat_GetPrice_proc`, `stat_RollerStatistic`
- `statFactorAnalysis` — **сделано 26.12.2026, `Deploy/132`**: отбор линейных кампаний до чтения выпусков; месяц к месяцу
  5–7 → 1,7 с, год к году больше 60 → 8,5 с на ArtvisDev
- `stat_GetPriceByMonth_proc` — **сделано 26.12.2026, `Deploy/131`** (другим приёмом): дело было не в hash-соединении, а в
  join с `f_months` + `EXISTS` по `TariffWindow` — выпуски перечитывались на каждый месяц. Свёртка `#linearPrice` и месяц из
  дня окна: 18,8 → 5,3 с за 15 месяцев на ArtvisDev. `OPTION (RECOMPILE)` не убирать: на плане, собранном под один день,
  те же 15 месяцев идут 13–15 с. Проба вложенными циклами (`LOOP JOIN` от кампаний) — вдвое медленнее свёртки
- `RollerSubstitutionPassport`, `RollerSubstitute`, `CampaignsIssueDelete`, `TariffWindowWithAdvertTypeRetrieve`
- `ActionRecalculate` (фаза 1A) и `hlp_CampaignRecalc` — там агрегат по всем кампаниям акции сразу, hash может быть и оправдан; 12 мс, низкий приоритет

**Возможное направление:** Не переписывать вслепую. Для каждого кандидата снять фактический план и сравнить оценку строк на стороне `TariffWindow` с реальным числом обрабатываемых выпусков; переписывать только там, где виден `Hash Match` с широким срезом по `dayOriginal` и узкой стороной выпусков. Проверять эквивалентность так же, как в `ArtvisDB/Scripts/issues-join-fix-check.sql`.

**Разобранные кандидаты:**
- `GetPriceByPeriod` (линейная ветка, обе выборки) — **сделано 21.10.2026, `Deploy/66`** (решение Миши 21.10 после
  прод-лога: журнал актов за 01.01–19.10 — 33 с; этап «Деньги» уже на проде), тем же `CROSS APPLY`, вместе с журналом
  актов. Сверка — `Deploy/README.md`, запись 66; через SqlClient на плане, собранном на большой кампании, 802 пары вызовов
  без различий, 107 → 7,9 с. Было: подтверждён, отложен (Миша, 11.10.2026: «ядро всех денежных
  вычислений, своего часа дождётся», не смешивать с этапом «Деньги»). План зависит от первого вызова: собран на большой
  кампании (383094, весь 2026 год) — 300 вызовов за месяц идут 5 221 мс против 878 мс у варианта
  `CROSS APPLY (SELECT TOP 1 tw.dayOriginal FROM TariffWindow tw WHERE tw.windowId = i.actualWindowID AND tw.dayOriginal
  BETWEEN @startDate AND @finishDate) tw` (AgencyTax — по `tw.dayOriginal` из apply). Эквивалентность на ArtvisDev:
  654 кампании × 2 982 периода (месяцы, недели, вся кампания) × @withTax × @showBlack = 11 928 пар вызовов, 0 различий.
  Попутное наблюдение: та же проверка, запущенная циклом из `sqlcmd`, зависла на часы (13,9 млрд чтений), а через
  SqlClient, как ходит qd2, прошла за 33 с — до переписывания выяснить, какой план и при каких SET-опциях так себя ведёт.
- `MediaPlanRetrieve_v2` — **закрыто, ветка `hotfix/mediaplan-v2-perf`.** Проверено: к этому паттерну процедура отношения не имеет. Её join `Issue → TariffWindow` идёт по `windowId` (PK, равенство), а не по диапазону `dayOriginal`, поэтому `CROSS APPLY` тут ничего не меняет. Настоящая причина — другой класс бага, тот же, что был у `dbo.Firms`: «универсальные» предикаты `i.campaignId = ISNULL(@campaignId, i.campaignID)` / `c.actionID = ISNULL(@actionID, c.actionID)` / `c.agencyID = ISNULL(@agencyId, c.agencyID)`. Оценка селективности вырождается в догадку 10% (`EstimateRows=344423` при `Issue` в 3,44 млн), и один закешированный план — `Hash Match` поверх полного скана `Issue` **и** полного скана `TariffWindow` — обслуживал все три режима вызова. Лечится `OPTION (RECOMPILE)` на обеих ветках заполнения `#issue`: parameter embedding сворачивает NULL-ветки `ISNULL`, предикат становится sargable, план — seek по `Campaign` → seek по `Issue.campaignID` → seek по `TariffWindow.windowId`. Замеры на ArtvisDev: 3,4×–818× по 35 сценариям, худший случай 39,6 с → 0,33 с; цена — ~25 мс компиляции на вызов. Эквивалентность: 0 расхождений на 125 590 строках `#issue`. См. `ArtvisDB/Scripts/mediaplan-v2-perf-deploy.sql` и `mediaplan-v2-perf-check.sql`.
- `MediaPlanRetrieve` (v1) — из кода не вызывается (`Client/Classes/MediaPlan.cs` зовёт только `_v2`), трогать нечего.
- `dbo.Campaigns` — **тот же catch-all баг** (`Campaigns.sql`: `cm.actionID = COALESCE(@actionID, cm.actionID) AND cm.campaignID = COALESCE(@campaignID, cm.campaignID)` и т.п.), ~22 мс/вызов по логу инцидента. C#-фикс N+1 в `MediaPlan.PrintFooter` (ветка `hotfix/mediaplan-v2-perf`, коммит `2e36d7d`) убрал 544 вызова из сводного медиаплана, так что здесь она больше не горячая, но `Campaigns` — core-процедура журналов, используется повсюду. Следующий кандидат на `OPTION (RECOMPILE)` — снять план, подтвердить `Hash Match` / скан, проверить, что параметры не переприсваиваются в теле (иначе parameter embedding не сработает). **Сделано 17.10.2026 иначе — [SQL-07], `Deploy/52`:** скан подтверждён (`Firm` 4 234 + `Campaign` 716 + `Action` 169 чтений на любой вызов с акцией или кампанией), но `RECOMPILE` превратил бы скан в компиляцию на каждый вызов (у `ModuleIssueRetrieve` она 15–16 мс, вся `Campaigns` компилируется 125–140 мс); вместо него отбор по акции поиском, акция одной кампании берётся заранее — 0,6–1,3 мс, 28–44 чтения.

**Отдельный кандидат, вынесенный из разбора `MediaPlanRetrieve_v2`:** покрывающий индекс `Issue(campaignID) INCLUDE (actualWindowID, rollerID, positionId)` убирает key lookup при выборке выпусков кампании — логические чтения `Issue` в медиаплане падают с 53 126 до 58. Но на холодном кеше он экономит всего ~900 физических страниц (~10 мс), а стоит 93 МБ на самой горячей на запись таблице системы (у `Issue` уже ~1,09 ГБ индексов, и по ней идёт шторм `ActionRecalculate`). Не окупается в одиночку; имеет смысл вернуться к нему, только если найдётся ещё несколько читателей с тем же профилем — тогда дешевле расширить существующий `IX_Issue_campaignID_covering` двумя INCLUDE-столбцами, чем заводить новый индекс.

---

### [SQL-03] `ActionDeactivate` снимает обвязку политагитации построчным курсором

**Область:** `dbo.ActionDeactivate`, `dbo.AgitationFraming` (`CleanupWindow`)
**Суть:** `ActionDeactivate` в конце крутит курсор по всем агит-окнам акции (`@agitWindows`) и на каждое зовёт `EXEC AgitationFraming @actionName='CleanupWindow'` — в одной неявной транзакции, держа X-блокировки на `Issue`/`TariffWindow` весь срок. После `hotfix/agitation-cleanup-perf` один `CleanupWindow` ≈ 2 мс (было ~276), но при сотнях окон это всё равно RBAR под общей блокировкой. Все цепочки окон в данных имеют длину ≤ 2 (ArtvisDev: 414 цепочек, все длины 2, ветвлений/колец 0), поэтому `CleanupWindow` полностью переписывается в set-based: один проход по `@agitWindows` + их цепочкам, групповая проверка «осталась ли подтверждённая агитация» и групповое удаление.
**Почему важно:** блокировочный след `ActionDeactivate` — та же зона, что в открытой паре дедлоков `Issue`/`stat_GetPrice` ([[project_deadlocks_prod]]). Перф-инцидент 31.08.2026 (таймаут деактивации) закрыт хотфиксом, но архитектурно операция осталась построчной.
**Где смотреть:**
- `ArtvisDB\dbo\Stored Procedures\ActionDeactivate.sql` — курсор `cur_agit_deact` (~стр. 148–162)
- `ArtvisDB\dbo\Stored Procedures\AgitationFraming.sql` — ветка `CleanupWindow`
- 7 других вызывающих `CleanupWindow` (`ActionIUD`, `CampaignIUD`, `CampaignsIssueDelete`, `CampaignTransferDay`, `IssueIUD`, `IssueTransfer`) — при переписывании проверить все

**Возможное направление:** `CleanupWindow` принимает набор окон (TVP или temp-таблица), обрабатывает их цепочки одним set-based проходом; `ActionDeactivate` зовёт её один раз со всем `@agitWindows`.

---

### [SQL-04] «Время профилактики» (`DisabledWindow`): таблица пуста, но её читают 9 объектов

**Область:** `dbo.DisabledWindow` и её читатели
**Суть:** экран ввода «времени профилактики» вырезан 2026-09-19 (ветка `cleanup/dead-menu-branches`: пункт `miDisabledWindows`, сущность 10, действие `AddDisabledWindow`, процедуры `disabledWindows` / `DisabledWindowIUD`). Таблица осталась и **пуста в пяти базах** (ArtvisDev, Artvis, Artvis2, Belgorod, Tumen; в Univer таблицы нет); у действий сущности 10 не было ни одного права у групп — то есть вводить данные было некому. Но читают её:
- проверки при работе с выпусками и окнами (горячий путь): `hlp_IssueVerify` (сообщение `DisabledWindowInsert`), `IssueTransfer` (`DisabledWindowTransfer`), `ProgramIssueIUD` через `fn_IsDisabledWindow` (`DisabledWindowInsertProgram`), `TariffWindowIUD`;
- генерация окон: `GenerateTariffWindowByTemplate`, `sl_GenerateTariffWindowsDay`;
- импорт медиапланов: `CampaignImportGrammofon`, `CampaignImportMediaPlus`;

**Не путать (это живая функция, не трогать):** `TariffWindow.isDisabled` — флаг «запретить вносить выпуски в окна». Он используется массово (на Belgorod ~81 тыс. окон с `isDisabled = 1`). Таблицу `DisabledWindow` он **не** использует: ни `TariffWindowRetrieve` (параметр `@showDisabledWindows`) её не читает (процедура `ShowDisabledWindows` — действие «Показать заблокированные окна» у прайс-листа — удалена 04.10.2026, `Deploy/16`).
**Почему не удалили сразу:** часть читателей — горячие процедуры проверки выпусков и окон; правка каждой требует аккуратной хирургии и проверки, а веб SQL не переносит, так что выигрыш только в чистоте и в паре лишних запросов на каждую проверку выпуска.
**Возможное направление:** спросить владельца: «время профилактики» не нужно? Если нет — по образцу `cleanup/*` (правка процедур из `OBJECT_DEFINITION`, проверка формы вырезаемого фрагмента): убрать проверки из перечисленных процедур, затем `fn_IsDisabledWindow`, три сообщения `DisabledWindow*` и таблицу. `ShowDisabledWindows` и действие «Показать заблокированные окна» остаются. Проверять на ArtvisDev и Belgorod.

---

### [C#-01] Связывание окон трафика — два не-транзакционных `TariffWindowIUD`

**Область:** `Client\Classes\TariffWindowWithRollerIssues.WinForms.cs` (`GroupWithWindow`, `UngroupWindows`)
**Суть:** линковка/раслинковка окон (`windowPrevId`/`windowNextId`) пишет обе стороны связи двумя отдельными round-trip'ами `window.Update()` без транзакции. Сбой второго оставляет **полусвязь** (`w.windowNextId → v`, но `v.windowPrevId ≠ w`). Уникального ограничения/CHECK нет; существование `dbo.CheckLinkedWindows` (детект+ремонт) — прямое свидетельство, что полусвязи в проде есть. Из-за них расходятся forward/backward обходы цепочки — см. [SQL-03] и `docs/tasks/political-agitation-review-findings.md` §2.2 (осиротевшая обвязка политагитации).
**Возможное направление:** обернуть `GroupWithWindow`/`UngroupWindows` в `DataAccessor.BeginTransaction()`/`Commit` (или писать обе стороны одним вызовом `TariffWindowIUD`). Тогда полусвязи станут невозможны, `CheckLinkedWindows` можно вывести из регулярного прогона, а эквивалентность forward/backward обхода — безусловной.

---

### [C#-02] `Action.GetCampaigns` может отдавать `null`-элементы, которые уходят в медиаплан без фильтра

**Область:** `Client\Classes\Action.cs` (`GetCampaigns`, ~стр. 272–279), `Client\Classes\Action.WinForms.cs` (медиаплан по акции), `Client\Classes\MediaPlan.cs`
**Суть:** `Action.GetCampaigns` строит список `Campaign` через `Campaign.GetCampaignById`, который возвращает `null` для удалённой кампании. `BuildAddedIssuesTable` (`Action.cs:384–388`) эти `null` явно отфильтровывает — но `Action.WinForms.cs` (вызовы `MediaPlan.CreateInstance(IList<Campaign>, ...)`) передаёт список как есть, а `MediaPlan.PrintMediaPlan` / `PrintCampaignInfo` разыменовывают элементы без проверки. NRE, если в акции есть удалённая кампания, попавшая в список. На практике маловероятно (`dbo.Campaigns` перечисляет кампании существующей акции), но контракт «список без `null`» нигде не держится.
**Возможное направление:** фильтровать `null` в `Action.GetCampaigns` (или в точке передачи в `MediaPlan`), как это уже делает `BuildAddedIssuesTable`. Предсуществующее, к ветке `hotfix/mediaplan-v2-perf` отношения не имеет (её N+1-фикс `null` кэширует и поведение не меняет).
**Статус:** закрыто 27.09.2026 — `Action.GetCampaigns` пропускает `null` (этап 1 `docs/tasks/web-mediaplan.md`).

---

### [SQL-05] Наборы скидок радиостанции (`DiscountRelease`): «открытый» конец периода — единственный такой случай, и `AddItem` ломает историю

**Область:** `dbo.DiscountRelease`, `DiscountReleaseIUD` (`AddItem`, `UpdateItem`), `DiscountReleases`, `hlp_CompanyDiscountCalculate`
**Суть:** в отличие от всех остальных периодных сущностей (прайс-листы, пакетные скидки `PackageDiscountPriceList`, спонсорские прайсы и т.д. — там явные `startDate` + `finishDate` и проверка «периоды не пересекаются»), у набора скидок радиостанции конец периода **не вводится**: `finishDate` — производное значение, его выставляет процедура: последний набор имеет `finishDate IS NULL` (открыт), а добавление следующего «закрывает» предыдущий. На ArtvisDev 43 набора из 45 открыты (`finishDate IS NULL`) — по одному на радиостанцию, что нормально для схемы.
**Дефект (баг, а не только улучшение).** Скидка ищется по `startDate <= дата < finishDate` (`hlp_CompanyDiscountCalculate`). В `DiscountReleaseIUD.AddItem` при добавлении набора **задним числом между двумя существующими** новому набору ставится `finishDate = @startDate` (собственное начало) вместо `@date` (начало следующего набора). Набор получается нулевой длины и не применяется ни к одной дате, а предыдущему набору конец уже сдвинут — образуется период без скидки. Пример: A 01.01.2024–01.01.2026, B 01.01.2026–открыт; добавили C с датой 01.06.2025 → A до 01.06.2025, C 01.06.2025–01.06.2025 (пустой), период 01.06–31.12.2025 остаётся без скидки. Добавление в конец истории (последний набор) работает верно. Родственное: `UpdateItem` при смене даты принятия не пересчитывает `finishDate` соседей (прочитано в коде, на данных не проверялось).
**Что сделано в ветке клонирования (7304851):** ветка `Clone` считает конец верно (начало следующего набора, предыдущему конец = начало нового, одна транзакция) и отклоняет дубль даты принятия (`DiscountReleaseStartDateExists`). `AddItem`/`UpdateItem` НЕ тронуты.
**Возможное направление (решение за заказчиком, обсуждение назначено):**
- (а) минимально — в `AddItem` заменить `@startDate` на `@date`, и научить `UpdateItem` перевыставлять `finishDate` соседям; схема остаётся с «открытым» концом;
- (б) привести к единообразию с остальными сущностями — явные `startDate`/`finishDate` в паспорте и проверка пересечения (как в `PackageDiscountPriceListIUD`, ключ `PackageDiscountsCross`); потребуется поправить `hlp_CompanyDiscountCalculate`, `massmediaList`, паспорт сущности 22, миграцию существующих данных (открытым наборам проставить конец) и клонирование.
**РЕШЕНО (23.09.2026), выбран вариант (б):** `Scripts/discount-release-finish-date-deploy.sql`. `finishDate` — последний день периода включительно, `NOT NULL`, задаётся в паспорте; открытые наборы закрыты 31.12.2026, закрытые переведены на «начало следующего − 1 день». `DiscountReleaseIUD` проверяет порядок дат (`StartFinishDateError`) и пересечение (`PLPeriodIntersection`), соседей не трогает; `hlp_CompanyDiscountCalculate` — `дата < finishDate + 1 день`. Ключ `DiscountReleaseStartDateExists` больше не используется.
**Продолжение (23.09.2026):** `Campaign.discountReleaseID` / `Action.packageDiscountPriceListID` пишет `ActionRecalculate`; правка использованной скидки в qd2 показывает затронутые акции и спрашивает подтверждение, удаление использованной запрещено — `docs/tasks/discount-applied-pricelist-id.md`, `Scripts/discount-applied-pricelist-id-deploy.sql`.
**Осталось:** в `massmediaList` (ветка с `@startDate`/`@finishDate`) фильтр `@hideDiscountsInThePast` проверяет `pl.finishDate` внешнего `Pricelist` вместо `dr.finishDate`, а в основной ветке фильтра по скидкам нет вовсе — не трогалось.

---

### [SQL-06] Веер: признак «позиция занята» слота не знает длину ролика, поэтому остаётся консервативным (`MAX` по окнам станции)

**Область:** `ArtvisDB\dbo\Stored Procedures\TariffWindowWithRange.sql` (`per_mm`: `isFirst/Second/LastPositionOccupied`); потребители — `Client\Controls\TariffWithRangeGrid.cs` (`IsPositionAvailable`, шаблоны), `Client\Classes\RangeSource.cs` (`SlotFlags`, `PositionFree`, `TemplateSlot.PositionAvailable`), `TemplateRangeSource`.

**Суть:** у станции в получасе бывает несколько окон (ArtvisDev, 16.10.2026–16.01.2027: 5 325 из 107 040 получасов станций, 5 станций из 43, не больше двух окон). Флаги позиции внутри станции считаются `MAX` по окнам (с 09.06.2026, `1fc2421`): слот, где «первая» занята в одном из двух окон, считается «позиция занята» — не подсвечивается при фильтре «Позиционирование» и не берётся шаблонами с позицией. После Д-15 (Deploy/48, `AddRangeIssues` выбирает окно со свободной позицией) клик по такому слоту ставит ролик в свободное окно, то есть показ консервативнее, чем возможности записи.
**Что пробовали (15.10.2026) и почему не катили.** `MIN` по окнам станции («Deploy/49»): на тех же данных он менял 27 слотов за три месяца, все на станции 238 («второй» и «последняя» — ни одного). Окно со свободной позицией в них всегда узкое: свободно от 3 до 43 с; ролик 6 с вмещается в 26 слотов из 27, 15 с — в 20, 30 с — в 18, 45 с — ни в один. Флаг слота длины ролика не знает: слот подсвечивался и брался шаблонами (шаблоны ранжируют слот по
свободному времени широкого, но занятого по позиции окна, то есть такие слоты «самые свободные»), а запись отказывала, и шаблон ставил меньше выпусков, чем при `MAX`. Ревью нашло и другие неточности `MIN`: две линейные кампании одной акции на станции (вторая не находит свободное окно — «та же акция»), «Учитывать макеты» (подтверждённый флаг и счётчик макетов — два независимых `MIN` по разным окнам).
Решение владельца: оставить `MAX`. Комментарий «СТАРАЯ ЛОГИКА: MIN по флагам/счетчикам внутри СМИ» в процедуре устарел (в коде `MAX`) — поправить при следующем касании процедуры.

**Что можно сделать:** необязательный параметр длины ролика (и числа выбранных кампаний станции) в `TariffWindowWithRange`; окно считается «позиция свободна», если флаг 0, макетов на позиции нет и `timeInUseConfirmed + длительность <= duration`; затем `MIN` по окнам станции и `MAX` по станциям. Клиенты передают ролик кисти / шаблона и перечитывают неделю при его смене (сейчас подсветка считается на клиенте по флагам недели). Правка сигнатуры общей процедуры — Deploy и проверка обоих клиентов.

**Когда браться:** если многооконные станции станут частыми (сейчас ~5 % получасов, одна сеть станций) или заказчик попросит подсветку и шаблоны по позиции в таких слотах.

### [SQL-07] `ModuleIssueRetrieve` компилируется на каждый вызов (`OPTION (RECOMPILE)`), `Campaigns` сканирует `Firm` и `Campaign`

**Область:** `ArtvisDB\dbo\Stored Procedures\ModuleIssueRetrieve.sql` (до правки `:45`, `:79`), `ArtvisDB\dbo\Stored Procedures\Campaigns.sql` (до правки `:53-54`: `actionID = COALESCE(@actionID, …) AND campaignID = COALESCE(@campaignID, …)`); потребители — веб-вкладка «Модули» (`Client\Classes\ModuleDaySource.cs`, `ModuleIssueChange.cs`) и десктоп (те же процедуры).

**Суть (замер 17.10.2026, этап 6.8 веба, dev, тёплый):** вызов `ModuleIssueRetrieve @moduleIssueId` — 15–17 мс, почти всё компиляция; «Удалить выпуски» и «Отменить» перечитывают строку на каждый выпуск — на 30 выпусках 0,6–0,9 с против 0,1 с у десктопного Del (десктоп не перечитывает). `Campaigns` — 25–29 мс процессора на вызов (скан `Firm`, 4 234 чтения): `ModuleDaySource.Open` зовёт его ~10 раз через `Campaign.GetCampaignById` (открытие вкладки ~280 мс, из них ~230 — это), меню выпуска модуля (`EnabledActions`) — 4 раза (~150 мс), замена ролика — 4 раза.

**Статус:** сделано 17.10.2026 — `Deploy/52_module-issue-and-campaign-retrieve-speed.sql` (на ArtvisDev применён, на прод не накатан). Только SQL, контракты прежние, C# не менялся.

**История `RECOMPILE`.** Поставлен 22.08.2026 (коммит `04e3122`) по разбору дедлоков прода: 4 из 7 за июнь–июль — `ModuleIssueRetrieve` против самой себя на страницах `ModuleIssue`; обе сессии держали `IX`, то есть звали процедуру внутри своей транзакции записи (`ModuleIssueIUD AddItem` возвращает выпуск через неё). Причина — скан `ModuleIssue` из-за catch-all `(@campaignID is null or …)`; `RECOMPILE` дал поиск по `IX_ModuleIssue_campaignID_issueDate` (типичная кампания 675 → 32 чтения). Для выпуска по ключу он ничего не давал: план и так поиск по PK.

**Что сделано:**
- `ModuleIssueRetrieve.sql:46-81` — ветка `else if @moduleIssueId is not null` без `RECOMPILE`: поиск по PK при любых параметрах, остальные условия (`@campaignID`, `@issueDate`, `@showUnconfirmed`) — фильтр той же строки. Читает те же 25 страниц, что и прежний вариант, так что дедлоковая правка не откатывается, а транзакции, которые зовут процедуру после записи (постановка модуля в десктопе и вебе, веб «Удалить выпуски» и «Отменить»), держат блокировки на ~15 мс меньше на каждый выпуск. Ветки `@windowID` и «по кампании / дню» остались с `RECOMPILE`.
- `Campaigns.sql:18-19`, `:58` — ветка «задана акция или кампания» отбирает по акции (`cm.actionID = @actionID`, поиск по `IX_Campaign_actionID_massmediaID`), акцию одной кампании берёт заранее поиском по PK; `campaignID = COALESCE(…)` остался фильтром внутри акции (у акции до 18 кампаний). Обходной путь в C# (права из строки списка вместо `GetCampaignById`) не понадобился: `GetCampaignById` (~20 мест десктопа и веба) подешевел везде.

**Цифры** (ArtvisDev, SqlClient, тёплый кэш): `ModuleIssueRetrieve @moduleIssueId` 17–20 → 0,4–1,0 мс (компиляция 15–16 мс → 0, чтений 25 → 25); `Campaigns @campaignID` 30 → 0,6–1,2 мс (чтений 5 138 → 28), `@actionID` 27 → 0,7–1,3 мс (5 138 → 44; самая большая акция, 18 кампаний, — ~320). План не зависит от первого вызова (скомпилированный на кампании с 240 выпусками, по окну, без параметров, на большой акции, по станции — те же цифры), в кэше по одному плану на оператор без перекомпиляций. Оценка по числу вызовов (сквозной замер вкладки не повторяли): «Удалить выпуски» и «Отменить» на 30 выпусках — минус ~0,5 с (было 0,6–0,9 с), «Разместить ролик» на 30 местах — минус ~0,5 с (было 0,7–1,1 с, `AddItem` на каждое место), открытие вкладки «Модули» — минус ~0,2 с, меню выпуска модуля — минус ~0,1 с.

**Проверка эквивалентности:** временные процедуры в одном соединении, старая версия из `git` против новой — 6 004 пары вызовов (`ModuleIssueRetrieve` 4 238: 518 выпусков × сочетания параметров, свои и чужие кампания и день, макеты, удалённые акции, несуществующие, не менявшиеся ветки; `Campaigns` 1 766: 746 кампаний всех типов, 328 акций, оба параметра согласованные и чужие, все параметры объекта и `@languageCode = 'es'`, ветка по станции), после наката — ещё 2 664 пары с процедурами из базы. Совпали колонки (имена, типы, порядок), строки и их порядок. Подробности — шапка `Deploy/52` и `Deploy/README.md`, запись 52.

**Осталось (не трогали):** `ModuleIssueRetrieve` по кампании и дню по-прежнему компилируется на каждый вызов (15–17 мс: панель места веба `LoadRowIssues` на клик, `IsCampaignEmpty`, десктопная сетка модулей). Тот же приём (ветка `@campaignID is not null` без `RECOMPILE`, поиск по `IX_ModuleIssue_campaignID_issueDate`) возможен — выпусков у кампании до 240, — но эта ветка и была местом дедлоков, поэтому только с отдельной сверкой планов. В ветке `Campaigns` «по станции» остался `COALESCE(@massmediaID, …)`.

### [SQL-08] Расчетный счет фирмы не связан с ее банком

**Область:** `ArtvisDB\dbo\Tables\Firm.sql` (`bankID`, `account`), `FirmIUD`, паспорт фирмы (`FirmPassportForm`).

**Суть:** то же, что было у агентства до `Deploy/90` (03.11.2026): у фирмы один счет на все банки — сменили банк, счет остался прежним. У агентства исправлено таблицей `AgencyBank` (счет по паре «агентство, банк», подстановка при выборе банка в паспорте, отказ `AgencyBankAccountRequired`). У фирмы счет дополнительно участвует в проверке дубля `FirmInnUnique` (ИНН + КПП + счет, `fn_FirmKey`) и в импорте фирм (`FirmImporter`) — при переносе их надо учесть.

**Когда браться:** по просьбе заказчика; в задачу агентства не входило (решение Миши 03.11.2026).

### [SQL-09] Урезание привязок оплат не смотрело на агентство платежа — СДЕЛАНО 17.11.2026 (Deploy/94)

**Область:** `PaymentAction_CorrectByActionTotalPrice`, ветка урезания (излишек > 0).

**Суть:** излишек считался по всей акции и снимался с самых свежих платежей любого агентства, а журнал оплат (`ActionsForPaymentCommon`) считает долг по агентству и виду оплаты. Подешевела кампания агентства А — урезался платёж агентства Б. Воспроизведено на ArtvisDev (акция 161960). На копии прода (29.10.2026) таких перекосов не нашлось: все 35 переплаченных групп — в акциях с одним агентством (старые переплаты, копейки округления, три привязки к агентству без кампаний в акции).

**Сделано:** сначала снимается с переплаченных групп «агентство + вид оплаты», не больше их переплаты; остаток — как раньше. Всего снимается столько же, сколько раньше: строго до суммы кампаний урезать нельзя — у 9 акций 2024 года `totalPrice` больше суммы `finalPrice` на 78–96 тыс., их платежи срезало бы. Уже существующие перекосы не лечатся (при излишке 0 процедура ничего не делает).

### [SQL-10] Урезание удаляет привязку целиком — при росте цены она не возвращается

**Область:** `PaymentAction_CorrectByActionTotalPrice`.

**Суть:** если доля платежа в акции не больше излишка, строка `PaymentAction` удаляется. Доливка (Deploy/94) работает только по оставшимся строкам, поэтому такой платёж к акции сам не вернётся: на ArtvisDev акция 161960 после −5 000 и обратно осталась без младшего платежа (4 740). Истории урезаний нет, восстановить точно нечем. Подтверждённых акций с несколькими платежами с 01.06.2026 — 36 из 673; платежей с 01.06.2026 совсем без привязок — 4.

**Что можно сделать:** журнал урезаний (платёж, акция, сумма, дата), а доливку вести по нему в обратном порядке, в пределах свободного остатка платежа.

**Когда браться:** если заказчик снова пожалуется на невернувшуюся оплату.

## Веб (FogSoft.Web)

### [WEB-01] Сценарии связей кэшируются статически, а метаданные сущности в вебе — персональные — СДЕЛАНО 20.10.2026

**Сделано 20.10.2026:** `RelationScenario.StartingEntity` — вычисляемое свойство (`EntityManager.GetEntity` на каждое обращение, как `EntityRelation.ChildEntity`): в статическом кэше остаются только данные, не зависящие от пользователя; загрузка словаря сценариев и `ClearHash` — под `lock` (два circuit на холодном старте писали в один `Dictionary`). Читателей было три, а не только поля отбора: ещё `ActionContainer.cs:45` (`ChildEntity = RootEntity` — корень пяти пунктов журнала акций). Поле стало свойством — бинарно несовместимо, `FogSoft.WinForm.dll` выкладывается вместе с Client и Protector (как обычно). Проверка: сборки qd2.sln и веба; журнал акций и «Рекламные тарифы» под sveta и fog во второй вкладке.

**Область:** `FogSoft.WinForm\Classes\RelationManager.cs`, древовидные экраны веба (`Browser.razor`)

**Суть:** `RelationManager.scenarios` — статический словарь, заполняемый один раз при первом
`GetScenario` (`Load()` читает `as_relationScenarios`). Каждый `RelationScenario` при построении
резолвит `StartingEntity = EntityManager.GetEntity(StartingEntityID)` и **держит эту ссылку
навсегда**. В десктопе это безопасно: один процесс — один пользователь. В вебе один процесс
обслуживает всех, а объект `Entity` персонален: `EntityInfoRetrieve` вшивает в метаданные права
конкретного пользователя (`dbo.IsActionEnabled(@userID, …)`), ради чего и сделан кэш сущностей
на circuit (`FogSoft.Web\Infrastructure\CircuitEntityCache.cs`). Значит `StartingEntity` во всех
сценариях — это объект того пользователя, чей circuit первым открыл дерево, и он достаётся
всем остальным до перезапуска приложения.

**Почему важно:** сегодня это **латентно, а не активный дефект**: в вебе `StartingEntity`
используется только там, где нужны поля отбора, — `PassportSchema.Parse(scenario.XmlFilter,
scenario.StartingEntity, PageTypes.Filter)` и `Globals.PrepareForFilter(scenario.StartingEntity)`
в `Browser.razor`, — а состав полей фильтра от прав не зависит. Но `Entity` несёт и
`Action.IsEnabled`, то есть права. Первое же обращение к правам через `RootEntity` (например,
если гашение пункта в меню корня начнут решать по нему, а не по контейнеру) молча ответит за
чужого пользователя. Это ровно тот класс дефекта, который уже ловили дважды: общий кэш
сущностей на процесс и кэш «на circuit» вместо «на пользователя» (раздел 7 п.1
`docs/tasks/web-migration.md`).

**Где смотреть:**
- `FogSoft.WinForm\Classes\RelationManager.cs` — статический `scenarios`, `Load()`, `ClearHash()`;
  конструктор `RelationScenario` (поле `StartingEntity`)
- `FogSoft.WinForm\Classes\RelationManager.cs` — для контраста `EntityRelation.ChildEntity`:
  он резолвит сущность **на каждое обращение**, поэтому этой проблемы не имеет
- `FogSoft.Web\Infrastructure\CircuitEntityCache.cs` — как в вебе решена та же задача для
  `EntityManager`
- `FogSoft.Web\Components\Pages\Browser.razor` — единственные сегодняшние читатели
  `scenario.StartingEntity`

**Возможное направление:** самое дешёвое и полное — сделать `StartingEntity` вычисляемым
свойством (`EntityManager.GetEntity(StartingEntityID)` на каждое обращение), как уже устроен
`EntityRelation.ChildEntity`; тогда замороженной ссылки не останется вовсе, а десктоп не
заметит разницы (у него кэш сущностей и так один). Более тяжёлый путь — хранилище сценариев на
circuit по образцу `EntityManager.IEntityCache`. Временной мерой сгодился бы
`RelationManager.ClearHash()` при смене пользователя в `WebLoggedUserStorage`, но он лечит
только вход-выход в одной вкладке, а не одновременную работу двух пользователей.

**Когда браться:** до того, как в вебе появится хоть один читатель прав или селектора атрибутов
через `RelationScenario.StartingEntity`. Правка в ядре, поэтому отдельной задачей, не попутно.

---

### [WEB-02] Обновление узла дерева читает процедуру дважды

**Область:** `FogSoft.Web\Components\Pages\Browser.razor` (`ReloadNode`, `Select`, `LoadChildren`)

**Суть:** у раскрытого и одновременно выбранного узла обновление читает содержимое дважды:

```
ReloadNode(node):
    node.Container.ClearCache();
    node.Children = null;
    if (node.Expanded) node.Children = LoadChildren(node);   // перечисление контейнера → GetContent (чтение №1)
    if (node == _selected) Select(node);                     // ClearCache() + GetContent()  (чтение №2)
```

`LoadChildren` перечисляет контейнер, и `ObjectsIterator` по дороге кэширует прочитанное
(`lastContentFilter`), но `Select` тут же сбрасывает кэш и читает заново. Параметры у обоих
вызовов одинаковые, результат тоже.

**Как обнаружено:** живой прогон журналов рекламных акций 2026-09-20. В
`FogSoft.Web\bin\Debug\net10.0\logs\qd2.log` — две подряд `Actions1` с одинаковыми параметрами,
разница 142 мс, один и тот же `cid` (`bbf0825a`), обе `rows=8`.

**Почему важно:** задевает не журналы акций, а любое дерево и любой путь, ведущий в
`ReloadNode`, — кнопку «Обновить», действие с `ActionEffect.Changed` (в том числе переключатели
вида в журналах акций), удаление узла. Среди процедур, которые при этом удваиваются, —
`HeadCompaniesWithActions` — корневое чтение журналов рекламных акций и та самая процедура,
с которой начинались таймауты этого журнала 27.07.2026. Удвоение не
меняет результат, поэтому само себя не проявляет: видно только в логе.

**Где смотреть:**
- `FogSoft.Web\Components\Pages\Browser.razor` — `ReloadNode` (~стр. 382), `Select` (~стр. 272),
  `LoadChildren` (~стр. 231)
- `FogSoft.WinForm\Classes\ObjectsIterator.cs` / `ObjectContainer.cs` — кэш `lastContentFilter`
  и его сброс в `ClearCache`

**Возможное направление:** читать один раз и переиспользовать. Самое простое — развести
«перечитать» и «показать»: `Select` не должен звать `ClearCache`, когда вызывающий только что
сам сбросил кэш и загрузил детей (например, параметром `refresh: false`). Тогда `ReloadNode`
делает одно чтение, а одиночный клик по узлу — как и раньше, одно.

**Попытка уже была — и была свёрнута (владелец продукта, 2026-09-21).** При попытке убрать
второе чтение `полезли проблемы`, и решено, что дешевле жить с двойной загрузкой. Чем именно
кончилось, не записано; симптомы стоит выяснить у владельца до следующего захода. Поэтому:
**риск НЕ низкий**, вопреки тому, как это выглядит по коду. Правка трогает общий движок
деревьев, где сброс кэша завязан ещё и на раздачу фильтра дочерним объектам
(`ObjectsIterator.CacheFilterValues`) и на порядок событий обновления узла.

**Когда браться:** только отдельной задачей, не попутно, и начиная с воспроизведения того, что
сломалось в прошлый раз. Проверять по логу: после правки на переключение вида в журнале акций
должна приходиться одна `Actions1`, а не две — и при этом должны остаться рабочими обновление
узла, применение отбора и удаление.

### [WEB-03] Веер: поставленные выпуски ищутся снимками `RangeSlotIssues`, стоимость которых зависит от размера акции

**Область:** `Client\Classes\RangeSource.cs` (`IssueIdsIn`, `CreatedSince`, `PlaceSlot`, `PlaceSlots`, `FillToIntersection`), `Client\Classes\TemplateRangeSource.cs` (`WriteDay`)

**Суть:** `AddRangeIssues` не возвращает номера выпусков, которые поставила, а «Отменить последнее» (этап 5.5) нужны именно они. Поэтому до и после записи читается `RangeSlotIssues` по слотам, а поставленное находится как разность. Процедура строится от `Campaign (actionID)` → `IX_Issue_campaignID_covering` → `TariffWindow` и режет по дате слота
только в конце: на акции в 17,9 тыс. выпусков и 18 кампаниях — около 110 тыс. логических чтений `TariffWindow` и ~100 мс на **один** слот (замер ревью на ArtvisDev, 15.10.2026); число слотов в запросе почти не меняет цену (48 слотов — ~0,6 с). Чтение идёт дважды на каждый день шаблона и на каждый клик (вне транзакции записи), а акция растёт во время запуска.
На акциях в пару тысяч выпусков (стенд 5.7: 3 станции, 2080 выпусков) разница не видна — 21 мс на выпуск вместе с записью.

**Что можно сделать:** читающая процедура «выпуски акции по кампаниям с номером больше N» (N — `MAX(issueID)` до записи; поиск по `IX_Issue_campaignID_covering`, стоимость — число новых строк), на неё заменить «после»-снимок; «до» сводится к одному `SELECT MAX(issueID)`. Потребует Deploy-скрипт и проверки конкурентных записей (номера других сеансов в том же диапазоне отсеиваются теми же фильтрами «кампании, ролик, слот»).
Либо изменить `AddRangeIssues` так, чтобы она возвращала номера (десктоп вызывает её через `ExecuteNonQuery`, лишний набор строк ему не мешает) — но это контракт процедуры, затрагивающий оба клиента.

**Когда браться:** если на проде запуск шаблона на веере по большой акции (≥ 10 тыс. выпусков) станет заметно медленнее ожидаемого — смотреть в журнале время `Template range … completed in … ms` против числа выпусков.

### [WEB-04] Однострочные текстовые поля веб-паспорта без ограничения длины — лишнее молча обрезается

**Область:** `FogSoft.Web\Components\Passport.razor` (однострочный `input`: `maxlength` только у многострочного поля), `PassportSchema` (`MaxLength` берется только из атрибута `maxlength`).

**Суть:** десктоп ограничивает длину поля по колонке таблицы (`PageFieldText`: `TextBox.MaxLength = columnInfo.MaxLength`), веб — нет. Введенное сверх длины параметра процедуры SQL Server обрезает без ошибки. Найдено 03.11.2026 на «Расчетном счете» агентства: 40 знаков ушли в базу как 32.

**Что можно сделать:** в `PassportSchema` брать длину из `ColumnInfo` (как десктоп) и выводить `maxlength` и у однострочного поля.


# Массовые операции по выделенным окнам тарифной сетки

Выделить окна мышью (протяжка / Ctrl) **в режиме просмотра** («Старт» отжата — в режиме
редактирования клик добавляет выпуск, `SetEditMode` держит `MultiSelect` только в `View`),
затем клавиша или кнопка тулбара. Пользовательское описание веера —
`docs/veer-editor-behavior.md` (§5, §6, §9) и справка `Client/Help/veer.html`.

## Где работает

| Форма / грид | Включение | Операции |
|---|---|---|
| Простая линейная кампания, `CampaignForm` + `RollerIssuesGrid3` (`IsSimplelCampaign`, в т.ч. спонсорская с роликовой сеткой) | `EnableWindowSelectionActions()` в `CampaignForm_Load` | Del, Insert, Ctrl+R, Ctrl+P (кроме спонсорской), PgUp/PgDn |
| Веер, `EditIssuesForm` + `TariffWithRangeGrid` | `EnableWindowSelectionActions()` в `EditIssuesForm.OnLoad` | Del, Insert, Ctrl+R, Ctrl+P, «Удалить дубли», «Добавить до полного пересечения», PgUp/PgDn |
| Модульная кампания | `EnableWeekNavigationKeys()` | только PgUp/PgDn (выпуск модуля — по всем окнам столбца, другая семантика) |
| Спонсорская (`ProgramIssuesGrid2`), пакетная (`PackModuleGrid`) | — | не сделано |

Клавиши ловит `CampaignForm.TariffGrid_KeyDown`; операции — `protected virtual` в
`CampaignForm` (линейка), override в `EditIssuesForm` (веер):
`DeleteIssuesInSelectedWindows`, `AddIssuesInSelectedWindows`, `ReplaceRollerInSelectedWindows`,
`ChangePositionInSelectedWindows`.
Окна выделения — `TariffGrid.GetSelectedTariffWindows()`.

## «Изменить позиционирование» (Ctrl+P, 11.12.2026)

Кнопка тулбара `tbbChangePosition` — выпадающий список сразу за «Заменить ролики»: «Сделать
первым», «Сделать вторым», «Сделать последним», «Убрать порядок» (подписи одиночных команд выпуска,
`Issue.PositionCommands()`). Ctrl+P раскрывает этот список. В линейке кнопка видна только у простой
(не спонсорской) кампании: у бонусных роликов спонсорской позиционирования нет.

- Права — как у одиночной команды: действие `ChangePositions` кампании (`Campaign.CanChangePositions`);
  в веере — по одной кампании: в десктопе первого выпуска выделения, в вебе первой отмеченной кампании
  (`RangeSource.Open` → `CampaignRight`, как остальные права веба-веера).
- Выпуски, у которых позиция уже такая, пропускаются; позиция «до переноса» (−15, −5, 5) считается той же,
  как у одиночных команд (`Issue.HasPosition`). Нечего менять — «В выделенных окнах нечего менять.»
- Запись одна на все места — `Issue.WritePosition` (бывший `CampaignPositionChange.WriteIssue`): отказ без
  вызова SQL, если у окна выхода нет тарифа или в нём уже стоит выпуск этой акции с той же позицией
  (`IssueIUD` UpdateItem правило `PositionErrorForTheSameAction`, в отличие от AddItem, не проверяет); затем
  `Issue.SetPosition` → `IssueIUD` UpdateItem с `@positionId`.
- Отказы копятся в таблицу «Ошибки изменения позиционирования», остальное меняется. Пересчёт акции один раз в конце.
- Итог (11.12.2026, по просьбе Миши): если что-то изменено — окно «Изменено выпусков: N.» и сообщение о цене акции
  («Цена рекламной акции изменилась с … на …» / «… не изменилась», `CampaignPart.PriceChangeText`, как после одиночной
  смены позиции), затем, если были отказы, таблица. Старая цена — `Action.TotalPrice` до записи, новая — после пересчёта.

## Общие правила (линейка и веер одинаково)

- **Чек-лист роликов.** Если в выделенных окнах несколько разных роликов, Del и Ctrl+R
  показывают `CampaignForm.SelectRollers(rollerIds, caption)` — `SelectionForm` по сущности
  Roller с колонкой «№» из списка «Ролики» (`BuildRollerNumbersMap`). Выбор в чек-листе
  заменяет вопрос-подтверждение; при одном ролике — обычный вопрос «… (N шт.)?».
- **Замена только при «Номерах роликов».** Кнопка «Заменить ролики» (`tbbReplaceRoller`)
  включена только при нажатой `btnShowRollerNumbers`; Ctrl+R проверяет то же самое сам.
  Ролик, совпадающий с новым, пропускается.
- **Частичный успех.** Каждая запись — отдельный вызов; ошибки копятся в
  `SmartGrid.CreateDeleteErrorsTable` / `ShowDeleteErrors` (модально), незаменённые по
  бизнес-правилам (прошлое, дедлайн, агитация…) — `CampaignRoller.ShowUnsubstitutedRollers`.
- **Пересчёт один раз в конце**, затем полный `RefreshGrid`. Для замены пересчёт акции —
  только если длина старого и нового ролика различается (ролик той же длины цену не меняет,
  `RollerSubstitute` при `@diffDuration = 0` меняет только `rollerID`).
- Массовые операции **не кормят** кнопку «Отменить» (её область — последний шаблон).

## Различия реализации

| | Линейка (`CampaignForm`) | Веер (`EditIssuesForm`) |
|---|---|---|
| Источник выпусков | `LoadCurrentCampaignIssueRows` → `WindowIssuesRetrieve` на окно, фильтр `campaignId` (`[dbo].[Grid]` issueID не отдаёт) | синие — in-memory `AddedIssues`; красные (частичные) — `RangeSlotIssues` одним батчем |
| Del | `IssueIUD` Delete на выпуск; рефреш напрямую, **без** `ObjectsDeleted` (иначе `RefreshCurrentCell` красит окно под курсором) | `MasterIssueDelete` (синие, по всем выбранным кампаниям) + `DeleteSlotIssueGroup` (красные, несколько проходов `SplitIntoDeletePasses`); завершение через `ObjectsDeleted` → `ProcessCurrentCampaignIssuesDelete` |
| Ctrl+R | `CampaignRoller.ApplyRollerSubstitutionForIssue` — `RollerSubstitute` **на выпуск** (`@issueID` + `@originalWindowID`, `#days` процедура строит сама) | `CampaignRoller.ApplyRollerSubstitutionForDays` — `RollerSubstitute` на пару (кампания, старый ролик) с таблицей `#days (windowID, issueDate)` |
| Insert | `RollerIssuesGrid3.AddIssueToWindow` (транзакция на окно, П-1: пересчёт на каждое окно) | `AddIssuesRange(date, false, recalculate:false)` в цикле |
| Ctrl+P | `LoadCurrentCampaignIssueRows` → `Issue.WritePosition` на выпуск, `RecalculateAction` | `GetSlotIssueRows` (issueID из `RangeSlotIssues`, синие и красные одинаково) → `Issue.WritePosition`, `RebuildAddedIssues`, `_action.Recalculate()` |

**Почему линейка меняет по выпуску, а не по дням, как веер.** Для `campaignTypeID` 1/2
`RollerSubstitute` находит выпуски по `#days`: `tw.dayOriginal = d.issueDate AND d.windowID =
i.originalWindowID`, где `tw` — **исходное** окно выпуска. `WindowIssuesRetrieve` отдаёт
`issueDate = windowDateActual` фактического окна, а `dayOriginal` исходного — нет; у
перенесённого выпуска окна разные. Поэтому вызов по одному выпуску — без правки SQL.

## Веб (06.10.2026)

Вкладка «Рекламные окна» страницы акции (`docs/tasks/web-action-forms.md`, §10, этап 2): кнопки
«Разместить ролик», «Удалить выпуски», «Заменить ролики» по выделению (Shift/Ctrl-клик), тексты
вопросов и чек-листов — десктопные, «Заменить ролики» — тоже только при «Номерах роликов». Отличия:
одна транзакция и один пересчёт на пачку (у Insert десктоп пересчитывает на каждое окно), об успехе
отдельно не сообщается, отказы — таблицей со счётчиком в заголовке; перетаскивание — «Перенести в окно»
из панели окна (та же запись: удалить + добавить одной транзакцией).

«Изменить позиционирование» (11.12.2026): кнопка со значком списка за «Заменить ролики», меню из тех же
четырёх пунктов; линейка — `WindowsSource.ChangePositions`, веер — `RangeSource.ChangeSlotPositions`. Каждый
выпуск — шаг с точкой сохранения (`RangeSource.Step`): `IssueIUD` UpdateItem уменьшает счётчики окна до
проверок, и отказ без отката шага испортил бы их в общей транзакции. На «Спонсорстве» кнопки нет. Испанские
строки — `Deploy/112`. В отличие от остальных массовых операций вкладки, итог показывается и при успехе:
сколько выпусков изменено и что с ценой акции (`BatchResult.PriceMessage`), затем таблица отказов.

## Связанное

- `docs/tariffgrid.md` §6 — число обращений к БД по сценариям; `docs/tasks/tariffgrid-desktop-perf.md` П-11 — одиночные вызовы в циклах.
- `docs/scenarios/range-issue-add-click-to-db.md` — модель слотов веера (`AddedIssues`, красные/синие).

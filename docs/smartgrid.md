# SmartGrid — справочник по контролу

`FogSoft.WinForm\Controls\SmartGrid.cs` (+ `.Designer.cs`), `namespace FogSoft.WinForm.Controls`,
`public partial class SmartGrid : UserControl, IObjectControl`. Обёртка над внутренним
`DataGridView` (`dataGrid`), которая знает про `Entity`/`PresentationObject` — умеет сама строить
колонки по атрибутам сущности, резолвить объект под курсором, показывать контекстное меню CRUD,
чекбоксы, мультивыбор, подсветку по колонке, quick-search и связку "родитель/зависимый грид".

Используется в ~15+ формах (`CampaignForm.grdRollers`, `RadiostationListWithGroup`,
`CampaignNewForm`, `RollerStatisticForm`, `TrafficManagementForm`, `FrmGenerator`,
`PaymentCandidatesForm`, `SelectionForm`, `TreeViewMultiSelector`, `ExplorerForm`, `JournalForm`,
`MasterDetailForm`, `GraphForm` и др.). Один из ключевых контролов приложения — правки в файле
задевают почти весь UI.

> Другие семейства гридов в проекте — **не SmartGrid**: `PriceCalculatorGrid`
> (`Client\Controls\PriceCalculatorGrid.cs`) и `FrmTemplate3.dgvRollers` — самостоятельные
> `DataGridView` с продублированной логикой чекбокс-колонки. Если задача касается их — этот
> документ не применим напрямую, паттерны придётся переносить руками (см. риск ниже).

---

## Основной паттерн: "атрибутивная" опциональная колонка

Часть колонок не связана с данными сущности — это функции самого контрола, включаемые булевым
свойством, по аналогии с чекбоксами. Общая схема:

1. private-поле + public-свойство (без `[Browsable]`/`[Category]` — попадают в дизайнер как есть).
2. Флаг читается в `SetColumnHeaders(DataColumnCollection)` [`SmartGrid.cs:868`] — единственном
   месте, где строится порядок колонок. Порядок вызовов внутри метода = порядок колонок в гриде:
   ```
   if (checkboxes)      AddMultiSelectColumn();   // чекбокс — если включён, всегда первый
   if (showRowNumbers)   AddRowNumberColumn();     // нумерация — сразу после чекбокса
   if (icon != null)     AddImageColumn(icon);     // иконка сущности (не флаг, см. ниже)
   foreach (...)         AddColumn(entityAttribute);
   ```
3. `SetColumnHeaders` вызывается только из сеттера `DataSource` [`SmartGrid.cs:211`], и только в
   ветке `entity != null` — то есть все опциональные колонки работают исключительно в
   entity-driven режиме. Если `entity == null`, включается `dataGrid.AutoGenerateColumns = true`
   [`SmartGrid.cs:266`], и ни одна из этих колонок не появится, независимо от флагов.

Три существующих флага:

| Свойство | Поле | Строка | Что добавляет |
|---|---|---|---|
| `CheckBoxes` | `checkboxes` | `125` | Колонку `DataGridViewCheckBoxColumn`, привязанную к синтетической `DataColumn COL_IsSelected` (добавляется в таблицу тут же, в сеттере `DataSource`, если её ещё нет) |
| `ShowMultiselectColumn` | `showMultiselectColumn` | `131` | Не колонку, а чекбокс "выбрать всё" — overlay `CheckBox` поверх заголовка колонки 0 (`AddCheckBox2ColumnHeader`, `963`). Независим от `CheckBoxes`: можно иметь чекбоксы в строках без чекбокса в шапке |
| `ShowRowNumbers` | `showRowNumbers` | `137` | Колонку `№` (`AddRowNumberColumn`, `939`). Данные НЕ хранятся — номер вычисляется на лету в `DataGrid_RowNumberCellFormatting` (`87`) как `e.RowIndex + 1`, поэтому корректно следует за сортировкой/фильтром. Если задан `RowNumberSource` (имя колонки данных), колонка привязана к этому полю и сортируется как обычная, а запрет сортировки остальных колонок не включается (до присвоения `DataSource`; пример — «Добавленные выпуски» веера, номер ролика) |

Если понадобится ещё одна такая колонка — добавлять по этой же схеме: поле + свойство рядом с
существующими (`125-140`), `AddXxxColumn()` рядом с `AddMultiSelectColumn`/`AddRowNumberColumn`
(`928-951`), вызов внутри `SetColumnHeaders` в нужном месте порядка.

Колонка иконки сущности (`AddImageColumn`, `896`) добавляется **безусловно**, если
`Globals.IconLoader != null` и у сущности задан `IconName` — публичного флага для неё нет, это не
аналогичный паттерн, а всегда включённая фича.

---

## Публичное API (сгруппировано)

**Данные / привязка**
`Entity` `[Browsable(false)]` — целевая сущность; `DataSource` (`DataView`) `[Browsable(false)]`
— главная точка входа, пересобирает колонки и чекбоксы при каждом присваивании; `InternalGrid`
`[Browsable(false)]` — доступ к сырому `DataGridView`, если API контрола не хватает; `ItemsCount`.

**CRUD извне** (используются формами, которые держат `SmartGrid` как деталь-грид)
`AddRow(po)` `652`, `UpdateRow(po)` `672`, `DeleteRow(po, withFireEvent)` `712`, `Clear()` `763`,
`Contains(po)` `1441`.

**Выбор**
`SelectedObject` `638` (get/set), `SelectObject()` `1447` (private, есть развилка сортированный/
несортированный `DataView` — см. риски).

**Даты** — колонка без явного формата: «дд.мм.гггг HH:mm», полночь — «00:00», если в колонке есть
другое время, иначе только дата (`DataGrid_DateTimeCellFormatting`, `ColumnHasTime`; то же правило в
вебе и Excel — `DateTimeUtils.HasTimeOfDay`). Решает колонка целиком: по одному значению окно 00:00
не отличить от даты без времени.

**Опциональные колонки** — `CheckBoxes`, `ShowMultiselectColumn`, `ShowRowNumbers` (см. таблицу
выше); нативный `MultiSelect` `1866` — **другое понятие**, см. риски.

**Подсветка строк** — `IsNeedHighlight`, `ColumnNameHighlight`, `ColorHighlight` (`enum`, `1873`:
`Red/Green/Blue`), `IsHighlightInvertColor`, `HighlightRows()` `295` (публичный, можно дёргать
вручную после ручного изменения данных).

**Оформление строки от процедуры** — служебная колонка `row_style` в результате (в метаданных её нет,
в таблице не видна), обработка в `dataGrid_RowPrePaint`: `bold` — жирный шрифт (итоги групп статистики,
акт выполненных работ); `united` — фон `UnitedBackColor` (бледно-зелёный, тот же, что у ячейки
объединённого тарифа в `TrafficGrid`), отдаёт `sl_TariffRetrieve` для объединённых тарифов. Явный цвет
ячейки (быстрый поиск, `HighlightRows`) сильнее фона строки. Веб — `RowStyle` + `ObjectList`.
Смена объединения в карточке тарифа меняет подсветку и у соседа, поэтому `Tariff.ShowPassport` тогда просит
перечитать прайс-лист (`OnParentChanged(this, po => po is Pricelist)`); чтобы это работало и при открытии
карточки двойным щелчком / «Изменить», грид подписывает объект на `ParentChanged2` (`SubscribeParentChange`),
как при открытии из меню (`MenuItemClick`).

**Колонка-светофор** — `iEntityAttribute.dataType = 'signal'` (`SignalColumn` в `ColumnInfo.cs`, общий для десктопа и
веба). Процедура отдаёт в колонке название цвета (`green`, `yellow`, `orange`, `red`, `bordeaux` — бордовый, `gray`) или
NULL — тогда в ячейке пусто; грид рисует цветной кружок вместо текста. Подсказка к кружку — необязательная колонка
результата с именем `<колонка>Hint` (в метаданных её заводить не нужно). Цвета — одна таблица `SignalColumn.Hex`:
десктоп (`DataGridViewSignalCell`, ширина по кружку, подсказка — `SmartGrid.DataGrid_SignalCellToolTip`) и веб
(`ObjectList`, `.signal-dot` в `app.css`, подсказка — `title` и `aria-label`) берут цвета оттуда. Значение остаётся
строкой: сортировка и выгрузка в Excel работают как у текста (в Excel уходит название цвета, без кружка). Выбрано вместо
заливки строки (решение владельца, 26.10.2026): заливка пропадает под выделением строки, спорит с `united`/`bold`,
не читается дальтониками и не сортируется; кружок — нет. Образец — «Реестр счетов» (`BillRegister`, колонка
`paymentSignal`: бордовый — акция уже в эфире и не оплачена, оранжевый — до эфира не больше N рабочих дней).

**Массовое удаление** — `DeleteCurrentObject()` `1570`, `DeleteSelectedObjects()` `1584`,
`RaiseObjectsDeleted(list)` `1320` (публичная обёртка для внешних сценариев массового удаления,
которые сами формируют список удалённых объектов, минуя штатный `DeleteSelectedObjects`),
`ShowDeleteErrors(table)` / `CreateDeleteErrorsTable()` / `AddDeleteError(...)` — `1686-1719`,
`public static`, переиспользуются вне класса для единого UI ошибок.

**Кто включает массовое удаление (Del по нескольким строкам).** По умолчанию у грида `MultiSelect = false`,
и Del удаляет только текущую строку. Множественное выделение включается двумя способами:
1. **Флаг сущности** `iEntity.isMassDeleteAllowed = 1` (`Entity.IsMassDeleteAllowed`): «после удаления объекта
   пост-обработка не нужна». Грид сам включает `MultiSelect` при установке `Entity`. В этом режиме массовое
   удаление ≡ N тихих одиночных удалений с одним подтверждением, поэтому после цикла выполняется хвост
   одиночного пути (`RunSingleDeleteTail`): `ObjectDeleted` по каждому удалённому (счётчики форм, узлы дерева),
   один раз `RefreshDependantGrid` и `RebuildCurrentNode`. Сейчас флаг только у `Tariff` (entityID 81),
   скрипт `ArtvisDB/Scripts/entity-mass-delete-flag-deploy.sql`.
2. **Явное `grid.MultiSelect = true/false` на форме** — сильнее флага сущности (в т. ч. `false` его отключает).
   Форма при этом сама отвечает за пост-обработку через `ObjectsDeleted` (`ActionForm`, `CampaignForm`,
   `ComboModulePlacementForm`); хвост одиночного пути не выполняется — иначе пересчёт сработал бы дважды.

**Правило проставления флага.** Не ставить сущностям, у которых (а) класс переопределяет `Delete()`
(`ModuleIssue`, `MasterIssue` — массовый путь зовёт `Delete(true)`, см. `IMPROVEMENTS.md` ISSUE-01) или
(б) на каком-либо гриде есть подписчик `ObjectDeleted` с бизнес-логикой (пересчёт акции и т. п.) — хвост вызовет
его N раз. Перед проставлением просмотреть подписчиков `.ObjectDeleted +=` и переопределения `Delete`.

**Быстрый поиск.** Ищет только по строковым колонкам (`QuickSearch`, остальные — предупреждение
`SearchForTextColumnsOnlyWarning`). Колонка поиска — та, по заголовку которой щёлкнули; после каждой загрузки
данных — первая видимая текстовая (`InitialSearchColumn`, с 18.11.2026: в фирмах первой стала числовая
«Идентификатор», Deploy/96), если текстовых нет — первая колонка с данными.

**Прочее** — `Caption`/`CaptionVisible`, `QuickSearchVisible`, `DependantGrid` `162`,
`AdjustColumnsWidth(maxWidth)` `559` / `AdjustColumnsWidthExt(maxWidth)` `436` (два разных
алгоритма автоширины — второй новее, с переносом заголовка по словам), `MenuEnabled`,
`Added2Checked`/`RemovedFromChecked` `[Browsable(false)]` (сырые списки diff'а чекбоксов).

## События

| Событие | Когда стреляет | Пример подписчика |
|---|---|---|
| `ObjectSelected` | Смена текущей строки (`Bm_PositionChanged`) и в конце сеттера `DataSource` | `TrafficGrid.cs:302`, `MasterDetailForm.Designer.cs` |
| `ObjectCreated` / `ObjectChanged` / `ObjectDeleted` | `AddRow`/`UpdateRow`/`DeleteRow` либо CRUD через контекстное меню | — |
| `ObjectsDeleted` | Один раз в конце `DeleteSelectedObjects`/`RaiseObjectsDeleted` | внешние сценарии массового удаления (`CampaignForm`) |
| `ObjectChecked` | Изменение чекбокса в строке | `TreeViewMultiSelector.cs:163`, `FrmFirmBalance.cs:89`, `SelectMassmediasStep.Designer.cs` |
| `ColumnSelected` | Клик по заголовку колонки, резолвится валидный `currentColumn` | `ExplorerForm`, `JournalForm`, `GraphForm`, `MasterDetailForm` (Designer-подписки) |
| `RecordCountChanged` | После каждого символа в quick-search — передаёт число строк после фильтра | `ExplorerForm.cs:22`, `JournalForm.cs:46` (просто ретранслируют выше) |
| `EntityParentChanged`, `ContainerRefreshed`, `DblClick`, `RefreshAll` | Ретрансляция действий из контекстного меню / `IVisualContainer` | — |

---

## Риски / известные ограничения

| # | Риск | Описание |
|---|---|---|
| 1 | **`MultiSelect` ≠ `CheckBoxes`** | `MultiSelect` (`1866`) — нативный `DataGridView.MultiSelect` (ctrl/shift-клик по строкам, использует `dataGrid.SelectedRows`). `CheckBoxes` — своя колонка `COL_IsSelected` со своим учётом (`added2Checked`/`removedFromChecked`). Если включены оба — `DataGrid_CellContentClick` (`1476`) синхронизирует чекбокс → `Row.Selected` в одну сторону, под флагом `_lockMultiSelect`, чтобы не зациклиться с `DataGrid_CellValueChanged` |
| 2 | **`Clear()` не сохраняет чекбоксы** | `Clear()` (`763`) сбрасывает `added2Checked`/`removedFromChecked` в новые пустые списки без восстановления. Сохранение/восстановление чекбоксов по PK (`SaveCheckedKeys`/`RestoreCheckedKeys`, `830/846`) обёрнуто ТОЛЬКО вокруг сеттера `DataSource` — прямой вызов `Clear()` в обход этого сеттера теряет отмеченные строки без предупреждения |
| 3 | **`isFirstLoad` в сеттере `DataSource`** | При первом присвоении `DataSource` серверные значения `COL_IsSelected` не трогаются; при повторном — все `COL_IsSelected` сбрасываются в `false` перед тем, как `RestoreCheckedKeys` заново проставит сохранённые PK (`209-240`). Перепутать порядок — либо утечка старых чекбоксов, либо затирание свежих серверных |
| 4 | **`RestoreCheckedKeys` идёт по `table.DefaultView`, не по `table.Rows`** | Намеренно (`846`, есть коммент) — чтобы учитывать активный `RowFilter`. "Упрощение" до `table.Rows` восстановит чекбоксы и на отфильтрованных строках |
| 5 | **`SelectObject()` — разная арифметика для sorted/unsorted `DataView`** | (`1447`) При пустом `dataView.Sort` используется `Table.Rows`, а не `DefaultView.Count`, потому что `DefaultView.Count` отражает только видимые строки. Перепутать — `IndexOutOfRange` либо неверная позиция `bm.Position` |
| 6 | **`AddCheckBox2ColumnHeader` — хрупкий геометрический код** | (`963`) Ручной расчёт центрирования overlay-чекбокса поверх заголовка колонки 0 через `GetCellDisplayRectangle`, с отладочными `Debug.WriteLine` и закомментированной более старой версией `RepositionCheckBoxHeader` прямо в файле (`~1020-1040`). Любое изменение отступов/рамок `DataGridView` в теме/стиле потребует повторной подгонки пиксельных офсетов |
| 7 | **`EscapeLikeValue` не экранирует `]`** | (`1433`) Экранирование `[`, `%`, `_` есть, `]` — закомментировано. Текст поиска с `]` в сочетании с уже подставленным `[` потенциально ломает сгенерированный `LIKE`-фильтр в `QuickSearch()` |
| 8 | **`dataGrid_RowPrePaint` глотает исключения молча** | (`1792`) В отличие от остальных обработчиков файла (которые зовут `ErrorManager.PublishError`), здесь ошибки уходят только в `Debug.WriteLine` — баг в покраске строки будет незаметен в продакшн-сборке |
| 9 | **Массовое удаление снимает снимок ДО удаления** | `DeleteSelectedObjects()` (`1584`) сначала собирает `(PresentationObject, name)` по всем выбранным строкам, и только потом удаляет по одной — потому что `DataBoundItem`/индексы `DataView` инвалидируются по ходу удаления. Ошибки по каждой строке копятся отдельно (soft-fail), не fail-fast |
| 10 | **Опциональные колонки работают только при `entity != null`** | Если сущность не задана и включён `AutoGenerateColumns` (`266`), ни `CheckBoxes`, ни `ShowRowNumbers`, ни подсветка колонок не применяются — `SetColumnHeaders` в этой ветке вообще не вызывается |
| 11 | **`PriceCalculatorGrid` и `FrmTemplate3.dgvRollers` — не SmartGrid** | У них своя, независимо продублированная реализация чекбокс-колонки и overlay-заголовка (см. заметку в начале документа). Паттерн "атрибутивной колонки", описанный здесь, там просто отсутствует как класс — нужно реализовывать отдельно, вручную повторяя решение |
| 12 | **Перепривязка `DataSource` сохраняет ширины колонок** | `Clear()` пересоздаёт колонки с шириной 100. Поэтому сеттер `DataSource` запоминает ширины и `AutoSizeMode` (`SaveColumnLayouts`) и восстанавливает их (`RestoreColumnLayouts`), **только если набор колонок совпал** (ключ `Name|DataPropertyName|HeaderText`: `Name` у колонок сущности пуст). Если набор другой — автоподбор (`DisplayedCells`), форма может позвать `AdjustColumnsWidthExt`. Прямой вызов `Clear()` ширины не сохраняет |
| 13 | **`AdjustColumnsWidthExt` меняет режим всего грида** | Ставит гриду `AutoSizeColumnsMode = None` и шапку 60 px (зовётся и из `AddRow` при первой строке). Раньше это оставалось навсегда: новые колонки наследовали `None` и получали 100 px — после «Добавить» в дереве все следующие списки той же формы разъезжались (с мая 2026, найдено 29.09.2026). Теперь сеттер `DataSource` перед привязкой возвращает режимы дизайнера (`DisplayedCells`, шапка `AutoSize`); ручные ширины тех же колонок возвращает `RestoreColumnLayouts`, высота шапки — снова автоматическая |

---

## Файлы

| Файл | Роль |
|---|---|
| `FogSoft.WinForm\Controls\SmartGrid.cs` | Вся логика контрола |
| `FogSoft.WinForm\Controls\SmartGrid.Designer.cs` | Дизайнер-обвязка: `dataGrid`, `lblCaption`, `panelSearch`/`txQuickSearch` |
| `Client\Forms\CampaignForm.Designer.cs` | Пример реального использования: `grdRollers` (`CheckBoxes=false`, `ShowRowNumbers=true`), `grdIssues`, `grdCurrentCampaignIssues` |

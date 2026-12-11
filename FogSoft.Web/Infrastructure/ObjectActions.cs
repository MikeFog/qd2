using System.Data;
using FogSoft.Web.Components;
using FogSoft.WinForm;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.DataAccess;
using Merlin.Classes.FakeContainers;
using Microsoft.AspNetCore.Components;

namespace FogSoft.Web.Infrastructure;

/// <summary>Пункт меню действий над объектом.</summary>
public sealed class ActionMenuItem
{
	public static readonly ActionMenuItem Separator = new() { IsSeparator = true };

	public string Name { get; init; } = "";
	public string Text { get; init; } = "";

	/// <summary>Класс значка Bootstrap Icons, без префикса «bi »; null — без значка.</summary>
	public string? Icon { get; init; }

	/// <summary>Пояснение справа от текста, например «клик».</summary>
	public string? Hint { get; init; }

	/// <summary>Почему пункт погашен — подсказка при наведении; null — причину объяснить нечем.</summary>
	public string? DisabledReason { get; init; }

	/// <summary>Право и состояние объекта: IsActionEnabled, как в десктопе.</summary>
	public bool Enabled { get; init; }

	/// <summary>Есть ли у веба обработчик. Неперенесённое рисуется серым.</summary>
	public bool Ported { get; init; }

	public bool Danger { get; init; }
	public bool IsSeparator { get; private init; }
	public IReadOnlyList<ActionMenuItem> Children { get; init; } = Array.Empty<ActionMenuItem>();

	public bool Clickable => Enabled && Ported && Children.Count == 0;
}

/// <summary>Что изменилось после действия — чтобы владелец экрана знал, что перечитать.</summary>
public enum ActionEffect
{
	/// <summary>Ничего: отмена, действие недоступно.</summary>
	None,
	/// <summary>Сам объект изменился — перечитать его строку или узел.</summary>
	Changed,
	/// <summary>У объекта-контейнера появился новый дочерний объект.</summary>
	ChildAdded,
	/// <summary>
	/// Рядом с объектом появился новый объект того же уровня — клон. Перечитывать
	/// надо родителя, а не сам объект: в дереве новый узел встанет братом.
	/// Десктоп делает ровно это (TreeView2.OnObjectCloned: встать на родителя и
	/// перечитать; OnParentChanged(po, 1) — то же самое другим событием).
	/// </summary>
	SiblingAdded,
	/// <summary>Объект удалён.</summary>
	Deleted
}

/// <summary>
/// Действия над объектами — веб-замена контекстного меню десктопа.
///
/// <b>Меню</b> строится тем же, чем MenuManager.CreatePopupMenu: список
/// ActionList сущности (строки iEntityAction, уже без isHidden и без вложенных),
/// IsActionHidden и IsActionEnabled объекта, вложенные ChildActions, схлопнутые
/// разделители. Отличия от десктопа — только согласованные с владельцем
/// продукта (2026-09-18): «Свойства» наверху под именем «Открыть карточку»,
/// «Удалить» последним и красным, неперенесённые пункты видны серыми.
///
/// <b>Исполнение</b> в десктопе — DoAction объекта, а он живёт в UI-половине
/// (*.WinForms.cs) и почти всегда открывает форму. Здесь вместо него реестр
/// веб-обработчиков: общие действия, которые десктоп выполняет в базовых
/// классах (PresentationObject, ObjectContainer, FakeContainer), плюс
/// псевдонимы — предметные действия, которые доменный класс сам сводит к
/// общему (Massmedia: «Добавить прайс-лист» → AssignNew).
///
/// <b>Защита от тихого расхождения.</b> Если доменный класс в десктопе
/// переопределяет общее действие (свой AssignNew, свой ShowPassport),
/// общий веб-обработчик сделал бы не то, что десктоп. Такие пары перечислены в
/// <see cref="DesktopOverrides"/> и показываются серыми, пока для них нет
/// своего веб-обработчика. Узнать это отражением нельзя: переопределения лежат
/// в UI-половинах, которых в веб-сборке нет вообще.
///
/// <b>Ожидание.</b> Обращения к базе внутри действия (удаление, клон, пересчёт)
/// идут под <see cref="BusyService"/>, показ диалогов — нет: ожидание ответа
/// пользователя не должно выглядеть как «система занята». Загрузку и сохранение
/// карточек оборачивают сами PassportDialog и NamedPassportDialog.
///
/// Scoped — пользуется диалогами circuit.
/// </summary>
public sealed partial class ObjectActions
{
	private readonly PassportDialog _passports;
	private readonly NamedPassportDialog _namedPassports;
	private readonly DialogService _dialogs;
	private readonly TableDialog _tables;
	private readonly BusyService _busy;
	private readonly PeriodDialog _periods;
	private readonly ProgressDialog _progress;
	private readonly FileSaver _saver;
	private readonly RollerPlayback _playback;

	private readonly FilterMemory _filters;
	private readonly MenuAccess _menuAccess;
	private readonly NavigationManager _navigation;

	public ObjectActions(PassportDialog passports, NamedPassportDialog namedPassports, DialogService dialogs, TableDialog tables,
		BusyService busy, PeriodDialog periods, ProgressDialog progress, FileSaver saver, RollerPlayback playback,
		FilterMemory filters, MenuAccess menuAccess, NavigationManager navigation)
	{
		_playback = playback;
		_filters = filters;
		_menuAccess = menuAccess;
		_navigation = navigation;
		_passports = passports;
		_namedPassports = namedPassports;
		_dialogs = dialogs;
		_tables = tables;
		_busy = busy;
		_periods = periods;
		_progress = progress;
		_saver = saver;
	}

	private delegate Task<ActionEffect> Handler(ObjectActions self, object target);

	/// <summary>
	/// «Свойства» акции — паспорт с комментарием. В вебе имя Properties занято «Открыть акцию»
	/// (клик по строке, страница акции, не зависит от прав), поэтому пункт паспорта идёт под
	/// своим именем; доступность — по праву Properties сущности 77.
	/// </summary>
	internal const string ActionPropertiesName = "ActionProperties";

	/// <summary>
	/// Общие действия. Каждое повторяет свою ветку DoAction базового класса
	/// десктопа, но с веб-диалогом вместо формы.
	/// </summary>
	private static readonly Dictionary<string, Handler> Generic = new()
	{
		[Constants.EntityActions.ShowPassport] = (s, t) => s.OpenPassport(t),
		[Constants.EntityActions.Delete] = (s, t) => s.Delete(t),
		[Constants.EntityActions.Refresh] = (_, t) => Task.FromResult(Refresh(t)),
		[Constants.EntityActions.AssignNew] = (s, t) => s.AssignNew(t),
		[Constants.EntityActions.AddNew] = (s, t) => s.AddNew(t),
		[Constants.EntityActions.Clone] = (s, t) => s.Clone(t),
	};

	/// <summary>
	/// Собственные действия доменного класса: в десктопе это ветки его DoAction,
	/// которых нет ни у одного базового класса. Ключ — имя класса, затем имя
	/// действия; действие ищется у самого производного класса и выше, раньше
	/// общих и раньше <see cref="DesktopOverrides"/>, поэтому этим же способом
	/// закрывается и переопределённое общее действие.
	///
	/// Обработчик вызывает метод, который ядро вынесло из DoAction (по
	/// конвенции этапа 0 логика — в ядре, форма — в UI-половине), и возвращает
	/// <see cref="ActionEffect.Changed"/>: владелец экрана перечитывает узел.
	///
	/// Механизм общий, не под один класс: вторым клиентом стал журнал рекламных
	/// акций — ActionContainer (ShowHeadCompanies / ShowFirms / ShowActions)
	/// переключает ChildEntity корня так же, как AdvertTypeContainer.
	/// </summary>
	private static readonly Dictionary<string, Dictionary<string, Handler>> ClassActions = new()
	{
		// AdvertTypeContainer.DoAction: подмена ChildEntity корня (AdvertType ↔ AdvertTypeChild).
		["AdvertTypeContainer"] = new()
		{
			[AdvertTypeContainer.ActionNames.ShowTree] = (s, t) => s.Changed(((AdvertTypeContainer)t).ShowTree),
			[AdvertTypeContainer.ActionNames.ShowFlat] = (s, t) => s.Changed(((AdvertTypeContainer)t).ShowFlat),
		},
		// ActionContainer.DoAction: подмена ChildEntity корня — разбивка акций по
		// группам компаний, по фирмам или без разбивки. Какой пункт сейчас
		// недоступен, решает сам контейнер (IsActionEnabled): серым гасится
		// текущий вид, как в десктопе.
		["ActionContainer"] = new()
		{
			[ActionContainer.ActionNames.ShowHeadCompanies] = (s, t) => s.Changed(((ActionContainer)t).ShowHeadCompanies),
			[ActionContainer.ActionNames.ShowFirms] = (s, t) => s.Changed(((ActionContainer)t).ShowFirms),
			[ActionContainer.ActionNames.ShowActions] = (s, t) => s.Changed(((ActionContainer)t).ShowActions),
		},
		// HeadCompanyWithActions.DoAction: то же у узла группы компаний — дети фирмы или
		// акции (в журнале удалённых — удалённые). Погашен текущий вид (IsActionEnabled).
		// BalanceStatRow.DoAction: из строки журнала бонусов — журнал подтверждённых акций с
		// отбором по строке (в десктопе — новое окно, здесь — переход на экран).
		["BalanceStatRow"] = new()
		{
			[Merlin.Classes.BonusStatRow.OpenActionJournalAction] = (s, t) => s.OpenActionJournal((PresentationObject)t),
		},
		// BillRegisterRow.DoAction: из строки реестра счетов — журнал подтверждённых акций (акция активирована)
		// или макетов (макет) с отбором по № акции; в десктопе — новое окно, здесь — переход на экран.
		["BillRegisterRow"] = new()
		{
			[Merlin.Classes.BillRegisterRowActions.OpenActionJournalAction] = (s, t) => s.OpenBillRegisterActionJournal((PresentationObject)t),
		},
		// FirmBalance.DoAction: «Перейти к балансу для фирмы» у строки «Баланса для всех фирм» —
		// экран «Баланс для фирмы» с этой фирмой; в десктопе — новое окно, здесь — переход.
		["FirmBalanceIssues"] = new()
		{
			[FirmBalanceJumpAction] = (s, t) => s.OpenFirmBalance((Merlin.Classes.FirmBalance)t),
		},
		// AdvertType.AssignNew: «Добавить» у предмета рекламы — новый дочерний предмет с
		// родителем-этим (общий AssignNew родителя не проставляет).
		["AdvertType"] = new()
		{
			[Constants.EntityActions.AssignNew] = (s, t) => s.AddChildAdvertType((Merlin.Classes.AdvertType)t),
		},
		// PackageDiscountPriceList.AssignNew: пока станций нет — карточка станций галочками с
		// типами кампаний (PackDiscountRadiostations), затем — обычная карточка одной станции.
		["PackageDiscountPriceList"] = new()
		{
			[Constants.EntityActions.AssignNew] = (s, t) => s.AddPackageDiscountStations((PresentationObject)t),
		},
		// ComboModuleContainer.AssignNew: «Добавить» у комбо-модуля — состав галочками по
		// каталогу модулей активных станций (как «Редактировать рекламные окна»).
		["ComboModuleContainer"] = new()
		{
			[Constants.EntityActions.AssignNew] = (s, t) => s.EditComboModuleComposition((PresentationObject)t),
		},
		// ModulePricelist.DoAction: «Редактировать рекламные окна» — тарифы станции галочками,
		// уже входящие в модуль отмечены; новые отметки добавляются, снятые — удаляются.
		// «Клонировать» — CloneTariffList десктопа: CreateCloneDraft (sourceModulePriceListID, прайс-лист станции
		// нового периода) + карточка, то есть общий Clone. Своя запись обязательна: иначе пункт ловит
		// ClassActions["Pricelist"] (предок через MassmediaPricelist) — ApplyClone без источника, и
		// ModulePricelistIUD всегда отказывает.
		["ModulePricelist"] = new()
		{
			[Merlin.Classes.ModuleTariffList.EditAction] = (s, t) => s.EditModuleTariffs((PresentationObject)t),
			[Constants.EntityActions.Clone] = (s, t) => s.Clone(t),
		},
		// PackModulePricelist.AssignExisting: «Добавить модуль в пакет» — новая строка
		// «Модули пакетного модуля» (135) с прайс-листом пакета, карточкой.
		// «Клонировать» — CloneContent десктопа (CreateCloneDraft с sourcePricelistID + карточка); без своей записи
		// ClassActions["Pricelist"] звал ApplyClone без источника, и PackModulePricelistIUD создавал пакет без содержимого.
		["PackModulePricelist"] = new()
		{
			[Constants.EntityActions.AssignExisting] = (s, t) => s.AddModuleToPack((Merlin.Classes.PackModulePricelist)t),
			[Constants.EntityActions.Clone] = (s, t) => s.Clone(t),
		},
		// Protector, User.DoAction (User.WinForms.cs): права, пункты меню, группы и коэффициенты пользователя
		// (ObjectActions.Protector.cs). Только администратору — проверка сервера AdminScreens.EnsureAllowed.
		["User"] = new()
		{
			["EditUserAdditionalRights"] = (s, t) => s.EditUserRights((Protector.Domain.User)t),
			["EditUserAdditionalMenus"] = (s, t) => s.EditUserMenus((Protector.Domain.User)t),
			["Groups"] = (s, t) => s.ShowUserGroups((Protector.Domain.User)t),
			["EditDiscount"] = (s, t) => s.EditUserDiscounts((Protector.Domain.User)t),
		},
		// Protector, Group.DoAction (Group.WinForms.cs): пользователи, пункты меню и права группы, переключение списка
		// справа (ObjectActions.Protector.cs). Только администратору — проверка сервера AdminScreens.EnsureAllowed.
		["Group"] = new()
		{
			[Constants.EntityActions.AssignNew] = (s, t) => s.AddNewGroupUser((Protector.Domain.Group)t),
			[Constants.EntityActions.AssignExisting] = (s, t) => s.AddExistingGroupUser((Protector.Domain.Group)t),
			["EditMenuAccess"] = (s, t) => s.EditGroupMenus((Protector.Domain.Group)t),
			["EditGroupRights"] = (s, t) => s.EditGroupRights((Protector.Domain.Group)t),
			["ShowGroupMembers"] = (_, t) => Task.FromResult(ShowGroupList((Protector.Domain.Group)t, rights: false)),
			["ShowGroupRights"] = (_, t) => Task.FromResult(ShowGroupList((Protector.Domain.Group)t, rights: true)),
		},
		// GroupMember.Detach (GroupMember.WinForms.cs): «Удалить из группы» своим вопросом. Остальные пункты участника —
		// пункты пользователя выше (GroupMember наследует User).
		["GroupMember"] = new()
		{
			[Constants.EntityActions.Detach] = (s, t) => s.DetachGroupMember((Protector.Domain.GroupMember)t),
		},
		// HeadCompany.DoAction: «Редактировать дочерние фирмы» — добавить фирмы в группу
		// компаний (выбранные уходят из своих групп; опустевшая группа исчезает).
		["HeadCompany"] = new()
		{
			["EditFirms"] = (s, t) => s.EditHeadCompanyFirms((Merlin.Classes.HeadCompany)t),
		},
		["HeadCompanyWithActions"] = new()
		{
			[Merlin.Classes.HeadCompanyView.ShowFirmsAction] = (s, t) => s.Changed(() => Merlin.Classes.HeadCompanyView.ShowFirms((PresentationObject)t)),
			[Merlin.Classes.HeadCompanyView.ShowActionsAction] = (s, t) => s.Changed(() => Merlin.Classes.HeadCompanyView.ShowActions((PresentationObject)t)),
		},
		// PackModuleIssue.DoAction: «Прослушать ролик» — MediaControl.Current.Play(this), в вебе —
		// общий проигрыватель (RollerPlayback). Ловит и выпуск пакета в CampaignForm (1247).
		["PackModuleIssue"] = new()
		{
			[Constants.Actions.PlayRoller] = (s, t) => s.PlayRoller((PresentationObject)t),
			// «Изменить предмет рекламы» — у пакета со своим роликом (PackModuleIssue.IsActionEnabled), ядро —
			// CommonRollerAdvertType. Позиции и замена ролика у пакета серые: на данных не используются.
			[Merlin.Classes.CommonRollerAdvertType.ActionName] = (s, t) => s.ChangeCommonRollerAdvertType((PresentationObject)t),
		},
		// CampaignModule.WinForms.cs, DoAction: «Изменить предмет рекламы» у ролика модульной кампании в дне (215) —
		// у модуля со своим роликом. Замена ролика и «Прослушать» — от CampaignRoller ниже.
		["CampaignModuleRollerInsideDay"] = new()
		{
			[Merlin.Classes.CommonRollerAdvertType.ActionName] = (s, t) => s.ChangeCommonRollerAdvertType((PresentationObject)t),
		},
		// Announcement.DoAction: «Пометить как прочтенное». Доступность гасит
		// Announcement.IsActionEnabled (у прочитанного — серый).
		["Announcement"] = new()
		{
			[Merlin.Classes.Announcement.ActionNames.MarkAsRead] = (s, t) => s.Changed(((Merlin.Classes.Announcement)t).MarkAsRead),
		},
		// PackageDiscount.DoAction: «Добавить прайс-лист» — это AssignNew с временно
		// подменённой дочерней сущностью (у пакетной скидки их две: прайс-листы и
		// радиостанции). Подмена возвращается назад и при отказе от карточки — в
		// десктопе это следующая строка после base.DoAction, здесь finally.
		["PackageDiscount"] = new()
		{
			[Merlin.Classes.PackageDiscount.ActionNames.AssignPriceList] = async (s, t) =>
			{
				var discount = (Merlin.Classes.PackageDiscount)t;
				Entity previous = discount.ChildEntity;
				discount.ChildEntity = EntityManager.GetEntity((int)Merlin.Entities.PackageDiscountPriceLists);
				try
				{
					return await s.AssignNew(discount);
				}
				finally
				{
					discount.ChildEntity = previous;
				}
			},
		},
		// Pricelist.DoAction: диалог дат/режима, затем ApplyClone/ApplyMassClone —
		// не тот же жест, что общий Clone (PresentationObject.CreateCloneDraft +
		// карточка). Регистрация под именем базового класса "Pricelist" ловит всех
		// наследников Pricelist: MassmediaPricelist (80) и SponsorPricelist (12) — у обоих в
		// метаданных объявлен Clone, а MassClone есть только у 80 — второе имя для 12 в
		// ActionList просто не появится. У ModulePricelist (83) и PackModulePricelist (134)
		// жест другой (CreateCloneDraft + карточка) — их собственные записи Clone выше
		// перекрывают эту (FindHandler идёт от производного класса к базовым). Перекрывает собой общий Generic[Clone]
		// (ClassActions проверяется раньше него в FindHandler), CreateCloneDraft
		// у Pricelist поэтому не трогаем.
		["Pricelist"] = new()
		{
			[Constants.EntityActions.Clone] = (s, t) => s.ClonePricelist((Merlin.Classes.Pricelist)t, massFlag: false),
			[Merlin.Classes.Pricelist.ActionNames.MassClone] = (s, t) => s.ClonePricelist((Merlin.Classes.Pricelist)t, massFlag: true),
		},
		// MassmediaPricelist.WinForms.cs, DoAction: «Добавить тариф массово» — именованный
		// паспорт TariffMass (см. NamedPassportDialog), не CreateCloneDraft. Класс
		// MassmediaPricelist сам internal (см. комментарий у ["Pricelist"] выше про
		// internal-наследников Pricelist), поэтому цель — публичный базовый тип.
		// Работа с рекламными окнами — остальные ветки того же DoAction. Цель — копия
		// прайс-листа с дочерней сущностью «Рекламное окно» (PricelistWindows.ForWindows):
		// только в таком виде MassmediaPricelist.IsActionEnabled эти пункты разрешает.
		// Вызываются с вкладки «Рекламные окна» (TariffWindowsView) и из меню узла дерева —
		// там доступность проверяется по той же копии (PricelistWindows.EnabledCheckTarget).
		["MassmediaPricelist"] = new()
		{
			["AddTariffsMass"] = (s, t) => s.AddTariffsMass((Merlin.Classes.Pricelist)t),
			[Merlin.Classes.PricelistPrices.ActionName] = (s, t) => s.ChangeTariffPrices(t),
			[Merlin.Classes.PricelistWindows.ActionNames.GenerateWindows] = (s, t) => s.GenerateWindows(t),
			[Merlin.Classes.PricelistWindows.ActionNames.DeleteGeneratedWindows] = (s, t) => s.DeleteGeneratedWindows(t, null),
			[Merlin.Classes.PricelistWindows.ActionNames.DisabledTariffWindows] = (s, t) =>
				s.ChangeWindowsStatus(t, Merlin.Classes.PricelistWindows.ActionNames.DisabledTariffWindows, Tr.T("Запретить вносить выпуски в окна")),
			[Merlin.Classes.PricelistWindows.ActionNames.EnabledTariffWindows] = (s, t) =>
				s.ChangeWindowsStatus(t, Merlin.Classes.PricelistWindows.ActionNames.EnabledTariffWindows, Tr.T("Разрешить вносить выпуски в окна")),
			[Merlin.Classes.PricelistWindows.ActionNames.MarkWindows] = (s, t) =>
				s.ChangeWindowsStatus(t, Merlin.Classes.PricelistWindows.ActionNames.MarkWindows, Tr.T("Пометить окна цветом")),
			[Merlin.Classes.PricelistWindows.ActionNames.UnmarkWindows] = (s, t) =>
				s.ChangeWindowsStatus(t, Merlin.Classes.PricelistWindows.ActionNames.UnmarkWindows, Tr.T("Снять пометку окон цветом")),
		},
		// Tariff.WinForms.cs, DoAction: «Изменить похожие тарифы» — второй именованный
		// паспорт (TariffMassEdit). "Clone" у Tariff не задет: ClassActions проверяется по
		// имени действия, а не класса целиком, поэтому общий Generic[Clone] (CreateCloneDraft)
		// по-прежнему обслуживает «Клонировать» этого же класса.
		["Tariff"] = new()
		{
			["EditSimilarTariffs"] = (s, t) => s.EditSimilarTariffs((Merlin.Classes.Tariff)t),
			["CloneTariffsMass"] = (s, t) => s.CloneTariffsMass((Merlin.Classes.Tariff)t),
		},
		// CampaignRoller.WinForms.cs, DoAction: «Заменить рекламный ролик» — именованный
		// паспорт RollerSubstitute (дерево выпусков — treeselector). Ловит и
		// CampaignRollerInsideDay (97, ролик под датой в журнале акций): поиск идёт по
		// базовым классам. Выпуск ролика (98) и выпуск модуля (130) — другие классы со
		// своей заменой одного выпуска, сюда не попадают. Сам класс internal, поэтому
		// цель — PresentationObject, а операция — публичный RollerSubstitution.
		// «Прослушать ролик» — как у PackModuleIssue выше; у пустышки пункт серый
		// (CampaignRoller.IsActionEnabled). Наследники — ролики внутри дня (97, 215).
		["CampaignRoller"] = new()
		{
			[Constants.Actions.Substitute] = (s, t) => s.SubstituteRoller((PresentationObject)t),
			[Constants.Actions.PlayRoller] = (s, t) => s.PlayRoller((PresentationObject)t),
		},
		// ActionRollerInStatJournal.WinForms.cs, DoAction: «Назначить предмет рекламы» у
		// строки «Журнала использования роликов» (139). Ролик акции (ActionRoller) с тем же
		// именем действия — другой класс со своим диалогом, сюда не попадает и остаётся
		// серым. Класс internal — операция в публичном RollerStatisticQuery.
		["ActionRollerInStatJournal"] = new()
		{
			[Merlin.Classes.Action.ActionNames.SetAdvertType] = (s, t) => s.SetRollerAdvertType((PresentationObject)t),
		},
		// PaymentCommon.WinForms.cs, DoAction: «Выбрать акции для оплаты» (PaymentCandidatesForm) —
		// в «Журнале оплат». Доступность — PaymentCommon.IsActionEnabled (платёж не распределён).
		["PaymentCommon"] = new()
		{
			[Merlin.Classes.PaymentCommon.ActionNames.SelectActionsToPay] = (s, t) => s.SelectActionsToPay((Merlin.Classes.PaymentCommon)t),
		},
		// Action.WinForms.cs, DoAction: смена фирмы-заказчика и создателя акции.
		["Action"] = new()
		{
			[Merlin.Classes.Action.ActionNames.ChangeFirm] = (s, t) => s.ChangeFirm((Merlin.Classes.Action)t),
			[Merlin.Classes.Action.ActionNames.ChangeCreator] = (s, t) => s.ChangeCreator((Merlin.Classes.Action)t),
			// «Назначить предмет рекламы или заменить ролик» — окно роликов акции (журнал 1244).
			[Merlin.Classes.Action.ActionNames.SetAdvertType] = (s, t) => s.EditActionRollers((Merlin.Classes.Action)t),
			// Документы из Word-шаблонов агентства (docs/tasks/web-reports.md §8), ObjectActions.Documents.cs.
			[Merlin.Classes.Action.ActionNames.PrintContract] = (s, t) => s.PrintActionDocument((Merlin.Classes.Action)t, Merlin.Classes.Documents.DocumentKind.Contract),
			[Merlin.Classes.Action.ActionNames.PrintSponsorContract] = (s, t) => s.PrintActionDocument((Merlin.Classes.Action)t, Merlin.Classes.Documents.DocumentKind.SponsorContract),
			[Merlin.Classes.Action.ActionNames.PrintBillContract] = (s, t) => s.PrintActionDocument((Merlin.Classes.Action)t, Merlin.Classes.Documents.DocumentKind.BillContract),
			[Merlin.Classes.Action.ActionNames.PrintBill] = (s, t) => s.PrintActionDocument((Merlin.Classes.Action)t, Merlin.Classes.Documents.DocumentKind.Bill),
			[Merlin.Classes.Action.ActionNames.PrintBillByMounth] = (s, t) => s.PrintActionDocument((Merlin.Classes.Action)t, Merlin.Classes.Documents.DocumentKind.Bill, byMonth: true),
		},
		// Firm.WinForms.cs, DoAction: договор из карточки фирмы, без акции (ObjectActions.Documents.cs).
		["Firm"] = new()
		{
			[Merlin.Classes.Action.ActionNames.PrintContract] = (s, t) => s.PrintFirmContract((Merlin.Classes.Firm)t, Merlin.Classes.Documents.DocumentKind.Contract),
			[Merlin.Classes.Action.ActionNames.PrintSponsorContract] = (s, t) => s.PrintFirmContract((Merlin.Classes.Firm)t, Merlin.Classes.Documents.DocumentKind.SponsorContract),
		},
		// ActionOnMassmedia.WinForms.cs, DoAction: операции журнала акций, которые решаются
		// вопросом, выбором из списка или небольшим окном. «Восстановить» ловит и удалённую акцию
		// (ActionDeleted — наследник). «Разделить кампании» и клон — следующая партия.
		// «Редактировать» и карточка (в десктопе обе открывают ActionForm) — страница акции
		// /action/{id} (docs/tasks/web-action-forms.md, этап 1); без права «Редактировать» она
		// открывается на просмотр, поэтому карточка доступна всем, кому акция видна (IsEnabled).
		["ActionOnMassmedia"] = new()
		{
			[Constants.EntityActions.Edit] = (s, t) => s.OpenActionPage((Merlin.Classes.ActionOnMassmedia)t),
			[Constants.EntityActions.ShowPassport] = (s, t) => s.OpenActionPage((Merlin.Classes.ActionOnMassmedia)t),
			[ActionPropertiesName] = (s, t) => s.OpenPassport(t),
			[Merlin.Classes.Action.ActionNames.Recalculate] = (s, t) => s.RecalculateAction((Merlin.Classes.ActionOnMassmedia)t),
			[Merlin.Classes.Action.ActionNames.Deactivate] = (s, t) => s.DeactivateAction((Merlin.Classes.ActionOnMassmedia)t),
			[Merlin.Classes.Action.ActionNames.Merge] = (s, t) => s.MergeActions((Merlin.Classes.ActionOnMassmedia)t),
			[Merlin.Classes.Action.ActionNames.SplitAction] = (s, t) => s.SplitAction((Merlin.Classes.ActionOnMassmedia)t),
			[Merlin.Classes.Action.ActionNames.Clone] = (s, t) => s.CloneAction((Merlin.Classes.ActionOnMassmedia)t),
			[Merlin.Classes.Action.ActionNames.ActionRollers] = (s, t) => s.ShowActionRollers((Merlin.Classes.ActionOnMassmedia)t),
			[Merlin.Classes.Action.ActionNames.Restore] = (s, t) => s.RestoreAction((Merlin.Classes.ActionOnMassmedia)t),
			[Merlin.Classes.Action.ActionNames.ChangePaymentTypeMass] = (s, t) => s.ChangePaymentTypeMass((Merlin.Classes.ActionOnMassmedia)t),
			[Merlin.Classes.Action.ActionNames.ChangeAgencyMass] = (s, t) => s.ChangeAgencyMass((Merlin.Classes.ActionOnMassmedia)t),
			// «Эфирные справки» по всем кампаниям акции, один zip-архив (ObjectActions.Documents.cs).
			[Merlin.Classes.Action.ActionNames.PrintOnAirInquireMass] = (s, t) => s.PrintOnAirInquireMass((Merlin.Classes.ActionOnMassmedia)t),
			[Merlin.Classes.Action.ActionNames.Activate] = (s, t) => s.ActivateAction((Merlin.Classes.ActionOnMassmedia)t, isTest: false),
			[Merlin.Classes.Action.ActionNames.ActivateTest] = (s, t) => s.ActivateAction((Merlin.Classes.ActionOnMassmedia)t, isTest: true),
		},
		// Campaign.WinForms.cs, DoAction: смена агентства и типа оплаты кампании — у всех
		// видов кампаний (линейная, модульная, спонсорская, пакетная). Класс internal —
		// вход через CampaignChange.
		["Campaign"] = new()
		{
			// CampaignPart.DoAction(Delete): удалить, пересчитать акцию, сказать о цене. Остальные
			// наследники CampaignPart — запись «CampaignPart» ниже.
			[Constants.EntityActions.Delete] = (s, t) => s.DeleteCampaign((PresentationObject)t),
			// «Редактировать» (десктоп — CampaignForm): размещение на странице акции — у линейной
			// вкладка «Рекламные окна» (web-action-forms.md, этап 2), у модульной — «Модули» (этап 6);
			// у спонсорской и пакетной пункт серый (ClassActionApplies).
			[Constants.EntityActions.Edit] = (s, t) => s.OpenCampaignPlacement((PresentationObject)t),
			[Merlin.Classes.CampaignChange.ChangeAgencyAction] = (s, t) => s.ChangeCampaignAgency((PresentationObject)t),
			[Merlin.Classes.CampaignChange.ChangePaymentTypeAction] = (s, t) => s.ChangeCampaignPaymentType((PresentationObject)t),
			[Merlin.Classes.CampaignChange.PrintTransfersAction] = (s, t) => s.ShowCampaignTransfers((PresentationObject)t),
			// Эфирная справка из Word-шаблона агентства (ObjectActions.Documents.cs): кампания на станции и пакетный модуль.
			[Merlin.Classes.Documents.ClientDocuments.PrintOnAirInquireAction] = (s, t) => s.PrintOnAirInquire((PresentationObject)t),
			// Переключение узла кампании в дереве (дни / ролики / пакетные модули) — как у
			// ActionContainer: сменилась дочерняя сущность, узел перечитывается. Доступность
			// (только дерево, не текущий вид) решает IsActionEnabled кампании.
			[Merlin.Classes.CampaignChange.ShowDaysAction] = (s, t) => s.Changed(() => Merlin.Classes.CampaignChange.ShowDays((PresentationObject)t)),
			[Merlin.Classes.CampaignChange.ShowRollersAction] = (s, t) => s.Changed(() => Merlin.Classes.CampaignChange.ShowRollers((PresentationObject)t)),
			[Merlin.Classes.CampaignChange.ShowPackModulesAction] = (s, t) => s.Changed(() => Merlin.Classes.CampaignChange.ShowPackModules((PresentationObject)t)),
		},
		// ProgramPartOfSponsorCampaign / RollerPartOfSponsorCampaign, DoAction: узлы частей
		// спонсорской кампании («Программы для спонсоров» / «Рекламные ролики») — переключатели
		// вида (дни выхода ↔ программы / ролики), как у кампании: сменилась дочерняя сущность,
		// узел перечитан. Погашен текущий вид (IsActionEnabled части). Классы internal —
		// вход через SponsorCampaignPartView.
		["ProgramPartOfSponsorCampaign"] = new()
		{
			[Merlin.Classes.SponsorCampaignPartView.ShowDaysAction] = (s, t) => s.SwitchSponsorPartView(t, Merlin.Classes.SponsorCampaignPartView.ShowDaysAction),
			[Merlin.Classes.SponsorCampaignPartView.ShowProgramsAction] = (s, t) => s.SwitchSponsorPartView(t, Merlin.Classes.SponsorCampaignPartView.ShowProgramsAction),
			// «Назначить предмет рекламы выпускам спонсорских программ» — именованный паспорт
			// ChangeAdvertTypeForSponsorIssues: предмет рекламы + дерево «день → выпуски».
			[Merlin.Classes.SponsorCampaignPartView.SetAdvertTypeAction] = (s, t) => s.SetSponsorIssuesAdvertType((PresentationObject)t),
			// «Редактировать выпуски программ для спонсоров» (151) — вкладка «Спонсорство» страницы акции (этап 7).
			[Merlin.Classes.SponsorCampaignPartView.EditIssuesAction] = (s, t) => s.OpenSponsorPlacement((PresentationObject)t),
		},
		["RollerPartOfSponsorCampaign"] = new()
		{
			[Merlin.Classes.SponsorCampaignPartView.ShowDaysAction] = (s, t) => s.SwitchSponsorPartView(t, Merlin.Classes.SponsorCampaignPartView.ShowDaysAction),
			[Merlin.Classes.SponsorCampaignPartView.ShowRollersAction] = (s, t) => s.SwitchSponsorPartView(t, Merlin.Classes.SponsorCampaignPartView.ShowRollersAction),
			// «Редактировать в эфир рекламных роликов» (481) — та же вкладка: бонусные ролики под полосой программ.
			[Merlin.Classes.SponsorCampaignPartView.EditIssuesAction] = (s, t) => s.OpenSponsorPlacement((PresentationObject)t),
		},
		// Строки частей в списке справа от узла спонсорской кампании: сущность 79 (SponsorProgramPart) в Init переключается
		// на 86/87, а класс остаётся обёрткой — те же 151/481, что у узлов дерева.
		["SponsorProgramPart"] = new()
		{
			[Merlin.Classes.SponsorCampaignPartView.EditIssuesAction] = (s, t) => s.OpenSponsorPlacement((PresentationObject)t),
		},
		// CampaignPart.DoAction(Delete) у узлов дерева кампании: дни, ролики, модули, пакетные модули,
		// спонсорские программы, выпуски программ и пакетов. Процедура DeleteItem по метаданным, пересчёт
		// акции одной транзакцией, сообщение о цене — CampaignIssuesDeletion. Свои «Удалить» у Campaign,
		// RollerIssue и ModuleIssue перекрывают эту (FindHandler идёт от производного класса к базовым).
		["CampaignPart"] = new()
		{
			[Constants.EntityActions.Delete] = (s, t) => s.DeleteCampaignPart((PresentationObject)t),
			// Campaign.DeleteIssues (CampaignDaysForm) у линейной и модульной кампании, ролика кампании, модуля кампании,
			// роликов и программ спонсорской (программы — этап 7.4); у пакетных пункт серый (ClassActionApplies).
			[Merlin.Classes.CampaignIssuesDeletion.DeleteIssuesAction] = (s, t) => s.DeleteCampaignIssues((PresentationObject)t),
			// CampaignPart.ChangePositions (ChangePositioningForm) — у тех же объектов, кроме программ спонсорской (у них
			// пункта нет); у пакетных серый (ClassActionApplies).
			[Merlin.Classes.CampaignPositionChange.ActionName] = (s, t) => s.ChangePositions((PresentationObject)t),
		},
		// CampaignDay.WinForms.cs, DoAction: «Перенос дня» — дни линейной, модульной и пакетной
		// кампании (ModuleCampaignDay, CampaignPackDay — наследники). Вход — CampaignDayTransfer.
		["CampaignDay"] = new()
		{
			[Merlin.Classes.CampaignDayTransfer.TransferAction] = (s, t) => s.TransferDay((PresentationObject)t),
		},
		// Issue.DoAction и CampaignPart.DoAction у выпуска ролика (98) — меню «Выходы в эфир этой
		// кампании» на вкладке «Рекламные окна»: позиция в блоке, замена ролика, удаление. Запись,
		// пересчёт акции и права — RollerIssueChange; после действия — сообщение о цене акции, как
		// в десктопе. Доступность — Issue.IsActionEnabled (права и текущая позиция).
		["RollerIssue"] = new()
		{
			[Merlin.Classes.RollerIssueChange.SetFirstAction] = (s, t) => s.SetIssuePosition((PresentationObject)t, Merlin.Classes.RollerIssueChange.SetFirstAction),
			[Merlin.Classes.RollerIssueChange.SetSecondAction] = (s, t) => s.SetIssuePosition((PresentationObject)t, Merlin.Classes.RollerIssueChange.SetSecondAction),
			[Merlin.Classes.RollerIssueChange.SetLastAction] = (s, t) => s.SetIssuePosition((PresentationObject)t, Merlin.Classes.RollerIssueChange.SetLastAction),
			[Merlin.Classes.RollerIssueChange.SetUnknownAction] = (s, t) => s.SetIssuePosition((PresentationObject)t, Merlin.Classes.RollerIssueChange.SetUnknownAction),
			[Merlin.Classes.RollerIssueChange.SubstituteAction] = (s, t) => s.SubstituteIssueRoller((PresentationObject)t),
			[Constants.EntityActions.Delete] = (s, t) => s.DeleteIssue((PresentationObject)t),
		},
		// Issue.DoAction, ModuleIssue.DoAction и CampaignPart.DoAction у выпуска модуля (130) — узел выпуска под днём модульной
		// кампании в дереве журнала акций и список «Выпуски модуля» панели места вкладки «Модули» (web-action-forms.md, подэтап
		// 6.5). Запись, права и пересчёт — ModuleIssueChange по номеру выпуска (строка читается заново); доступность — его
		// EnabledActions (IsEnabled). «Удалить» отсюда — без В-21 (кампаний «создана здесь» нет); вкладка «Модули» зовёт
		// DeleteModuleIssue сама, со своим набором.
		["ModuleIssue"] = new()
		{
			[Merlin.Classes.ModuleIssueChange.SetFirstAction] = (s, t) => s.SetModuleIssuePosition((PresentationObject)t, Merlin.Classes.ModuleIssueChange.SetFirstAction),
			[Merlin.Classes.ModuleIssueChange.SetSecondAction] = (s, t) => s.SetModuleIssuePosition((PresentationObject)t, Merlin.Classes.ModuleIssueChange.SetSecondAction),
			[Merlin.Classes.ModuleIssueChange.SetLastAction] = (s, t) => s.SetModuleIssuePosition((PresentationObject)t, Merlin.Classes.ModuleIssueChange.SetLastAction),
			[Merlin.Classes.ModuleIssueChange.SetUnknownAction] = (s, t) => s.SetModuleIssuePosition((PresentationObject)t, Merlin.Classes.ModuleIssueChange.SetUnknownAction),
			[Merlin.Classes.ModuleIssueChange.SubstituteAction] = (s, t) => s.SubstituteModuleIssueRoller((PresentationObject)t),
			[Merlin.Classes.ModuleIssueChange.DeleteAction] = async (s, t) =>
				await s.DeleteModuleIssue((PresentationObject)t, new HashSet<int>(), null, null) ? ActionEffect.Deleted : ActionEffect.None,
		},
		// ActionRoller.WinForms.cs, DoAction: строки окна роликов акции. CommonRoller (ролик
		// «для всех фирм») — наследник, отличие внутри ActionRollerChange.SetAdvertType.
		["ActionRoller"] = new()
		{
			[Merlin.Classes.ActionRollerChange.SetAdvertTypeAction] = (s, t) => s.SetActionRollerAdvertType((PresentationObject)t),
			[Merlin.Classes.ActionRollerChange.SubstituteAction] = (s, t) => s.SubstituteActionRoller((PresentationObject)t),
		},
	};

	private async Task<ActionEffect> Changed(Action apply)
	{
		await _busy.RunAsync(apply);
		return ActionEffect.Changed;
	}

	private Task<ActionEffect> SwitchSponsorPartView(object part, string actionName) =>
		Changed(() => Merlin.Classes.SponsorCampaignPartView.SwitchView((PresentationObject)part, actionName));

	/// <summary>
	/// ProgramPartOfSponsorCampaign.SetAdvertType — веб-аналог SponsorCampaignSetAdertTypeForm:
	/// именованный паспорт с данными своей процедуры (CampaignDaysTreePassport), проверки и
	/// запись — ядро. Черновик — носитель значений паспорта (выпуск программы), сама часть
	/// кампании не трогается: отметки дерева лежат значением поля.
	/// </summary>
	private async Task<ActionEffect> SetSponsorIssuesAdvertType(PresentationObject programs)
	{
		DataSet data = await _busy.RunAsync(() => Merlin.Classes.SponsorCampaignPartView.LoadAdvertTypeData(programs));
		PresentationObject template = EntityManager.GetEntity((int)Merlin.Entities.ProgramIssue).NewObject;
		template[Merlin.Classes.SponsorCampaignPartView.NameWithGroupField] = Merlin.Classes.SponsorCampaignPartView.AdvertTypeCaption(programs);

		List<int> issueIds = new();
		int advertTypeId = 0;
		bool ok = await _namedPassports.ShowAsync(template, Merlin.Classes.SponsorCampaignPartView.AdvertTypePassport,
			Tr.T("Предметы рекламы"), isNew: false,
			values =>
			{
				values.TryGetValue(Merlin.Classes.SponsorCampaignPartView.AdvertTypeField, out object? advertType);
				string? error = Merlin.Classes.SponsorCampaignPartView.ValidateAdvertType(advertType,
					TreeSelection.AddedIDsOf(values, Merlin.Classes.SponsorCampaignPartView.DaysField), out issueIds);
				if (error == null)
					advertTypeId = Convert.ToInt32(advertType);
				return error;
			},
			_ => Merlin.Classes.SponsorCampaignPartView.ApplyAdvertType(programs, issueIds, advertTypeId),
			data);
		return ok ? ActionEffect.Changed : ActionEffect.None;
	}

	/// <summary>
	/// Campaign.DeleteIssues — веб-аналог CampaignDaysForm: паспорт CampaignDaysDelete, смена «Позиция:» перечитывает
	/// дерево (отметки сбрасываются), запись и пересчёт — ядро CampaignIssuesDeletion. После — таблица отказов, как
	/// десктопный журнал «Ошибки удаления», затем сообщение о цене акции. Эффект: у ролика и модуля узел может
	/// исчезнуть — перечитывается родитель, иначе сам узел.
	/// </summary>
	private async Task<ActionEffect> DeleteCampaignIssues(PresentationObject target)
	{
		string action = Merlin.Classes.CampaignIssuesDeletion.DeleteIssuesAction;
		string title = Tr.T(target.Entity.ActionList?.FirstOrDefault(a => a.Name == action)?.Alias ?? action);
		var scope = await _busy.RunAsync(() => Merlin.Classes.CampaignIssuesDeletion.OpenIssuesDeletion(target));
		// Черновик — носитель значений паспорта; в десктопе ChildEntity кампании на время окна — CampaignDay.
		PresentationObject template = EntityManager.GetEntity((int)Merlin.Entities.CampaignDay).NewObject;
		template["radiostation"] = scope.Station;
		template["campaignType"] = Tr.T(scope.CampaignTypeName);

		List<int> issueIds = new();
		Merlin.Classes.CampaignIssuesDeletion.Result? result = null;
		// Заголовок — название пункта (UI_RULES 2.5): у модульной «Удалить выпуски рекламных модулей» и т. д.
		bool ok = await _namedPassports.ShowAsync(template, Merlin.Classes.CampaignIssuesDeletion.PassportName,
			title, isNew: false,
			values => Merlin.Classes.CampaignIssuesDeletion.Validate(
				TreeSelection.AddedIDsOf(values, Merlin.Classes.CampaignIssuesDeletion.DaysField), out issueIds),
			_ => result = Merlin.Classes.CampaignIssuesDeletion.DeleteIssues(scope, issueIds),
			scope.Data,
			fieldChanged: name =>
			{
				if (name == Merlin.Classes.CampaignIssuesDeletion.PositionField)
					scope.Reload(template[name]);
			},
			okText: Tr.T("Удалить"));
		if (!ok || result == null)
			return ActionEffect.None;

		if (result.Batch.Failed > 0)
			await _tables.ShowAsync(Tr.Format("Удалено выпусков: {0}, не удалено: {1}", result.Batch.Done, result.NotDone), result.Batch.Errors,
				new Entity.Attribute("name", "Выпуск", "nvarchar"), // i18n-ok: Alias переводится при показе (ObjectList)
				new Entity.Attribute("description", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)
		if (result.PriceMessage != null)
			await ShowInfo(title, result.PriceMessage);
		return result.Batch.Done == 0 ? ActionEffect.None : scope.ReloadsParent ? ActionEffect.SiblingAdded : ActionEffect.Changed;
	}

	/// <summary>
	/// CampaignPart.ChangePositions — веб-аналог ChangePositioningForm: паспорт IssueChangePositioning, смена «Показать:»
	/// перечитывает дерево (отметки сбрасываются), запись и пересчёт — ядро CampaignPositionChange. После — сообщение о цене
	/// акции, затем таблица отказов (порядок десктопа: пересчёт, потом журнал ошибок). Эффект Changed — FireContainerRefreshed.
	/// </summary>
	private async Task<ActionEffect> ChangePositions(PresentationObject target)
	{
		string title = Tr.T("Изменить позиционирование");
		var change = await _busy.RunAsync(() => Merlin.Classes.CampaignPositionChange.Open(target));
		PresentationObject template = EntityManager.GetEntity((int)Merlin.Entities.Issue).NewObject;
		foreach (KeyValuePair<string, object> p in change.PassportValues())
			template[p.Key] = p.Value;

		List<int> issueIds = new();
		int position = 0;
		Merlin.Classes.CampaignPositionChange.Result? result = null;
		bool ok = await _namedPassports.ShowAsync(template, Merlin.Classes.CampaignPositionChange.PassportName, title, isNew: false,
			values =>
			{
				values.TryGetValue(Merlin.Classes.CampaignPositionChange.CurrentPositionField, out object? current);
				values.TryGetValue(Merlin.Classes.CampaignPositionChange.FuturePositionField, out object? future);
				return Merlin.Classes.CampaignPositionChange.Validate(current, future,
					TreeSelection.AddedIDsOf(values, Merlin.Classes.CampaignPositionChange.DaysField), out issueIds, out position);
			},
			_ => result = change.Apply(issueIds, position),
			change.Data,
			fieldChanged: name =>
			{
				if (name == Merlin.Classes.CampaignPositionChange.CurrentPositionField)
					change.Reload(template[name]);
			},
			okText: Tr.T("Изменить"));
		if (!ok || result == null)
			return ActionEffect.None;

		if (result.PriceMessage != null)
			await ShowInfo(title, result.PriceMessage);
		if (result.Batch.Failed > 0)
			await _tables.ShowAsync(Tr.Format("Изменено выпусков: {0}, не изменено: {1}", result.Batch.Done, result.NotDone), result.Batch.Errors,
				new Entity.Attribute("name", "Выпуск", "nvarchar"), // i18n-ok: Alias переводится при показе (ObjectList)
				new Entity.Attribute("description", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)
		return result.Batch.Done > 0 ? ActionEffect.Changed : ActionEffect.None;
	}

	/// <summary>
	/// PackModuleIssue / CampaignModuleRollerInsideDay ChangeAdvertType — веб-аналог RollerChangeAdvertTypeForm:
	/// паспорт ChangeAdvertType (предмет рекламы и дерево дней) с данными замены ролика, проверки и запись — ядро.
	/// Черновик — носитель значений паспорта, как у замены ролика. Заголовок — название пункта (UI_RULES 2.6), а
	/// не десктопное «Замена ролика». Эффект SiblingAdded — десктопный OnParentChanged(this, 1): ролик выпуска
	/// сменился на клон, перечитывать надо родителя.
	/// </summary>
	private async Task<ActionEffect> ChangeCommonRollerAdvertType(PresentationObject issue)
	{
		var change = await _busy.RunAsync(() => Merlin.Classes.CommonRollerAdvertType.For(issue));
		DataSet data = await _busy.RunAsync(change.LoadPassportData);
		PresentationObject template = EntityManager.GetEntity((int)Merlin.Entities.CampaignRoller).NewObject;
		foreach (KeyValuePair<string, object> p in change.CreatePassportParameters(data))
			template[p.Key] = p.Value;

		List<DateTime> days = new();
		int advertTypeId = 0;
		bool ok = await _namedPassports.ShowAsync(template, Merlin.Classes.CommonRollerAdvertType.PassportName,
			Tr.T("Изменить предмет рекламы"), isNew: false,
			values =>
			{
				values.TryGetValue(Merlin.Classes.CommonRollerAdvertType.AdvertTypeField, out object? advertType);
				DataTable? table = values.TryGetValue(Merlin.Classes.CommonRollerAdvertType.DaysField, out object? d) && d is TreeSelection tree
					? tree.Table : null;
				string? error = Merlin.Classes.CommonRollerAdvertType.Validate(advertType, table!,
					TreeSelection.AddedIDsOf(values, Merlin.Classes.CommonRollerAdvertType.DaysField).ToList(), out days);
				if (error == null)
					advertTypeId = Convert.ToInt32(advertType);
				return error;
			},
			_ => change.Apply(days, advertTypeId),
			data, okText: Tr.T("Изменить"));
		return ok ? ActionEffect.SiblingAdded : ActionEffect.None;
	}

	/// <summary>
	/// Предметные действия, которые десктопный DoAction класса передаёт общему.
	/// Ключ — имя класса, как и в <see cref="DesktopOverrides"/>.
	/// </summary>
	private static readonly Dictionary<string, Dictionary<string, string>> Aliases = new()
	{
		// Massmedia.WinForms.cs, DoAction: четыре пункта «Добавить …» — это
		// base.DoAction(AssignNew). Какую сущность добавлять, решает сценарий
		// дерева (ChildEntity), и доступен только пункт, совпадающий с ней
		// (Massmedia.IsActionEnabled).
		["Massmedia"] = new()
		{
			["AddSponsorProgram"] = Constants.EntityActions.AssignNew,
			["AddPriceList"] = Constants.EntityActions.AssignNew,
			["AddModule"] = Constants.EntityActions.AssignNew,
			["AssignRelease"] = Constants.EntityActions.AssignNew,
		},
	};

	/// <summary>
	/// Доменные классы, которые в десктопе переопределяют общее действие своим
	/// поведением (поиск по «override … AssignNew/ShowPassport/Delete» и по
	/// веткам DoAction на 2026-09-18). Действие у них серое, пока нет своего
	/// веб-обработчика.
	///
	/// Не включены Agency, Roller, SponsorTariff: их ShowPassport — копия
	/// базового с другим набором данных карточки, а веб грузит данные той же
	/// процедурой (LoadPassportData). Карточка SponsorTariff сверена с
	/// десктопом поле в поле (сверка десяти сущностей, этап 2).
	/// </summary>
	private static readonly Dictionary<string, string[]> DesktopOverrides = new()
	{
		// Своё удаление: пересчёт, каскад, подтверждение другим текстом. У частей кампании
		// (CampaignPart) оно уже перенесено — ClassActions проверяются раньше.
		["MasterIssue"] = new[] { Constants.EntityActions.Delete },
		// Своё обновление в DoAction.
		["SponsorProgramPart"] = new[] { Constants.EntityActions.Refresh },
	};

	/// <summary>Действия, которые выносятся иконкой прямо в строку списка.</summary>
	public static readonly string[] QuickActionNames = { Constants.EntityActions.Delete };

	// Имена полей паспортов TariffMass/TariffMassEdit (AddTariffsMass/EditSimilarTariffs
	// ниже) — те же строки, что в десктопных приватных константах
	// MassmediaPricelist.WinForms.TariffMassHourFromParam и Tariff.WinForms.MassHourFromParam
	// (и родня); своя копия здесь по той же причине, что и там — UI-половины десктопа
	// в веб-сборку не попадают.
	private const string MassMinuteParam = "tariffMinute";
	private const string MassHourFromParam = "hourFrom";
	private const string MassHourToParam = "hourTo";
	private const string MassHintParam = "massEditHint";
	private const string MassDaysHintParam = "massDaysHint";

	// ---------- Меню ----------

	/// <summary>
	/// Меню для объекта: строки списка (PresentationObject) или узла дерева
	/// (PresentationObject или корневой FakeContainer).
	/// </summary>
	public IReadOnlyList<ActionMenuItem> BuildMenu(object target, ViewType view)
	{
		// Доступность пунктов выпуска модуля — одним вызовом ядра на меню, а не на каждый пункт (ModuleIssueEnabled).
		_menuModuleIssue = target is PresentationObject po && IsModuleIssue(po)
			? (po, Merlin.Classes.ModuleIssueChange.EnabledActions(ModuleIssueIdOf(po)))
			: null;
		try
		{
			return BuildMenuCore(target, view);
		}
		finally
		{
			_menuModuleIssue = null;
		}
	}

	private IReadOnlyList<ActionMenuItem> BuildMenuCore(object target, ViewType view)
	{
		Entity.Action[]? actions = ActionList(target);
		if (actions == null)
			return Array.Empty<ActionMenuItem>();

		ActionMenuItem? properties = null;
		ActionMenuItem? delete = null;
		ActionMenuItem? actionProperties = null; // «Свойства» акции — последним, как у других сущностей
		var middle = new List<ActionMenuItem>();

		foreach (Entity.Action action in actions)
		{
			if (action.Alias == "-")
			{
				middle.Add(ActionMenuItem.Separator);
				continue;
			}

			if (IsHidden(target, action.Name, view))
				continue;

			if (action.Name == Constants.EntityActions.ShowPassport && target is Merlin.Classes.ActionOnMassmedia)
			{
				actionProperties = new ActionMenuItem
				{
					Name = ActionPropertiesName,
					Text = Tr.T(action.Alias),
					Icon = ActionIcons.For(action.Name, action.ImgResourceName),
					Enabled = IsEnabled(target, ActionPropertiesName, view),
					Ported = true,
				};
				continue;
			}

			ActionMenuItem item = CreateItem(target, action, view);
			if (action.Name == Constants.EntityActions.ShowPassport)
				properties = item;
			else if (action.Name == Constants.EntityActions.Delete)
				delete = item;
			else
				middle.Add(item);
		}

		// У акции «Свойств» в метаданных нет, а карточка — страница акции (IsEnabled): пункт
		// нужен тем, у кого «Редактировать» погашено, — им страница открывается на просмотр.
		if (properties == null && target is Merlin.Classes.ActionOnMassmedia && FindHandler(target, Constants.EntityActions.ShowPassport) != null)
			properties = new ActionMenuItem
			{
				Name = Constants.EntityActions.ShowPassport,
				Text = Tr.T("Открыть акцию"),
				Hint = view == ViewType.Journal ? Tr.T("клик") : null,
				Icon = ActionIcons.For(Constants.EntityActions.ShowPassport, null),
				Enabled = IsEnabled(target, Constants.EntityActions.ShowPassport, view),
				Ported = true,
			};

		var result = new List<ActionMenuItem>();
		if (properties != null)
			result.Add(properties);
		result.AddRange(middle);
		if (delete != null)
		{
			result.Add(ActionMenuItem.Separator);
			result.Add(delete);
		}
		if (actionProperties != null)
		{
			result.Add(ActionMenuItem.Separator);
			result.Add(actionProperties);
		}

		return CollapseSeparators(result);
	}

	private ActionMenuItem CreateItem(object target, Entity.Action action, ViewType view)
	{
		var children = new List<ActionMenuItem>();
		foreach (Entity.Action child in action.ChildActions)
			children.Add(child.Alias == "-" ? ActionMenuItem.Separator : CreateItem(target, child, view));

		bool isProperties = action.Name == Constants.EntityActions.ShowPassport;
		IReadOnlyList<ActionMenuItem> collapsed = CollapseSeparators(children);
		bool enabled = IsEnabled(target, action.Name, view);

		return new ActionMenuItem
		{
			Name = action.Name,
			Text = isProperties ? Tr.T("Открыть карточку") : Tr.T(action.Alias),
			// В списке карточку открывает клик по строке, в дереве клик выбирает узел.
			Hint = isProperties && view == ViewType.Journal ? Tr.T("клик") : null,
			Icon = ActionIcons.For(action.Name, action.ImgResourceName),
			Enabled = enabled,
			DisabledReason = enabled ? null : DisabledReason(target, action.Name),
			Ported = collapsed.Count > 0 ? collapsed.Any(c => c.Ported) : IsPorted(target, action.Name),
			Danger = action.Name == Constants.EntityActions.Delete,
			Children = collapsed,
		};
	}

	/// <summary>Без разделителей в начале, в конце и подряд — как в MenuManager.</summary>
	private static IReadOnlyList<ActionMenuItem> CollapseSeparators(List<ActionMenuItem> items)
	{
		var result = new List<ActionMenuItem>();
		foreach (ActionMenuItem item in items)
		{
			if (item.IsSeparator && (result.Count == 0 || result[^1].IsSeparator))
				continue;
			result.Add(item);
		}
		if (result.Count > 0 && result[^1].IsSeparator)
			result.RemoveAt(result.Count - 1);
		return result;
	}

	// ---------- Быстрые действия строки ----------

	/// <summary>
	/// Какие быстрые действия показывать у строк сущности. Решается по
	/// сущности, а не по каждой строке: иконки видны всегда, доступность
	/// проверяется при нажатии (решение 2026-09-18) — иначе пришлось бы
	/// поднимать доменный объект на каждую видимую строку при каждой отрисовке.
	/// </summary>
	public IReadOnlyList<ActionMenuItem> QuickActions(Entity entity, PresentationObject sample)
	{
		var result = new List<ActionMenuItem>();
		foreach (string name in QuickActionNames)
		{
			Entity.Action? action = entity.ActionList?.FirstOrDefault(a => a.Name == name);
			if (action == null || !IsPorted(sample, name))
				continue;

			result.Add(new ActionMenuItem
			{
				Name = name,
				Text = Tr.T(action.Alias),
				Icon = ActionIcons.For(action.Name, action.ImgResourceName),
				Enabled = true,
				Ported = true,
				Danger = name == Constants.EntityActions.Delete,
			});
		}
		return result;
	}

	// ---------- Исполнение ----------

	/// <summary>
	/// Выполнить действие. Доступность проверяется здесь ещё раз: быстрые
	/// иконки её заранее не проверяют. Права на уровне процедур дополнительно
	/// проверяет WebActionAuthorization.
	/// </summary>
	/// <returns>Что изменилось; null — действие недоступно или не перенесено.</returns>
	public async Task<ActionEffect?> ExecuteAsync(object target, string actionName, ViewType view)
	{
		if (!IsEnabled(target, actionName, view) || IsHidden(target, actionName, view))
			return null;

		Handler? handler = FindHandler(target, actionName);
		if (handler == null)
			return null;

		return await handler(this, target);
	}

	/// <summary>
	/// Выполнится ли <see cref="ExecuteAsync"/> для этого объекта: то же условие,
	/// что проверяет само исполнение. Нужно кнопке «для всех строк», чтобы знать
	/// заранее, есть ли что делать.
	/// </summary>
	public bool CanExecute(object target, string actionName, ViewType view) =>
		IsEnabled(target, actionName, view) && !IsHidden(target, actionName, view) && IsPorted(target, actionName);

	/// <summary>Есть ли у веба обработчик этого действия для этого объекта.</summary>
	public bool IsPorted(object target, string actionName) => FindHandler(target, actionName) != null;

	/// <summary>
	/// Обработчик <see cref="ClassActions"/>, перенесённый только для части объектов класса:
	/// ключ — «класс.действие». Не подошёл объект — обработчика у него нет (пункт серый).
	/// </summary>
	private static readonly Dictionary<string, Func<object, bool>> ClassActionApplies = new()
	{
		// Размещение в вебе есть у линейной кампании (вкладка «Рекламные окна») и у модульной («Модули»).
		["Campaign." + Constants.EntityActions.Edit] = t => Merlin.Classes.ActionWorkspace.IsLinearCampaign((PresentationObject)t)
			|| Merlin.Classes.ActionWorkspace.IsModularCampaign((PresentationObject)t),
		// «Удалить» — только у той части, чья сущность его объявляет: SponsorProgramPart (79) в списке узла спонсорской
		// кампании переключается на 86/87, где DeleteItem нет, — иначе в строке висела бы иконка корзины, которая не работает.
		["CampaignPart." + Constants.EntityActions.Delete] = t =>
			((PresentationObject)t).Entity.TryGetActionRight(Constants.EntityActions.Delete, out _),
		// Выпуски пакетов веб поставить обратно не умеет — их удаление с вкладкой «Пакеты»; программ спонсорской — с этапа 7.4
		// (поставить их обратно можно на «Спонсорстве»).
		["CampaignPart." + Merlin.Classes.CampaignIssuesDeletion.DeleteIssuesAction] = t =>
			Merlin.Classes.CampaignIssuesDeletion.DeletesIssues((PresentationObject)t),
		["CampaignPart." + Merlin.Classes.CampaignPositionChange.ActionName] = t =>
			Merlin.Classes.CampaignPositionChange.Supports((PresentationObject)t),
	};

	private static Handler? FindHandler(object target, string actionName)
	{
		foreach (string cls in ClassNames(target))
			if (ClassActions.TryGetValue(cls, out var own) && own.TryGetValue(actionName, out Handler? ownHandler))
			{
				if (ClassActionApplies.TryGetValue(cls + "." + actionName, out Func<object, bool>? applies) && !applies(target))
					return null;
				return ownHandler;
			}

		string effective = actionName;
		foreach (string cls in ClassNames(target))
			if (Aliases.TryGetValue(cls, out var map) && map.TryGetValue(actionName, out string? generic))
			{
				effective = generic;
				break;
			}

		foreach (string cls in ClassNames(target))
			if (DesktopOverrides.TryGetValue(cls, out string[]? overridden) && overridden.Contains(effective))
				return null;

		if (!Generic.TryGetValue(effective, out Handler? handler))
			return null;

		// Общее действие существует только у того базового класса, чья ветка
		// DoAction его выполняет.
		bool applicable = effective switch
		{
			Constants.EntityActions.AssignNew => target is ObjectContainer,
			Constants.EntityActions.AddNew => target is FakeContainer,
			Constants.EntityActions.Refresh => target is PresentationObject or FakeContainer,
			// Умеет ли класс клонироваться, отвечает он сам: нет черновика — нет и
			// веб-обработчика, пункт серый. Черновик — копия словаря параметров, без
			// обращения к базе, поэтому спросить можно и при построении меню.
			Constants.EntityActions.Clone => target is PresentationObject clonable && clonable.CreateCloneDraft() != null,
			_ => target is PresentationObject,
		};
		return applicable ? handler : null;
	}

	/// <summary>Имена класса объекта и всех его базовых — переопределение наследуется.</summary>
	private static IEnumerable<string> ClassNames(object target)
	{
		for (Type? t = target.GetType(); t != null && t != typeof(object); t = t.BaseType)
			yield return t.Name;
	}

	/// <summary>
	/// Строка несёт путь к файлу ролика (CampaignRollers, PackModuleIssueRetrieve отдают path) —
	/// играем её саму, как десктоп. Отказ (нет файла) — сообщением.
	/// </summary>
	private async Task<ActionEffect> PlayRoller(PresentationObject issue)
	{
		if (await _playback.PlayAsync(issue) is { } refusal)
			await ShowInfo(Tr.T("Прослушать ролик"), refusal);
		return ActionEffect.None;
	}

	private async Task<ActionEffect> OpenPassport(object target)
	{
		var obj = (PresentationObject)target;
		return await _passports.ShowAsync(obj, isNew: false) ? ActionEffect.Changed : ActionEffect.None;
	}

	/// <summary>
	/// Спрашиваем сами и зовём Delete(silenceFlag: true), а не Delete():
	/// десктоп спрашивает изнутри Delete() синхронно, а circuit нельзя
	/// заблокировать в ожидании ответа. Разрез «спросить / сделать», конвенция
	/// этапа 0; текст вопроса — тот же DeleteConfirmationText.
	/// </summary>
	private async Task<ActionEffect> Delete(object target)
	{
		var obj = (PresentationObject)target;

		if (await _dialogs.ShowAsync(
				Tr.T("Удаление"),
				builder => builder.AddContent(0, obj.DeleteConfirmationText),
				okText: Tr.T("Удалить")) != DialogOutcome.Ok)
			return ActionEffect.None;

		// Удаление задевает другие данные (порог посчитанной скидки) — второй вопрос; десктоп задаёт его в ConfirmDelete().
		SaveWarning? warning = await _busy.RunAsync(obj.GetDeleteWarning);
		if (warning != null && !await _tables.ConfirmAsync(warning))
			return ActionEffect.None;

		return await _busy.RunAsync(() => obj.Delete(silenceFlag: true)) ? ActionEffect.Deleted : ActionEffect.None;
	}

	/// <summary>
	/// Массовое удаление отмеченных чекбоксами объектов — веб-аналог
	/// SmartGrid.DeleteSelectedObjects. Вызывается кнопкой «Удалить (N)»
	/// тулбара экрана (ObjectList только собирает отметки, само удаление —
	/// здесь же, где и одиночное).
	///
	/// Один вопрос на всю пачку, затем по каждому объекту — ровно десктопная
	/// логика: IsActionEnabled → Delete(silenceFlag: true) → сбор ошибок,
	/// исключение тоже уходит строкой в тот же список. <b>Не повторяем</b>
	/// десктопный дефект: там при недоступном удалении у ПЕРВОГО объекта метод
	/// молча выходит и не делает ничего (SmartGrid.cs, проверка firstPo перед
	/// вопросом). Здесь такой объект просто попадает в список ошибок наравне с
	/// остальными, а доступные всё равно удаляются.
	///
	/// Итоги — как и у остальных десяти мест десктопа (сравнение с ошибками
	/// клонирования): без ошибок ничего не показываем, список у владельца
	/// экрана просто перечитывается; с ошибками — TableDialog с виртуальной
	/// сущностью и двумя колонками. Решение владельца продукта 2026-09-22:
	/// модальное окно про успех в вебе лишнее — строки и так исчезли из списка.
	/// </summary>
	/// <returns>
	/// null — пользователь отменил вопрос или отмеченных объектов нет: ничего
	/// не делать. ActionEffect.Deleted — операция прошла (возможно, частично, с
	/// ошибками): владелец экрана перечитывает список, как и после одиночного
	/// удаления.
	/// </returns>
	public async Task<ActionEffect?> DeleteSelectedAsync(IReadOnlyList<PresentationObject> objects)
	{
		if (objects.Count == 0)
			return null;

		string question = Tr.Format("Вы действительно хотите удалить выбранные объекты? ({0} шт.)", objects.Count);
		if (await _dialogs.ShowAsync(Tr.T("Удаление"), builder => builder.AddContent(0, question), okText: Tr.T("Удалить")) != DialogOutcome.Ok)
			return null;

		DataTable errors = new();
		errors.Columns.Add("objectName", typeof(string));
		errors.Columns.Add("errorText", typeof(string));

		await _busy.RunAsync(() =>
		{
			foreach (PresentationObject obj in objects)
			{
				string objectName = string.IsNullOrEmpty(obj.Name) ? Tr.T("<без названия>") : obj.Name;

				try
				{
					if (!obj.IsActionEnabled(Constants.EntityActions.Delete, ViewType.Journal))
					{
						AddDeleteError(errors, objectName, Tr.Format("Удаление недоступно для объекта '{0}'.", objectName));
						continue;
					}

					if (!obj.Delete(silenceFlag: true))
						AddDeleteError(errors, objectName, Tr.Format("Не удалось удалить объект '{0}'.", objectName));
				}
				catch (Exception ex)
				{
					AddDeleteError(errors, objectName, ErrorPresenter.Describe(ex));
				}
			}
		});

		if (errors.Rows.Count > 0)
			await _tables.ShowAsync(Tr.T("Ошибки массового удаления"), errors,
				new Entity.Attribute("objectName", "Объект", "nvarchar"), // i18n-ok: Alias переводится при показе (ObjectList)
				new Entity.Attribute("errorText", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)

		return ActionEffect.Deleted;
	}

	private static void AddDeleteError(DataTable table, string objectName, string errorText)
	{
		DataRow row = table.NewRow();
		row["objectName"] = objectName;
		row["errorText"] = errorText;
		table.Rows.Add(row);
	}

	/// <summary>
	/// Сам перечёт делает владелец экрана — он знает, что показывает. Здесь
	/// только сброс кэша контейнера, как в ветке Refresh у ObjectContainer.
	/// </summary>
	private static ActionEffect Refresh(object target)
	{
		if (target is IObjectContainer container)
			container.ClearCache();
		return ActionEffect.Changed;
	}

	/// <summary>ObjectContainer.AssignNew: подготовка и завершение — ядро, карточка — веб.</summary>
	private async Task<ActionEffect> AssignNew(object target)
	{
		var container = (ObjectContainer)target;
		PresentationObject? newObject = await _busy.RunAsync(container.CreateNewChild);
		if (newObject == null || !await _passports.ShowAsync(newObject, isNew: true))
			return ActionEffect.None;

		await _busy.RunAsync(() => container.CompleteNewChild(newObject));
		return ActionEffect.ChildAdded;
	}

	/// <summary>
	/// «Клонировать» — одно на все сущности: черновик со всеми посеянными значениями
	/// собирает сам класс (PresentationObject.CreateCloneDraft), веб только показывает
	/// его карточку и сохраняет, как у нового объекта. Шестая сущность с клонированием
	/// заработает здесь без единой строки веб-кода.
	///
	/// Записывает черновик обычный Update() внутри PassportDialog — тот же путь, что у
	/// десктопного ShowPassport. Доступность пункта решает IsActionEnabled класса
	/// (например ModulePricelist разрешает администратору) — здесь ничего не проверяем.
	/// </summary>
	private async Task<ActionEffect> Clone(object target)
	{
		PresentationObject? draft = ((PresentationObject)target).CreateCloneDraft();
		if (draft == null || !await _passports.ShowAsync(draft, isNew: true))
			return ActionEffect.None;

		return ActionEffect.SiblingAdded;
	}

	/// <summary>
	/// «Клонировать» / «Клонировать на несколько радиостанций» у прайс-листа —
	/// не общий жест Clone (CreateCloneDraft + карточка): диалог собирает даты и
	/// режим клонирования тарифов, ядро зовёт Pricelist.ApplyClone/ApplyMassClone
	/// напрямую. Веб-аналог Pricelist.WinForms.cs (ClonePriceList): показ
	/// PricelistCloneForm, затем либо сразу применение, либо SelectionForm по
	/// радиостанциям. Проверка "начало позже окончания" — как в
	/// PricelistCloneForm.btnOk_Click, до применения; диалог при ошибке
	/// показывается заново с сообщением, приём — как в PassportDialog.ShowAsync.
	/// </summary>
	private async Task<ActionEffect> ClonePricelist(Merlin.Classes.Pricelist pricelist, bool massFlag)
	{
		PricelistCloneDialog? dialog = null;
		string? message = null;

		// Введённые значения переживают повторный показ диалога (см. комментарий
		// у PricelistCloneDialog.StartDate) — на каждом обороте цикла заново
		// засеиваем компонент тем, что пользователь уже ввёл, а не значениями по
		// умолчанию.
		pricelist.GetClonePeriod(out DateTime startDate, out DateTime finishDate);
		Merlin.Classes.PricelistCloneMode mode = Merlin.Classes.PricelistCloneMode.WithWindowChanges;

		while (true)
		{
			RenderFragment body = builder =>
			{
				if (message != null)
				{
					builder.OpenElement(0, "div");
					builder.AddAttribute(1, "class", "alert alert-danger");
					builder.AddContent(2, message);
					builder.CloseElement();
				}

				builder.OpenComponent<PricelistCloneDialog>(3);
				builder.AddComponentParameter(4, nameof(PricelistCloneDialog.SupportsCloneModes), pricelist.SupportsCloneModes);
				builder.AddComponentParameter(5, nameof(PricelistCloneDialog.StartDate), startDate);
				builder.AddComponentParameter(6, nameof(PricelistCloneDialog.FinishDate), finishDate);
				builder.AddComponentParameter(7, nameof(PricelistCloneDialog.Mode), mode);
				builder.AddComponentReferenceCapture(8, c => dialog = (PricelistCloneDialog)c);
				builder.CloseComponent();
			};

			if (await _dialogs.ShowAsync(Tr.T("Клонирование прайс-листа"), body) != DialogOutcome.Ok)
				return ActionEffect.None;

			startDate = dialog!.StartDate;
			finishDate = dialog.FinishDate;
			mode = dialog.Mode;

			if (startDate > finishDate)
			{
				message = MessageAccessor.GetMessage("StartFinishDateError");
				continue;
			}

			Merlin.Classes.PricelistCloneMode? appliedMode = pricelist.SupportsCloneModes ? mode : null;

			if (!massFlag)
			{
				await _busy.RunAsync(() => pricelist.ApplyClone(startDate, finishDate, appliedMode));
				return ActionEffect.SiblingAdded;
			}

			return await CloneToSelectedRadioStations(pricelist, startDate, finishDate, appliedMode);
		}
	}

	/// <summary>
	/// Выбор радиостанций для массового клонирования — веб-аналог
	/// <c>SelectionForm(EntityManager.GetEntity(MassMedia), "Радиостанции", true, CheckSelectionResult)</c>.
	/// Таблицу ошибок <c>Pricelist.ApplyMassClone</c> десктоп показывает
	/// <c>Globals.ShowSimpleJournal</c> — у веб-журнала нет режима "готовая
	/// таблица" (движок строит список сам, не принимает чужой DataTable), поэтому
	/// здесь просто список ошибок в диалоге, а не журналом.
	/// </summary>
	private async Task<ActionEffect> CloneToSelectedRadioStations(Merlin.Classes.Pricelist pricelist, DateTime startDate, DateTime finishDate, Merlin.Classes.PricelistCloneMode? mode)
	{
		var picker = new PassportPicker("massmedia", null, false, Array.Empty<PassportFilterValue>());
		ObjectSelector? selector = null;
		string? message = null;
		IReadOnlyList<DataRow>? previouslySelected = null;

		while (true)
		{
			RenderFragment body = builder =>
			{
				if (message != null)
				{
					builder.OpenElement(0, "div");
					builder.AddAttribute(1, "class", "alert alert-danger");
					builder.AddContent(2, message);
					builder.CloseElement();
				}

				builder.OpenComponent<ObjectSelector>(3);
				builder.AddComponentParameter(4, nameof(ObjectSelector.Picker), picker);
				builder.AddComponentParameter(5, nameof(ObjectSelector.Multiselect), true);
				builder.AddComponentParameter(6, nameof(ObjectSelector.InitialSelectedRows), previouslySelected);
				builder.AddComponentReferenceCapture(7, c => selector = (ObjectSelector)c);
				builder.CloseComponent();
			};

			if (await _dialogs.ShowAsync(Tr.T("Радиостанции"), body, okText: Tr.T("Клонировать")) != DialogOutcome.Ok)
				return ActionEffect.None;

			IReadOnlyList<DataRow> selected = selector!.SelectedRows;
			previouslySelected = selected;
			if (!pricelist.IsMassCloneSelectionValid(selected.Count))
			{
				// Тот же текст, что десктопный Properties.Resources.NoRadiostationSelected
				// (CheckSelectionResult) — это не бизнес-ошибка процедуры, MessageAccessor
				// такого ключа не знает.
				message = Tr.T("Необходимо выбрать хотя бы одну радиостанцию.");
				continue;
			}

			Entity massmedia = EntityManager.GetEntity((int)Merlin.Entities.MassMedia);
			List<PresentationObject> radioStations = selected.Select(massmedia.CreateObject).ToList();

			DataTable errors = await _busy.RunAsync(() => pricelist.ApplyMassClone(startDate, finishDate, mode, radioStations));
			if (errors.Rows.Count > 0)
				await ShowCloneErrors(errors);

			return ActionEffect.SiblingAdded;
		}
	}

	/// <summary>
	/// Итоги массового клонирования — общим показом готовой таблицы
	/// (<see cref="TableDialog"/>), как это делает десктоп через
	/// Globals.ShowSimpleJournal. Колонка одна: Pricelist.CreateErrorTable
	/// складывает имя станции и текст отказа в одну строку description.
	/// </summary>
	private Task ShowCloneErrors(DataTable errors) =>
		_tables.ShowAsync(Tr.T("Ошибки клонирования"), errors,
			new Entity.Attribute("description", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)

	/// <summary>
	/// «Добавить тариф массово» — веб-аналог MassmediaPricelist.WinForms.AddTariffsMass:
	/// шаблон-тариф с посеянным pricelistID → именованный паспорт TariffMass →
	/// по «ОК» Tariff.CreateMass ставит по тарифу в каждый час интервала (один
	/// TariffIUD на час, best-effort). Данные паспорта (справочник типов блока)
	/// грузятся той же процедурой, что у обычной карточки тарифа — тем же путём,
	/// каким это делает сам PresentationObject.LoadPassportData() у шаблона.
	///
	/// Итог — короткая сводка (счётчики иначе не узнать), в отличие от массового
	/// удаления, где список сам показывает результат исчезновением строк.
	/// Ошибки — TableDialog, тот же общий механизм, что у ошибок клонирования
	/// прайс-листа чуть выше.
	///
	/// Эффект — ChildAdded, а не SiblingAdded: действие вызвано на самом
	/// прайс-листе (контейнере), и десктоп после операции зовёт
	/// FireContainerRefreshed() — «перечитай СВОИХ детей», а не «перечитай
	/// родителя», как у «Изменить похожие тарифы» ниже (там действие на тарифе,
	/// и новый тариф встаёт рядом с ним, братом, а не под ним).
	/// </summary>
	private async Task<ActionEffect> AddTariffsMass(Merlin.Classes.Pricelist pricelist)
	{
		Entity tariffEntity = EntityManager.GetEntity((int)Merlin.Entities.Tariff);
		PresentationObject template = tariffEntity.NewObject;
		template[Merlin.Classes.Pricelist.ParamNames.PricelistId] = pricelist.PricelistId;

		int created = 0;
		DataTable? tableErrors = null;

		bool ok = await _namedPassports.ShowAsync(template, "TariffMass", Tr.T("Добавить тариф массово"), isNew: true,
			edited => Merlin.Classes.Tariff.ValidateMassCreateHours(
				Convert.ToInt32(edited[MassHourFromParam]), Convert.ToInt32(edited[MassHourToParam])),
			edited => created = Merlin.Classes.Tariff.CreateMass(edited,
				Convert.ToInt32(edited[MassHourFromParam]), Convert.ToInt32(edited[MassHourToParam]),
				Convert.ToInt32(edited[MassMinuteParam]), out tableErrors));

		if (!ok || tableErrors == null)
			return ActionEffect.None;

		if (tableErrors.Rows.Count > 0)
			await _tables.ShowAsync(
				Tr.Format("Создано тарифов: {0}, не создано: {1}", created, tableErrors.Rows.Count),
				tableErrors, new Entity.Attribute("description", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)
		else
			await ShowInfo(Tr.T("Добавить тариф массово"), Tr.Format("Создано тарифов: {0}", created));

		return ActionEffect.ChildAdded;
	}

	/// <summary>
	/// «Сменить цену» — веб-аналог MassmediaPricelist.WinForms.ChangeTariffPrices: все
	/// разные цены тарифов прайс-листа и новая цена у каждой (TariffPricesForm), замена —
	/// одним UPDATE (PricelistPrices.Apply). Тарифы со сгенерированными окнами процедура
	/// пропускает — таблицей, как ошибки «Добавить тариф массово» выше. Эффект — ChildAdded
	/// (перечитать тарифы прайс-листа), только если что-то изменилось.
	/// </summary>
	private async Task<ActionEffect> ChangeTariffPrices(object pricelist)
	{
		var model = await _busy.RunAsync(() => new TariffPricesForm.Model(Merlin.Classes.PricelistPrices.Load(pricelist)));

		while (true)
		{
			if (await _dialogs.ShowAsync(Tr.T("Сменить цену"), builder =>
				{
					builder.OpenComponent<TariffPricesForm>(0);
					builder.AddComponentParameter(1, nameof(TariffPricesForm.Value), model);
					builder.CloseComponent();
				}, okText: Tr.T("Сменить")) != DialogOutcome.Ok)
				return ActionEffect.None;

			model.Message = model.Rows.Any(r => r.NewPrice == null) ? Tr.T("Введите новую цену.")
				: model.Rows.Select(r => Merlin.Classes.PricelistPrices.ValidateNewPrice(r.NewPrice!.Value)).FirstOrDefault(e => e != null);
			if (model.Message == null)
				break;
		}

		DataTable? tableErrors = null;
		int changed = await _busy.RunAsync(() => Merlin.Classes.PricelistPrices.Apply(pricelist,
			model.Rows.ToDictionary(r => r.Price, r => r.NewPrice!.Value), out tableErrors));

		if (tableErrors is { Rows.Count: > 0 })
			await _tables.ShowAsync(
				Tr.Format("Изменено тарифов: {0}, не изменено: {1}", changed, tableErrors.Rows.Count),
				tableErrors, new Entity.Attribute("description", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)
		else if (changed > 0)
			await ShowInfo(Tr.T("Сменить цену"), Tr.Format("Изменено тарифов: {0}", changed));

		return changed > 0 ? ActionEffect.ChildAdded : ActionEffect.None;
	}

	/// <summary>
	/// «Изменить похожие тарифы» — веб-аналог Tariff.WinForms.EditSimilarTariffs:
	/// диапазон часов «похожих» тарифов (Tariff.LoadSimilarTariffs — тот же
	/// прайс-лист, та же минута, совпадение остальных атрибутов) подсказкой в
	/// заголовке и в паспорте, дни недели в форме — область применения
	/// (Tariff.ApplyMassEdit: все дни исходного отмечены — тариф правится на
	/// месте, часть — делится на два). Именованный паспорт TariffMassEdit,
	/// шаблон засеян значениями этого тарифа (isNew: false — это не мастер
	/// создания, а форма редактирования, как и в десктопе).
	///
	/// Эффект — SiblingAdded: действие вызвано на самом тарифе, и делёж создаёт
	/// новый тариф РЯДОМ с ним, а не под ним (десктоп — OnParentChanged(this,
	/// Pricelist), «перечитать родителя»). Перечитываем только если реально
	/// что-то изменилось или добавилось — как и десктопный
	/// `if (changed.Count + added.Count > 0)` перед OnParentChanged.
	/// </summary>
	private async Task<ActionEffect> EditSimilarTariffs(Merlin.Classes.Tariff tariff)
	{
		DataTable similar = await _busy.RunAsync(tariff.LoadSimilarTariffs);
		if (similar.Rows.Count == 0)
			return ActionEffect.None;

		int minHour = int.MaxValue, maxHour = int.MinValue;
		foreach (DataRow row in similar.Rows)
		{
			int hour = Convert.ToInt32(row["hour"]);
			minHour = Math.Min(minHour, hour);
			maxHour = Math.Max(maxHour, hour);
		}

		Dictionary<string, object> original = tariff.Parameters;
		int minute = Convert.ToDateTime(original[Merlin.Classes.Tariff.ParamNames.Time]).Minute;

		Merlin.Classes.Tariff template = new() { Parameters = tariff.Parameters };
		template[MassMinuteParam] = minute;
		template[MassHourFromParam] = minHour;
		template[MassHourToParam] = maxHour;
		template[MassHintParam] = Tr.Format("{0} шт., минута :{1:00}, часы {2}-{3}",
			similar.Rows.Count, minute, minHour, maxHour);
		template[MassDaysHintParam] = Tr.T("снимите дни, которые менять не нужно");

		DataTable? tableErrors = null;
		List<Merlin.Classes.Tariff>? changed = null;
		List<Merlin.Classes.Tariff>? added = null;

		bool ok = await _namedPassports.ShowAsync(template, "TariffMassEdit",
			Tr.Format("Изменить похожие тарифы ({0} шт.)", similar.Rows.Count), isNew: false,
			edited => Merlin.Classes.Tariff.ValidateMassEdit(original, edited,
				Convert.ToInt32(edited[MassHourFromParam]), Convert.ToInt32(edited[MassHourToParam]), Convert.ToInt32(edited[MassMinuteParam])),
			edited => Merlin.Classes.Tariff.ApplyMassEdit(original, edited, similar,
				Convert.ToInt32(edited[MassHourFromParam]), Convert.ToInt32(edited[MassHourToParam]), Convert.ToInt32(edited[MassMinuteParam]),
				out tableErrors, out changed, out added));

		if (!ok || tableErrors == null)
			return ActionEffect.None;

		if (tableErrors.Rows.Count > 0)
			await _tables.ShowAsync(
				Tr.Format("Изменено тарифов: {0}, создано новых: {1}, не обработано: {2}",
					changed!.Count, added!.Count, tableErrors.Rows.Count),
				tableErrors, new Entity.Attribute("description", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)
		else
			await ShowInfo(Tr.T("Изменить похожие тарифы"), Tr.Format("Изменено тарифов: {0}, создано новых: {1}", changed!.Count, added!.Count));

		return changed!.Count + added!.Count > 0 ? ActionEffect.SiblingAdded : ActionEffect.None;
	}

	/// <summary>
	/// «Клонировать массово» — веб-аналог Tariff.WinForms.CloneTariffsMass: паспорт
	/// TariffMass («Добавить тариф массово»), засеянный значениями этого тарифа
	/// (CreateCloneDraft — копия без ключа), интервал часов по умолчанию — min/max час «похожих»
	/// тарифов (GetSimilarHourRange). По «ОК»
	/// Tariff.CreateMass ставит по тарифу в каждый час интервала (один TariffIUD на час,
	/// best-effort), сбои — таблицей.
	///
	/// Эффект — SiblingAdded, как у «Изменить похожие тарифы»: действие вызвано на тарифе,
	/// новые тарифы встают рядом с ним (десктоп — OnParentChanged(this, Pricelist)).
	/// Перечитываем, только если что-то создалось.
	/// </summary>
	private async Task<ActionEffect> CloneTariffsMass(Merlin.Classes.Tariff tariff)
	{
		Merlin.Classes.Tariff template = (Merlin.Classes.Tariff)tariff.CreateCloneDraft();
		tariff.GetSimilarHourRange(out int minHour, out int maxHour);
		template[MassMinuteParam] = Convert.ToDateTime(tariff.Parameters[Merlin.Classes.Tariff.ParamNames.Time]).Minute;
		template[MassHourFromParam] = minHour;
		template[MassHourToParam] = maxHour;

		int created = 0;
		DataTable? tableErrors = null;

		bool ok = await _namedPassports.ShowAsync(template, "TariffMass", Tr.T("Клонировать тариф массово"), isNew: true,
			edited => Merlin.Classes.Tariff.ValidateMassCreateHours(
				Convert.ToInt32(edited[MassHourFromParam]), Convert.ToInt32(edited[MassHourToParam])),
			edited => created = Merlin.Classes.Tariff.CreateMass(edited,
				Convert.ToInt32(edited[MassHourFromParam]), Convert.ToInt32(edited[MassHourToParam]),
				Convert.ToInt32(edited[MassMinuteParam]), out tableErrors));

		if (!ok || tableErrors == null)
			return ActionEffect.None;

		if (tableErrors.Rows.Count > 0)
			await _tables.ShowAsync(
				Tr.Format("Создано тарифов: {0}, не создано: {1}", created, tableErrors.Rows.Count),
				tableErrors, new Entity.Attribute("description", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)
		else
			await ShowInfo(Tr.T("Клонировать массово"), Tr.Format("Создано тарифов: {0}", created));

		return created > 0 ? ActionEffect.SiblingAdded : ActionEffect.None;
	}

	/// <summary>
	/// «Заменить рекламный ролик» — веб-аналог CampaignRoller.WinForms.SubstituteRoller +
	/// RollerSubstitutionForm: именованный паспорт RollerSubstitute с данными своей
	/// процедуры (не карточки), по «ОК» — проверки формы в её порядке, запись
	/// RollerSubstitution.Apply, таблица незаменённых роликов, пересчёт акции.
	///
	/// <b>Пересчёт — только если длина нового ролика другая</b> (PriceMayChange):
	/// процедура RollerSubstitute при равной длине не трогает ни цену выпусков, ни
	/// занятость окон, и ActionRecalculate был бы пустой тратой — та же оптимизация,
	/// что в десктопе.
	///
	/// Эффект — SiblingAdded: десктоп зовёт OnParentChanged(.., GeneralCampaign), под
	/// датой меняется состав роликов, перечитывать надо родителя.
	/// </summary>
	private async Task<ActionEffect> SubstituteRoller(PresentationObject campaignRoller)
	{
		var substitution = Merlin.Classes.RollerSubstitution.ForCampaignRoller(campaignRoller);
		DataSet data = await _busy.RunAsync(substitution.LoadPassportData);
		bool hasRollers = Merlin.Classes.RollerSubstitution.HasRollers(data);

		// Черновик — носитель значений паспорта, как PageContext.Parameters у формы;
		// сам ролик кампании не трогаем: поле rollerID паспорта — его же ключ.
		PresentationObject template = EntityManager.GetEntity((int)Merlin.Entities.CampaignRoller).NewObject;
		foreach (KeyValuePair<string, object> p in substitution.CreatePassportParameters(data))
			template[p.Key] = p.Value;
		// OnLoad + UpdateControlsStatus: галочка «молчание» снята, а если менять не на
		// что — включена принудительно (и недоступна, см. SubstitutionFieldDisabled).
		template[SubstituteParams.SubstituteMute] = !hasRollers;

		Merlin.Classes.Roller? newRoller = null;
		DataTable? selectedDays = null;
		DataTable? unsubstituted = null;

		bool ok = await _namedPassports.ShowAsync(template, Merlin.Classes.RollerSubstitution.PassportName,
			Tr.T("Заменить рекламный ролик"), isNew: false,
			values => ValidateSubstitution(substitution, values, out selectedDays, out newRoller),
			_ => unsubstituted = substitution.Apply(newRoller!, selectedDays!),
			data, name => SubstitutionFieldDisabled(name, template, hasRollers));

		if (!ok)
			return ActionEffect.None;

		if (unsubstituted != null && unsubstituted.Rows.Count > 0)
			await _tables.ShowAsync(Tr.T("Незамененные ролики"), unsubstituted,
				new Entity.Attribute("windowDateOriginal", "Дата выпуска", "datetime"), // i18n-ok: Alias переводится при показе (ObjectList)
				new Entity.Attribute("message", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)

		if (substitution.PriceMayChange(newRoller!))
			await ShowInfo(Tr.T("Заменить рекламный ролик"), await _busy.RunAsync(substitution.RecalculateAction));

		return ActionEffect.SiblingAdded;
	}

	private struct SubstituteParams
	{
		public const string SubstituteMute = Merlin.Classes.RollerSubstitution.ParamNames.SubstituteMute;
		public const string MuteDuration = Merlin.Classes.RollerSubstitution.ParamNames.MuteDuration;
		public const string RollerId = Merlin.Classes.RollerSubstitution.ParamNames.RollerId;
		public const string AdvertTypeId = Merlin.Classes.RollerSubstitution.ParamNames.AdvertTypeId;
		public const string Days = Merlin.Classes.RollerSubstitution.ParamNames.Days;
	}

	/// <summary>
	/// RollerSubstitutionForm.UpdateControlsStatus: галочка «молчание» доступна, только
	/// если есть на что менять; длительность молчания — только при галочке; список
	/// роликов — только без неё.
	/// </summary>
	private static bool SubstitutionFieldDisabled(string name, PresentationObject template, bool hasRollers)
	{
		bool mute = template[SubstituteParams.SubstituteMute] is true;
		return name switch
		{
			SubstituteParams.SubstituteMute => !hasRollers,
			SubstituteParams.MuteDuration => !mute,
			SubstituteParams.RollerId => mute || !hasRollers,
			_ => false,
		};
	}

	/// <summary>
	/// Проверки RollerSubstitutionForm.ApplyChanges в том же порядке: выбраны ли
	/// выпуски → новый ролик (молчание с проверками либо выбранный в списке) →
	/// предмет рекламы в подтверждённой акции. Сами правила — в ядре
	/// (RollerSubstitution), здесь только последовательность.
	/// </summary>
	private static string? ValidateSubstitution(Merlin.Classes.RollerSubstitution substitution,
		Dictionary<string, object> values, out DataTable? selectedDays, out Merlin.Classes.Roller? newRoller)
	{
		selectedDays = null;
		newRoller = null;

		if (values.TryGetValue(SubstituteParams.Days, out object? days) && days is TreeSelection tree)
			selectedDays = Merlin.Classes.RollerSubstitution.SelectDays(tree.Table, tree.AddedIDs.ToList());
		if (selectedDays == null || selectedDays.Rows.Count == 0)
			return Tr.T(Merlin.Properties.Resources.NoIssueSelected);

		if (values.TryGetValue(SubstituteParams.SubstituteMute, out object? mute) && mute is true)
		{
			int duration = values.TryGetValue(SubstituteParams.MuteDuration, out object? d) && d != null && d != DBNull.Value
				? Convert.ToInt32(d) : 0;
			int? advertTypeId = values.TryGetValue(SubstituteParams.AdvertTypeId, out object? a) && a != null && a != DBNull.Value
				? Convert.ToInt32(a) : null;

			string? message = substitution.ValidateMuteRoller(advertTypeId, duration);
			if (message != null)
				return message;

			newRoller = substitution.CreateMuteRoller(duration, advertTypeId);
		}
		else
		{
			// Недостижимо: список роликов обязателен и проверен паспортом, а без
			// роликов «молчание» включено принудительно. Десктоп в этом случае
			// молча оставляет форму открытой.
			if (!values.TryGetValue(SubstituteParams.RollerId, out object? id) || id == null || id == DBNull.Value)
				return Tr.T("Не выбран ролик для замены.");

			newRoller = new Merlin.Classes.Roller(Convert.ToInt32(id));
		}

		return substitution.ValidateNewRoller(newRoller);
	}

	/// <summary>Простое информационное сообщение — тот же диалог, что и у остальных
	/// действий (TableDialog, подтверждение удаления), только с текстом вместо списка.</summary>
	// ---------- Рекламные окна прайс-листа ----------

	/// <summary>
	/// «Сгенерировать рекламные окна» — MassmediaPricelist.WinForms.GenerateTariffWindows:
	/// интервал (по умолчанию — срок прайс-листа), генерация по неделям с прогрессом, затем
	/// проверка склеенных окон и перечитывание прайс-листа — и после остановки тоже, для
	/// уже сгенерированной части.
	/// </summary>
	private async Task<ActionEffect> GenerateWindows(object pricelist)
	{
		var period = await _periods.ShowAsync(Tr.T("Интервал генерации окон"),
			Merlin.Classes.PricelistWindows.StartDate(pricelist), Merlin.Classes.PricelistWindows.FinishDate(pricelist),
			Tr.T("Сгенерировать"), (a, b) => Merlin.Classes.PricelistWindows.ValidatePeriod(pricelist, a, b),
			Tr.T("Окна строятся по тарифам прайс-листа. Уже сгенерированные окна не меняются."));
		if (period is not { } p)
			return ActionEffect.None;

		var weeks = Merlin.Classes.PricelistWindows.Weeks(p.Start, p.Finish);
		ProgressOutcome outcome = await _progress.RunAsync(Tr.T("Генерация рекламных окон"), weeks, DescribeWeek,
			w => Merlin.Classes.PricelistWindows.Generate(pricelist, w.Item1, w.Item2));

		if (outcome.Done > 0)
			await _busy.RunAsync(() => Merlin.Classes.PricelistWindows.AfterGenerate(
				pricelist, p.Start, weeks[outcome.Done - 1].Item2));
		return outcome.Done > 0 ? ActionEffect.Changed : ActionEffect.None;
	}

	/// <summary>
	/// «Удалить сгенерированные рекламные окна» у прайс-листа (<paramref name="time"/> = null)
	/// и у строки времени сетки (только это время) — MassmediaPricelist.WinForms.
	/// DeleteGeneratedTariffWindows и TariffWindowGrid.DeleteGeneratedTariffWindows.
	/// Окна с выпусками процедура не трогает.
	/// </summary>
	public async Task<ActionEffect> DeleteGeneratedWindows(object pricelist, TimeSpan? time)
	{
		DateTime start = Merlin.Classes.PricelistWindows.StartDate(pricelist);
		// Для одного времени — с сегодняшнего дня: прошлые окна удалять незачем (десктоп
		// предлагает весь срок прайс-листа).
		if (time.HasValue && DateTime.Today > start)
			start = DateTime.Today;
		DateTime finish = Merlin.Classes.PricelistWindows.FinishDate(pricelist);
		if (start > finish)
			start = finish;

		string? timeText = time?.ToString(@"hh\:mm");
		var period = await _periods.ShowAsync(timeText != null
				? Tr.Format("Интервал удаления сгенерированных окон {0}", timeText)
				: Tr.T("Интервал удаления сгенерированных окон"), start, finish,
			Tr.T("Удалить"), (a, b) => Merlin.Classes.PricelistWindows.ValidatePeriod(pricelist, a, b),
			timeText != null
				? Tr.Format("Удаляются окна времени {0} в выбранном интервале. Окна, в которых уже есть выпуски, остаются.", timeText)
				: Tr.T("Удаляются все окна прайс-листа в выбранном интервале. Окна, в которых уже есть выпуски, остаются."));
		if (period is not { } p)
			return ActionEffect.None;

		var weeks = Merlin.Classes.PricelistWindows.Weeks(p.Start, p.Finish);
		ProgressOutcome outcome = await _progress.RunAsync(Tr.T("Удаление сгенерированных окон"), weeks, DescribeWeek,
			w => Merlin.Classes.PricelistWindows.DeleteGenerated(pricelist, w.Item1, w.Item2, time));

		if (outcome.Done > 0)
			await _busy.RunAsync(() => Merlin.Classes.PricelistWindows.Refresh(pricelist));
		return outcome.Done > 0 ? ActionEffect.Changed : ActionEffect.None;
	}

	private static string DescribeWeek(Tuple<DateTime, DateTime> week) =>
		$"{DisplayFormat.Date(week.Item1)} – {DisplayFormat.Date(week.Item2)}";

	/// <summary>
	/// Запретить/разрешить внесение, пометить/снять пометку — TariffWindowsDisabledStatusForm:
	/// именованный паспорт TariffWindowsStatusChange (время, интервал, дни недели), один
	/// вызов процедуры.
	/// </summary>
	private async Task<ActionEffect> ChangeWindowsStatus(object pricelist, string actionName, string caption)
	{
		PresentationObject draft = Merlin.Classes.PricelistWindows.CreateStatusChangeDraft(pricelist);
		bool ok = await _namedPassports.ShowAsync(draft, Merlin.Classes.PricelistWindows.StatusChangePassport, caption,
			isNew: false,
			values => Merlin.Classes.PricelistWindows.ValidateStatusChange(pricelist, values),
			values => Merlin.Classes.PricelistWindows.ChangeStatus(pricelist, actionName, values),
			data: new DataSet());
		return ok ? ActionEffect.Changed : ActionEffect.None;
	}

	/// <summary>
	/// ActionRollerInStatJournal.SetAdvertType: ролику «для всех фирм» и копии — отказ с
	/// причиной, иначе выбор из предметов рекламы 2-го уровня (десктоп — SelectionForm по
	/// сущности AdvertTypeChild) и ActionRollerSetAdvertType.
	/// </summary>
	private async Task<ActionEffect> SetRollerAdvertType(PresentationObject roller)
	{
		string? reason = Merlin.Classes.RollerStatisticQuery.CannotSetAdvertType(roller);
		if (reason != null)
		{
			await ShowInfo(Tr.T("Назначить предмет рекламы"), reason);
			return ActionEffect.None;
		}

		Entity entity = EntityManager.GetEntity((int)Merlin.Entities.AdvertTypeChild);
		var picker = new PassportPicker(entity.CodeName, null, false, Array.Empty<PassportFilterValue>());
		ObjectSelector? selector = null;
		RenderFragment body = builder =>
		{
			builder.OpenComponent<ObjectSelector>(0);
			builder.AddComponentParameter(1, nameof(ObjectSelector.Picker), picker);
			builder.AddComponentReferenceCapture(2, c => selector = (ObjectSelector)c);
			builder.CloseComponent();
		};

		if (await _dialogs.ShowAsync(Tr.T("Выбор предмета рекламы"), body, okText: Tr.T("Назначить")) != DialogOutcome.Ok
			|| selector?.SelectedRow == null)
			return ActionEffect.None;

		PresentationObject advertType = entity.CreateObject(selector.SelectedRow);
		await _busy.RunAsync(() => Merlin.Classes.RollerStatisticQuery.SetAdvertType(roller, advertType));
		return ActionEffect.Changed;
	}

	/// <summary>
	/// PaymentCommon.SelectActions: кандидаты, распределение галочками, запись по «ОК».
	/// Десктоп после этого делает Refresh + FireContainerRefreshed — здесь экран
	/// перечитывает платежи и оплаты по <see cref="ActionEffect.Changed"/>.
	/// </summary>
	private async Task<ActionEffect> SelectActionsToPay(Merlin.Classes.PaymentCommon payment)
	{
		DataTable candidates = await _busy.RunAsync(payment.GetPaymentCandidates);
		var model = new PaymentCandidatesForm.Model(payment.Summa, payment.Consumed, candidates);

		if (await _dialogs.ShowAsync(Tr.T("Акции на оплату"), builder =>
			{
				builder.OpenComponent<PaymentCandidatesForm>(0);
				builder.AddComponentParameter(1, nameof(PaymentCandidatesForm.Value), model);
				builder.CloseComponent();
			}, okText: Tr.T("Оплатить")) != DialogOutcome.Ok || model.Allocated.Count == 0)
			return ActionEffect.None;

		await _busy.RunAsync(() => payment.PayActions(model.Allocated));
		return ActionEffect.Changed;
	}

	// ---------- Рекламная акция и кампания: операции журнала ----------
	//
	// Веб-аналоги веток DoAction из Action.WinForms.cs, ActionOnMassmedia.WinForms.cs и
	// Campaign.WinForms.cs. Проверки и запись — методы ядра, здесь только диалоги. Сообщений
	// «успешно» нет (решение 2026-09-22: результат виден в списке), кроме «Восстановить» —
	// акция уходит в другой журнал, и сообщение говорит, в какой.
	//
	// Эффект SiblingAdded там, где объект уходит из-под своего родителя (другая фирма,
	// объединение, новая акция при делении): перечитывается родитель, как и в десктопе
	// (OnParentChanged / FireContainerRefreshed по родителю).

	/// <summary>Action.ChangeFirm: правило «можно ли», выбор фирмы, запись.</summary>
	private async Task<ActionEffect> ChangeFirm(Merlin.Classes.Action action)
	{
		if (!action.IsChangeFirmPossible)
		{
			await ShowInfo(Tr.T("Сменить фирму-заказчика"), MessageAccessor.GetMessage("ChangeFirmIsForbidden"));
			return ActionEffect.None;
		}

		Entity firms = EntityManager.GetEntity((int)Merlin.Entities.Firm);
		DataTable candidates = await _busy.RunAsync(Merlin.Classes.Firm.GetFirmCandidates);
		DataRow? firm = (await PickAsync(Tr.T("Фирма-заказчик"), firms, candidates, Tr.T("Сменить")))?[0];
		if (firm == null)
			return ActionEffect.None;

		await _busy.RunAsync(() => action.ApplyFirmChange(Convert.ToInt32(PickedId(firms, firm))));
		return ActionEffect.SiblingAdded;
	}

	/// <summary>Action.ChangeCreator: выбор менеджера (Utils.SelectManager), запись.</summary>
	private async Task<ActionEffect> ChangeCreator(Merlin.Classes.Action action)
	{
		Entity users = EntityManager.GetEntity((int)Merlin.Entities.User);
		DataRow? manager = (await PickAsync(Tr.T("Менеджер"), users, null, Tr.T("Сменить")))?[0];
		if (manager == null)
			return ActionEffect.None;

		await _busy.RunAsync(() => action.ApplyCreatorChange(PickedId(users, manager)));
		return ActionEffect.Changed;
	}

	private async Task<ActionEffect> RecalculateAction(Merlin.Classes.ActionOnMassmedia action)
	{
		await _busy.RunAsync(() => action.Recalculate(true));
		return ActionEffect.Changed;
	}

	/// <summary>
	/// ActionOnMassmedia.DeactivateAction: запрет по дате начала, вопрос, деактивация.
	/// Акция уходит в журнал макетов — для этого экрана это удаление.
	/// </summary>
	private async Task<ActionEffect> DeactivateAction(Merlin.Classes.ActionOnMassmedia action)
	{
		string caption = Tr.T("Деактивировать");
		if (!action.CanDeactivate(out string error))
		{
			await ShowInfo(caption, error);
			return ActionEffect.None;
		}

		if (await _dialogs.ShowAsync(caption, builder => builder.AddContent(0, MessageAccessor.GetMessage("ConfirmActionDeactivate")),
				okText: caption) != DialogOutcome.Ok)
			return ActionEffect.None;

		await _busy.RunAsync(action.ApplyDeactivate);
		return ActionEffect.Deleted;
	}

	/// <summary>
	/// ActionOnMassmedia.Merge: запрет для начавшейся подтверждённой, выбор второй акции той же
	/// фирмы (кандидатов даёт ядро), тот же запрет для неё, объединение.
	/// </summary>
	private async Task<ActionEffect> MergeActions(Merlin.Classes.ActionOnMassmedia action)
	{
		string caption = Tr.T("Объединить рекламную акцию");
		if (!action.CanSplitOrMerge(action.StartDate.Date, out string messageKey))
		{
			await ShowInfo(caption, MessageAccessor.GetMessage(messageKey));
			return ActionEffect.None;
		}

		DataTable? candidates = await _busy.RunAsync(action.GetActionsForMerge);
		if (candidates == null)
			return ActionEffect.None;

		Entity actions = EntityManager.GetEntity((int)Merlin.Entities.Action);
		DataRow? picked = (await PickAsync(caption, actions, candidates, Tr.T("Объединить")))?[0];
		if (picked == null || actions.CreateObject(picked) is not Merlin.Classes.ActionOnMassmedia second)
			return ActionEffect.None;

		if (!second.CanSplitOrMerge(second.StartDate.Date, out messageKey))
		{
			await ShowInfo(caption, MessageAccessor.GetMessage(messageKey));
			return ActionEffect.None;
		}

		await _busy.RunAsync(() => action.ApplyMerge(second));
		return ActionEffect.SiblingAdded;
	}

	/// <summary>
	/// ActionOnMassmedia.SplitAction: отмеченные кампании уходят в новую акцию. Нельзя
	/// ни ни одной, ни все сразу — проверка ядра, окно выбора остаётся открытым.
	/// </summary>
	private async Task<ActionEffect> SplitAction(Merlin.Classes.ActionOnMassmedia action)
	{
		string caption = Tr.T("Разделить рекламную акцию");
		if (!action.CanSplitOrMerge(action.StartDate.Date, out string messageKey))
		{
			await ShowInfo(caption, MessageAccessor.GetMessage(messageKey));
			return ActionEffect.None;
		}

		DataTable? campaigns = null;
		string? reasonKey = null;
		await _busy.RunAsync(() => campaigns = action.GetCampaignsForSplit(out reasonKey));
		if (campaigns == null)
		{
			await ShowInfo(caption, MessageAccessor.GetMessage(reasonKey!));
			return ActionEffect.None;
		}

		Entity entity = EntityManager.GetEntity((int)Merlin.Entities.CampaignOnMassmedia);
		IReadOnlyList<DataRow>? picked = await PickAsync(
			Tr.T("Выберите рекламные кампании, которые хотите перенести в новую акцию"), entity, campaigns,
			Tr.T("Разделить"), multiselect: true,
			validate: rows => action.IsSplitSelectionValid(rows.Select(r => Convert.ToInt32(r["paymentTypeID"])).ToList(), out string key)
				? null : MessageAccessor.GetMessage(key));
		if (picked == null)
			return ActionEffect.None;

		List<PresentationObject> toMove = picked.Select(entity.CreateObject).ToList();
		await _busy.RunAsync(() => action.ApplySplitAction(toMove));
		return ActionEffect.SiblingAdded;
	}

	/// <summary>
	/// ActionOnMassmedia.Clone: одна дата — начало новой акции (решение заказчика 29.10.2026), кампании галочками,
	/// агентство новой кампании — по проверке ядра (PlanCloneAgencies, Д-46). Отказы по выпускам — таблицей,
	/// затем — страница новой акции (десктоп показывает её выпуски журналом).
	/// </summary>
	private async Task<ActionEffect> CloneAction(Merlin.Classes.ActionOnMassmedia action)
	{
		var model = await _busy.RunAsync(() =>
		{
			DataTable campaigns = action.Campaigns();
			var plans = new Dictionary<int, Merlin.Classes.ActionOnMassmedia.CloneAgencyPlan>();
			foreach (DataRow row in campaigns.Rows)
			{
				DataRow source = row;
				var plan = new Merlin.Classes.ActionOnMassmedia.CloneAgencyPlan(name => source[name]);
				plans[plan.CampaignId] = plan;
			}
			Merlin.Classes.ActionOnMassmedia.PlanCloneAgencies(plans.Values);
			return new ActionCloneForm.Model
			{
				CampaignEntity = Merlin.Classes.ActionOnMassmedia.CampaignListEntity(),
				Campaigns = campaigns,
				Plans = plans,
				Chosen = plans.Values.Where(p => p.Candidates.Count > 1).ToDictionary(p => p.CampaignId, p => p.NewAgencyId),
				StartDate = DateTime.Today,
			};
		});

		string caption = Tr.Format("Клонировать рекламную акцию № {0}", action.ActionId);
		while (true)
		{
			if (await _dialogs.ShowAsync(caption, builder =>
				{
					builder.OpenComponent<ActionCloneForm>(0);
					builder.AddComponentParameter(1, nameof(ActionCloneForm.Value), model);
					builder.CloseComponent();
				}, okText: Tr.T("Клонировать"), wide: true) != DialogOutcome.Ok)
				return ActionEffect.None;

			model.Message = await _busy.RunAsync(() => CloneProblem(model));
			if (model.Message == null)
				break;
		}

		Merlin.Classes.ActionOnMassmedia? newAction = null;
		DataTable? errors = null;
		await _busy.RunAsync(() =>
		{
			List<int> campaignIds = model.Selected.Select(r => Convert.ToInt32(r["campaignID"])).ToList();
			var chosen = model.Chosen.Where(c => c.Value != null && model.Selected.Any(r => model.PlanOf(r).CampaignId == c.Key))
				.ToDictionary(c => c.Key, c => c.Value!.Value);
			newAction = action.ApplyClone(model.StartDate!.Value.Date, campaignIds, out errors, chosen);
		});
		if (errors is { Rows.Count: > 0 })
			await _tables.ShowAsync(Tr.T("Ошибки клонирования"), errors,
				new Entity.Attribute("issueDate", "Дата", "datetime"), // i18n-ok: Alias переводится при показе (ObjectList)
				new Entity.Attribute("description", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)
		_navigation.NavigateTo(FogSoft.Web.Components.Pages.ActionPage.Url(newAction!.ActionId));
		return ActionEffect.SiblingAdded;
	}

	/// <summary>Почему по «ОК» клонировать нельзя (то же, что SelectCampaignsForm.PrepareCloneData); null — можно.</summary>
	private static string? CloneProblem(ActionCloneForm.Model model)
	{
		if (model.StartDate == null)
			return Tr.T("Укажите начало новой акции.");
		if (model.StartDate.Value.Date < DateTime.Today)
			return MessageAccessor.GetMessage("NotAllowedDataInThePast");
		if (model.Selected.Count == 0)
			return MessageAccessor.GetMessage("NoCampaignSelected");

		var plans = new List<Merlin.Classes.ActionOnMassmedia.CloneAgencyPlan>();
		var names = new Dictionary<int, string>();
		foreach (DataRow row in model.Selected)
		{
			var plan = model.PlanOf(row);
			if (plan.State == Merlin.Classes.ActionOnMassmedia.CloneAgencyState.Missing)
				return Tr.Format("У радиостанции кампании «{0}» нет действующего агентства: снимите с неё галочку.", row["name"]);
			// Где агентств несколько, выбор — в списке окна (по умолчанию прежнее, если оно ещё действует).
			if (model.Chosen.TryGetValue(plan.CampaignId, out int? chosen) && (chosen == null || !plan.TryChoose(chosen.Value)))
				return Tr.Format(Merlin.Properties.Resources.CloneAgencyNotChosen, row["name"]);
			plans.Add(plan);
			names[plan.CampaignId] = Convert.ToString(row["name"]) ?? "";
		}
		var collision = Merlin.Classes.ActionOnMassmedia.FindCloneAgencyCollision(plans);
		if (collision != null)
			return Tr.Format(Merlin.Properties.Resources.CloneAgencyCollision,
				names[collision.Value.first.CampaignId], names[collision.Value.second.CampaignId]);
		if (Merlin.Classes.ActionOnMassmedia.ArePaymentKindsMixed(model.Selected.Select(r => Convert.ToInt32(r["paymentTypeID"]))))
			return MessageAccessor.GetMessage(Merlin.Classes.ActionOnMassmedia.PaymentKindMixedMessage);
		return null;
	}

	/// <summary>ActionOnMassmedia.ShowRollers: журнал «Статистика по роликам» под одну акцию.</summary>
	private async Task<ActionEffect> ShowActionRollers(Merlin.Classes.ActionOnMassmedia action)
	{
		Entity entity = EntityManager.GetEntity((int)Merlin.Entities.ActionRollersStat);
		var filter = new Dictionary<string, object>(StringComparer.InvariantCultureIgnoreCase)
		{
			[Merlin.Classes.Action.ParamNames.ActionId] = action.ActionId,
		};
		DataTable rows = await _busy.RunAsync(() => entity.GetContent(filter));
		await _tables.ShowAsync(Tr.Format("Статистика по роликам для акции №{0}", action.ActionId), entity, rows);
		return ActionEffect.None;
	}

	/// <summary>
	/// Campaign.PrintTransfers: перенесённые трафиком выпуски кампании (журнал 206); нет —
	/// сообщение CampaignHaveNotTransfers, как в десктопе.
	/// </summary>
	private async Task<ActionEffect> ShowCampaignTransfers(PresentationObject campaign)
	{
		DataTable rows = await _busy.RunAsync(() => Merlin.Classes.CampaignChange.Transfers(campaign));
		string caption = Tr.T(Merlin.Properties.Resources.CampaignIssuesTransfersTitle);
		if (rows.Rows.Count == 0)
			await ShowInfo(caption, MessageAccessor.GetMessage("CampaignHaveNotTransfers"));
		else
			await _tables.ShowAsync(caption, EntityManager.GetEntity((int)Merlin.Entities.CampaignIssuesTransfers), rows, wide: true);
		return ActionEffect.None;
	}

	/// <summary>
	/// BalanceStatRow «Открыть журнал акций»: переход на журнал подтверждённых акций с отбором
	/// из строки (фирма или группа компаний, группа станций, менеджер, период). Пунктов журнала
	/// три (Рекламный отдел, Бухгалтерия, Трафик) и права на них отдельные — берём первый
	/// доступный пользователю.
	/// </summary>
	private const string FirmBalanceJumpAction = "Jump2FirmBalance";

	/// <summary>
	/// FirmBalanceIssues.Jump2FirmBalanceJournal: окончание периода — дата отбора «Баланса для всех
	/// фирм» (десктоп берёт journal.Filters["theDate"]), без неё — неделя назад; начало — на полгода
	/// раньше. Из того же отбора — агентство и «с оплатой / без оплаты» (десктоп оставлял агентства
	/// неотмеченными, и без них баланс нулевой); нет агентства — то, что было на экране баланса
	/// в прошлый раз. Экран сразу показывает баланс (?show=1); десктоп ждал «Обновить».
	/// </summary>
	private Task<ActionEffect> OpenFirmBalance(Merlin.Classes.FirmBalance row)
	{
		IReadOnlyDictionary<string, object>? journal = new[] { "miBalance", "miBalanceFromRSection" }
			.Select(code => _filters.Applied("journal/" + code)).FirstOrDefault(f => f != null);
		string screen = FogSoft.Web.Components.Pages.FirmBalance.Screen;

		DateTime end = journal != null && journal.TryGetValue("theDate", out object? date)
			&& DateTime.TryParse(date?.ToString(), out DateTime parsed) ? parsed.Date : DateTime.Today.AddDays(-7);

		var preset = new Dictionary<string, object>
		{
			[Merlin.Classes.FirmBalanceReport.ParamNames.StartOfInterval] = end.AddMonths(-6),
			[Merlin.Classes.FirmBalanceReport.ParamNames.EndOfInterval] = end,
			[Merlin.Classes.FirmBalanceReport.ParamNames.FirmId] = row.FirmID,
		};

		if (journal != null && journal.TryGetValue("agencyID", out object? agency) && agency != null && agency != DBNull.Value)
			preset[Merlin.Classes.FirmBalanceReport.ParamNames.Agencies] = agency + ",";
		else if (_filters.Applied(screen) is { } last
			&& last.TryGetValue(Merlin.Classes.FirmBalanceReport.ParamNames.Agencies, out object? agencies) && agencies != null)
			preset[Merlin.Classes.FirmBalanceReport.ParamNames.Agencies] = agencies;

		foreach ((string from, string to) in new[] { ("showWhite", Merlin.Classes.FirmBalanceReport.ParamNames.ShowWhite),
			("showBlack", Merlin.Classes.FirmBalanceReport.ParamNames.ShowBlack) })
			if (journal != null && journal.TryGetValue(from, out object? flag) && flag != null)
				preset[to] = flag;

		_filters.Preset(screen, preset);
		_navigation.NavigateTo("/firm-balance?show=1");
		return Task.FromResult(ActionEffect.None);
	}

	private async Task<ActionEffect> OpenActionJournal(PresentationObject row)
	{
		string? code = new[] { "miActionJournal", "miActionJournalBuh", "miActionJournalTraffic" }
			.FirstOrDefault(c => _menuAccess.CheckBrowser(c) == JournalAccess.Allowed);
		if (code == null)
		{
			await ShowInfo(Tr.T("Открыть журнал акций"), Tr.T("Нет доступа к журналу подтверждённых рекламных акций."));
			return ActionEffect.None;
		}

		_filters.Preset("browser/" + code, Merlin.Classes.BonusStatRow.ActionJournalFilter(row));
		_navigation.NavigateTo("/browser/" + code);
		return ActionEffect.None;
	}

	/// <summary>
	/// «Открыть журнал акций» из реестра счетов: активированная акция — журнал подтверждённых, макет — журнал
	/// макетов; отбор — только № акции (даты не задаём, чтобы журнал не спрятал акцию периодом по умолчанию).
	/// </summary>
	private async Task<ActionEffect> OpenBillRegisterActionJournal(PresentationObject row)
	{
		bool confirmed = Merlin.Classes.BillRegisterRowActions.IsActionConfirmed(row);
		string? code = (confirmed
				? new[] { "miActionJournal", "miActionJournalBuh", "miActionJournalTraffic" }
				: new[] { "miActionJournalUnconfirmed" })
			.FirstOrDefault(c => _menuAccess.CheckBrowser(c) == JournalAccess.Allowed);
		if (code == null)
		{
			await ShowInfo(Tr.T("Открыть журнал акций"), confirmed
				? Tr.T("Нет доступа к журналу подтверждённых рекламных акций.")
				: Tr.T("Нет доступа к журналу макетов рекламных акций."));
			return ActionEffect.None;
		}

		_filters.Preset("browser/" + code, Merlin.Classes.BillRegisterRowActions.ActionJournalFilter(row));
		_navigation.NavigateTo("/browser/" + code);
		return ActionEffect.None;
	}

	/// <summary>
	/// HeadCompany.EditFirms: фирмы галочками из всех (SelectionForm с чекбоксами), отмеченные
	/// переносятся в эту группу. Перечитывается сама группа — видно добавленные фирмы; если
	/// какая-то прежняя группа опустела и исчезла — дерево от родителя.
	/// </summary>
	private async Task<ActionEffect> EditHeadCompanyFirms(Merlin.Classes.HeadCompany headCompany)
	{
		Entity firms = EntityManager.GetEntity((int)Merlin.Entities.Firm);
		DataTable candidates = await _busy.RunAsync(headCompany.GetFirmsForReassign);
		IReadOnlyList<DataRow>? picked = await PickAsync(Tr.T("Фирмы-заказчики"), firms, candidates, Tr.T("Добавить в группу"),
			multiselect: true);
		if (picked == null || picked.Count == 0)
			return ActionEffect.None;

		List<PresentationObject> items = picked.Select(firms.CreateObject).ToList();
		bool groupRemoved = await _busy.RunAsync(() => headCompany.ApplyFirmsReassign(items));
		return groupRemoved ? ActionEffect.SiblingAdded : ActionEffect.Changed;
	}

	/// <summary>
	/// PackModulePricelist.AssignExisting: новая строка содержимого пакета с прайс-листом
	/// пакета — карточка (станция → модуль → прайс-лист модуля, зависимые списки); сохраняет
	/// карточка, как в десктопе (ShowPassport).
	/// </summary>
	private async Task<ActionEffect> AddModuleToPack(Merlin.Classes.PackModulePricelist pricelist)
	{
		PresentationObject content = EntityManager.GetEntity((int)Merlin.Entities.PackModuleContent).NewObject;
		content[Merlin.Classes.Pricelist.ParamNames.PricelistId] = pricelist.PricelistId;
		return await _passports.ShowAsync(content, isNew: true) ? ActionEffect.ChildAdded : ActionEffect.None;
	}

	/// <summary>
	/// ModulePricelist.EditTariffList: SelectionForm с чекбоксами по тарифам станции, отмечены
	/// входящие в модуль (isObjectSelected с сервера); запись — разница: добавленные и снятые.
	/// </summary>
	private Task<ActionEffect> EditModuleTariffs(PresentationObject modulePricelist) =>
		EditMembership(Tr.T("Тарифы для модуля"), EntityManager.GetEntity((int)Merlin.Entities.Tariff),
			() => Merlin.Classes.ModuleTariffList.Load(modulePricelist), Merlin.Classes.ModuleTariffList.SelectedColumn,
			(added, removed) => Merlin.Classes.ModuleTariffList.Apply(modulePricelist, added, removed));

	/// <summary>
	/// ComboModuleContainer.AssignNew (EditModules): каталог модулей активных станций галочками,
	/// входящие в комбо-модуль отмечены; запись — добавленные и снятые.
	/// </summary>
	private Task<ActionEffect> EditComboModuleComposition(PresentationObject comboModule) =>
		EditMembership(Tr.T("Модули комбо-модуля"), EntityManager.GetEntity((int)Merlin.Entities.Module),
			() => Merlin.Classes.ComboModuleComposition.Load(comboModule), Merlin.Classes.ComboModuleComposition.SelectedColumn,
			(added, removed) => Merlin.Classes.ComboModuleComposition.Apply(comboModule, added, removed));

	/// <summary>
	/// Набор состава галочками — веб-аналог SelectionForm(..., showCheckboxes: true) с
	/// Added/Deleted: процедура отдаёт кандидатов с признаком «уже входит» (<paramref name="selectedColumn"/>),
	/// они отмечены при открытии; по «Сохранить» — разница: новые отметки и снятые.
	/// </summary>
	private async Task<ActionEffect> EditMembership(string caption, Entity entity, Func<DataTable> load, string selectedColumn,
		Action<List<PresentationObject>, List<PresentationObject>> apply)
	{
		DataTable rows = await _busy.RunAsync(load);
		List<DataRow> before = rows.Columns.Contains(selectedColumn)
			? rows.Rows.Cast<DataRow>().Where(r => r[selectedColumn] is true).ToList()
			: new List<DataRow>();

		IReadOnlyList<DataRow>? after = await PickAsync(caption, entity, rows, Tr.T("Сохранить"),
			multiselect: true, initiallySelected: before);
		if (after == null)
			return ActionEffect.None;

		var added = after.Except(before).Select(entity.CreateObject).ToList();
		var removed = before.Except(after).Select(entity.CreateObject).ToList();
		if (added.Count == 0 && removed.Count == 0)
			return ActionEffect.None;

		await _busy.RunAsync(() => apply(added, removed));
		return ActionEffect.Changed;
	}

	/// <summary>AdvertType.AssignNew: карточка нового дочернего предмета рекламы.</summary>
	private async Task<ActionEffect> AddChildAdvertType(Merlin.Classes.AdvertType advertType)
	{
		PresentationObject draft = advertType.CreateChildDraft();
		return await _passports.ShowAsync(draft, isNew: true) ? ActionEffect.ChildAdded : ActionEffect.None;
	}

	/// <summary>
	/// PackageDiscountPriceList.AssignNew: у прайс-листа без станций — именованная карточка
	/// «Радиостанции» (типы кампаний + станции галочками, AssignMany), у прайс-листа со станциями —
	/// обычное «Добавить» одной станции (base.AssignNew).
	/// </summary>
	private async Task<ActionEffect> AddPackageDiscountStations(PresentationObject pricelist)
	{
		if (!await _busy.RunAsync(() => Merlin.Classes.PackageDiscountStations.NeedsAssignment(pricelist)))
			return await AssignNew(pricelist);

		DataSet data = await _busy.RunAsync(() => Merlin.Classes.PackageDiscountStations.Prepare(pricelist));
		bool ok = await _namedPassports.ShowAsync(pricelist, Merlin.Classes.PackageDiscountStations.PassportName,
			Tr.T("Радиостанции"), isNew: true,
			values => Merlin.Classes.PackageDiscountStations.Validate(pricelist, values),
			values => Merlin.Classes.PackageDiscountStations.Apply(pricelist, values),
			data, fieldsEntity: EntityManager.GetEntity((int)Merlin.Entities.PackageDiscountMassmedia));
		return ok ? ActionEffect.ChildAdded : ActionEffect.None;
	}

	/// <summary>ActionOnMassmedia.Restore: акция возвращается в журнал макетов.</summary>
	private async Task<ActionEffect> RestoreAction(Merlin.Classes.ActionOnMassmedia action)
	{
		await _busy.RunAsync(action.ApplyRestore);
		await ShowInfo(Tr.T("Восстановить рекламную акцию"), MessageAccessor.GetMessage("ActionRestored"));
		return ActionEffect.Deleted;
	}

	// ---------- Партия 2: небольшие окна ----------

	/// <summary>
	/// ActionOnMassmedia.ChangePaymentTypeMass: тип оплаты из действующих и кампании
	/// галочками (ChangePaymentTypeMassForm), затем по одной кампании best-effort; отказы —
	/// таблицей. «ОК» без типа или без кампаний — сообщение, окно остаётся (в десктопе
	/// кнопка просто погашена).
	/// </summary>
	private async Task<ActionEffect> ChangePaymentTypeMass(Merlin.Classes.ActionOnMassmedia action)
	{
		var model = await _busy.RunAsync(() => new PaymentTypeMassForm.Model
		{
			PaymentTypes = Merlin.Classes.ActionOnMassmedia.LoadActivePaymentTypes(),
			CampaignEntity = Merlin.Classes.ActionOnMassmedia.CampaignListEntity(),
			Campaigns = action.Campaigns(),
		});

		while (true)
		{
			if (await _dialogs.ShowAsync(Tr.T("Сменить тип оплаты"), builder =>
				{
					builder.OpenComponent<PaymentTypeMassForm>(0);
					builder.AddComponentParameter(1, nameof(PaymentTypeMassForm.Value), model);
					builder.CloseComponent();
				}, okText: Tr.T("Сменить"), wide: true) != DialogOutcome.Ok)
				return ActionEffect.None;

			model.Message = model.PaymentTypeId == null ? Tr.T("Выберите тип оплаты.")
				: model.Selected.Count == 0 ? MessageAccessor.GetMessage("NoCampaignSelected")
				: null;
			if (model.Message == null)
				break;
		}

		DataTable? errors = null;
		await _busy.RunAsync(() => action.ApplyPaymentTypeChangeMass(model.PaymentTypeId!.Value, model.Selected, out errors));
		if (errors is { Rows.Count: > 0 })
			await _tables.ShowAsync(Tr.T("Ошибки смены типа оплаты"), errors,
				new Entity.Attribute("description", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)
		return ActionEffect.Changed;
	}

	/// <summary>
	/// ActionOnMassmedia.ChangeAgencyMass: кампании галочками и агентство из подходящих всем
	/// отмеченным (ChangeAgencyMassForm), затем по одной кампании best-effort; итог — счётчиком,
	/// отказы — таблицей. «Сменить» без кампаний или без агентства — сообщение, окно остаётся
	/// (в десктопе кнопка погашена).
	/// </summary>
	private async Task<ActionEffect> ChangeAgencyMass(Merlin.Classes.ActionOnMassmedia action)
	{
		string title = Tr.T("Сменить рекламное агентство");
		var model = await _busy.RunAsync(() =>
		{
			var candidates = new Merlin.Classes.ActionOnMassmedia.AgencyMassCandidates();
			return new AgencyMassForm.Model
			{
				Candidates = candidates,
				Agencies = candidates.For(Array.Empty<PresentationObject>()),
				CampaignEntity = Merlin.Classes.ActionOnMassmedia.CampaignListEntity(Merlin.Classes.ActionOnMassmedia.AgencyMassListSelector),
				Campaigns = action.Campaigns(),
			};
		});

		while (true)
		{
			if (await _dialogs.ShowAsync(title, builder =>
				{
					builder.OpenComponent<AgencyMassForm>(0);
					builder.AddComponentParameter(1, nameof(AgencyMassForm.Value), model);
					builder.CloseComponent();
				}, okText: Tr.T("Сменить"), wide: true) != DialogOutcome.Ok)
				return ActionEffect.None;

			model.Message = model.Selected.Count == 0 ? MessageAccessor.GetMessage("NoCampaignSelected")
				: model.AgencyId == null ? Tr.T("Выберите рекламное агентство.")
				: null;
			if (model.Message == null)
				break;
		}

		DataTable? errors = null;
		int changed = await _busy.RunAsync(() => action.ApplyAgencyChangeMass(model.AgencyId!.Value, model.Selected, out errors));
		if (errors is { Rows.Count: > 0 })
			await _tables.ShowAsync(Tr.Format("Изменено кампаний: {0}, не изменено: {1}", changed, errors.Rows.Count), errors,
				new Entity.Attribute("description", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)
		else
			await ShowInfo(title, Tr.Format("Изменено кампаний: {0}", changed));
		return ActionEffect.Changed;
	}

	/// <summary>
	/// CampaignDay.TransferDay: исходный день, срок прайс-листа, новая дата; после
	/// переноса — сообщение о цене акции, как RecalculateAndShowPriceChange десктопа.
	/// Отказ процедуры (занятое окно и т.п.) — обычная ошибка действия.
	/// </summary>
	private async Task<ActionEffect> TransferDay(PresentationObject day)
	{
		var model = await _busy.RunAsync(() =>
		{
			DateTime source = Merlin.Classes.CampaignDayTransfer.Day(day);
			return new DayTransferForm.Model
			{
				Source = source,
				Target = source,
				Pricelist = Merlin.Classes.CampaignDayTransfer.PricelistPeriod(day),
			};
		});

		while (true)
		{
			if (await _dialogs.ShowAsync(Tr.T("Перенос дня"), builder =>
				{
					builder.OpenComponent<DayTransferForm>(0);
					builder.AddComponentParameter(1, nameof(DayTransferForm.Value), model);
					builder.CloseComponent();
				}, okText: Tr.T("Перенести")) != DialogOutcome.Ok)
				return ActionEffect.None;

			// В десктопе «ОК» с той же датой уходит в процедуру; здесь — просто нечего делать.
			model.Message = model.Target.Date == model.Source.Date ? Tr.T("Выберите другую дату.") : null;
			if (model.Message == null)
				break;
		}

		string priceMessage = await _busy.RunAsync(() => Merlin.Classes.CampaignDayTransfer.Apply(day, model.Target.Date));
		await ShowInfo(Tr.T("Перенос дня"), priceMessage);
		return ActionEffect.SiblingAdded;
	}

	/// <summary>
	/// Action.SetAdvertTypeOrSubstituteRoller: окно со списком роликов акции (журнал 1244),
	/// у строк — «Назначить предмет рекламы» и «Заменить рекламный ролик». Список
	/// перечитывается после каждого действия; по закрытии перечитывается и сама акция.
	/// </summary>
	/// <param name="title">Заголовок окна; null — «Ролики рекламной акции № N».</param>
	private async Task<ActionEffect> EditActionRollers(Merlin.Classes.Action action, string? title = null)
	{
		Entity entity = EntityManager.GetEntity((int)Merlin.Entities.ActionRollers);
		int actionId = action.ActionId;
		string caption = title ?? Tr.Format("Ролики рекламной акции № {0}", actionId);
		await _dialogs.ShowAsync(caption, builder =>
		{
			builder.OpenComponent<LiveObjectList>(0);
			builder.AddComponentParameter(1, nameof(LiveObjectList.Entity), entity);
			builder.AddComponentParameter(2, nameof(LiveObjectList.Load), (Func<DataTable>)(() => Merlin.Classes.ActionRollerChange.Load(actionId)));
			builder.AddComponentParameter(3, nameof(LiveObjectList.Title), caption);
			builder.CloseComponent();
		}, okText: Tr.T("Закрыть"), wide: true, showCancel: false);
		return ActionEffect.Changed;
	}

	// ---------- Партия 3: активация ----------

	/// <summary>
	/// ActionOnMassmedia.ActivateAction. Предпросмотр — сразу прогон без переноса и показ
	/// результата. Активация: ролики без предмета рекламы — окно роликов акции (назначить),
	/// повторная проверка, если остались — отказ; выпуски программ без предмета — окно
	/// «Предметы рекламы» каждой такой кампании и так же отказ, если остались (иначе
	/// ActionActivate удалит их); затем «Параметры активации», прогон и результат одним окном
	/// (ActivationResultView) вместо трёх журналов десктопа. Акция без фатальной ошибки
	/// уходит из журнала макетов — для этого экрана это удаление.
	/// </summary>
	private async Task<ActionEffect> ActivateAction(Merlin.Classes.ActionOnMassmedia action, bool isTest)
	{
		string activate = Tr.T("Активировать");
		var settings = Merlin.Classes.ActionOnMassmedia.ActivationSettings.NoTransfer;

		if (!isTest)
		{
			bool rollersWithout = false, programIssuesWithout = false;
			await _busy.RunAsync(() => action.CheckAdvertTypes(out rollersWithout, out programIssuesWithout));
			if (rollersWithout)
			{
				await EditActionRollers(action, Tr.Format("Назначьте предмет рекламы роликам акции № {0}", action.ActionId));
				await _busy.RunAsync(() => action.CheckAdvertTypes(out rollersWithout, out _));
				if (rollersWithout)
				{
					await ShowInfo(activate, MessageAccessor.GetMessage("ActivationWithRollersWithoutAdvType"));
					return ActionEffect.Changed;
				}
			}
			if (programIssuesWithout)
			{
				// то же для выпусков программ: окно «Предметы рекламы» каждой такой спонсорской
				// кампании, затем проверить ещё раз; остались — не активировать (ActionActivate
				// удалил бы их как непрошедшие)
				List<PresentationObject> parts = await _busy.RunAsync(() => action.ProgramPartsWithoutAdvertType());
				foreach (PresentationObject programs in parts)
					if (await SetSponsorIssuesAdvertType(programs) != ActionEffect.Changed)
						break;
				await _busy.RunAsync(() => action.CheckAdvertTypes(out _, out programIssuesWithout));
				if (programIssuesWithout)
				{
					await ShowInfo(activate, Tr.T(Merlin.Properties.Resources.ActivationWithProgramIssuesWithoutAdvType));
					return ActionEffect.Changed;
				}
			}

			settings = new Merlin.Classes.ActionOnMassmedia.ActivationSettings { TransferAttemptCount = 1 };
			if (await _dialogs.ShowAsync(Tr.T("Параметры активации"), builder =>
				{
					builder.OpenComponent<ActivationSettingsForm>(0);
					builder.AddComponentParameter(1, nameof(ActivationSettingsForm.Value), settings);
					builder.CloseComponent();
				}, okText: activate) != DialogOutcome.Ok)
				return ActionEffect.None;
		}

		var result = await _busy.RunAsync(() => action.RunActivation(isTest, settings));
		await _dialogs.ShowAsync(
			isTest ? Tr.T("Предварительный просмотр результатов активации") : Tr.T("Результаты активации"),
			builder =>
			{
				builder.OpenComponent<ActivationResultView>(0);
				builder.AddComponentParameter(1, nameof(ActivationResultView.Value), result);
				builder.CloseComponent();
			}, okText: Tr.T("Закрыть"), wide: true, showCancel: false);

		return !isTest && result.FatalError == null ? ActionEffect.Deleted : ActionEffect.None;
	}

	/// <summary>ActionRoller.SetAdvertType: выбор предмета рекламы, запись.</summary>
	private async Task<ActionEffect> SetActionRollerAdvertType(PresentationObject roller)
	{
		Entity entity = EntityManager.GetEntity((int)Merlin.Entities.AdvertTypeChild);
		DataRow? advertType = (await PickAsync(Tr.T("Выбор предмета рекламы"), entity, null, Tr.T("Назначить")))?[0];
		if (advertType == null)
			return ActionEffect.None;

		await _busy.RunAsync(() => Merlin.Classes.ActionRollerChange.SetAdvertType(roller, PickedId(entity, advertType)));
		return ActionEffect.Changed;
	}

	/// <summary>
	/// ActionRoller.SubstituteRoller: новый ролик из роликов фирмы — во всех кампаниях
	/// акции сразу. Незаменённые — одной таблицей (десктоп показывает журнал на каждую
	/// кампанию), затем сообщение о цене акции.
	/// </summary>
	private async Task<ActionEffect> SubstituteActionRoller(PresentationObject roller)
	{
		Entity rollers = EntityManager.GetEntity((int)Merlin.Entities.Roller);
		DataTable candidates = await _busy.RunAsync(() => Merlin.Classes.ActionRollerChange.SubstituteCandidates(roller));
		DataRow? picked = (await PickAsync(Tr.T("Заменить рекламный ролик"), rollers, candidates, Tr.T("Заменить")))?[0];
		if (picked == null)
			return ActionEffect.None;

		var (unsubstituted, priceMessage) = await _busy.RunAsync(() =>
			Merlin.Classes.ActionRollerChange.Substitute(roller, Convert.ToInt32(PickedId(rollers, picked))));

		if (unsubstituted != null)
			await _tables.ShowAsync(Tr.T("Незамененные ролики"), unsubstituted,
				new Entity.Attribute("windowDateOriginal", "Дата выпуска", "datetime"), // i18n-ok: Alias переводится при показе (ObjectList)
				new Entity.Attribute("message", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)
		await ShowInfo(Tr.T("Заменить рекламный ролик"), priceMessage);
		return ActionEffect.Changed;
	}

	/// <summary>
	/// ActionOnMassmedia «Редактировать» / карточка — страница акции. В десктопе это модальная
	/// ActionForm поверх журнала; здесь переход внутри приложения (circuit тот же, вход не нужен).
	/// </summary>
	private Task<ActionEffect> OpenActionPage(Merlin.Classes.ActionOnMassmedia action)
	{
		_navigation.NavigateTo(FogSoft.Web.Components.Pages.ActionPage.Url(action.ActionId));
		return Task.FromResult(ActionEffect.None);
	}

	/// <summary>
	/// CampaignPart.DoAction(Delete) у кампании: вопрос тем же текстом, удаление, пересчёт акции
	/// и сообщение о её цене — как в десктопе (RecalculateAndShowPriceChange).
	/// </summary>
	private async Task<ActionEffect> DeleteCampaign(PresentationObject campaign)
	{
		if (await _dialogs.ShowAsync(
				Tr.T("Удаление"),
				builder => builder.AddContent(0, campaign.DeleteConfirmationText),
				okText: Tr.T("Удалить")) != DialogOutcome.Ok)
			return ActionEffect.None;

		string? priceMessage = await _busy.RunAsync(() => Merlin.Classes.ActionWorkspace.DeleteCampaign(campaign));
		if (priceMessage == null)
			return ActionEffect.None;

		await ShowInfo(Tr.T("Удаление"), priceMessage);
		return ActionEffect.Deleted;
	}

	/// <summary>
	/// CampaignPart.DoAction(Delete) у узла дерева кампании: вопрос тем же текстом, удаление и
	/// пересчёт акции одной транзакцией, сообщение о её цене. На «Отмене» пересчёта нет.
	/// </summary>
	private async Task<ActionEffect> DeleteCampaignPart(PresentationObject part)
	{
		if (await _dialogs.ShowAsync(
				Tr.T("Удаление"),
				builder => builder.AddContent(0, part.DeleteConfirmationText),
				okText: Tr.T("Удалить")) != DialogOutcome.Ok)
			return ActionEffect.None;

		string priceMessage = await _busy.RunAsync(() => Merlin.Classes.CampaignIssuesDeletion.DeletePart(part));
		await ShowInfo(Tr.T("Удаление"), priceMessage);
		return ActionEffect.Deleted;
	}

	/// <summary>
	/// «Редактировать» у кампании (журналы акций, список кампаний страницы акции) — страница акции
	/// с отмеченной кампанией: у модульной — вкладка «Модули», у линейной — «Рекламные окна».
	/// </summary>
	private Task<ActionEffect> OpenCampaignPlacement(PresentationObject campaign)
	{
		int? actionId = Merlin.Classes.ActionWorkspace.ActionIdOf(campaign);
		if (actionId != null)
		{
			int campaignId = Convert.ToInt32(campaign.IDs[0]);
			_navigation.NavigateTo(Merlin.Classes.ActionWorkspace.IsModularCampaign(campaign)
				? FogSoft.Web.Components.Pages.ActionPage.ModulesUrl(actionId.Value, campaignId)
				: FogSoft.Web.Components.Pages.ActionPage.WindowsUrl(actionId.Value, campaignId));
		}
		return Task.FromResult(ActionEffect.None);
	}

	/// <summary>
	/// Пункты 151/481 у узлов «Программы для спонсоров» / «Рекламные ролики» спонсорской кампании (десктоп — CampaignForm в
	/// режиме программ или роликов) — страница акции на вкладке «Спонсорство» с этой кампанией: программы и бонусные ролики
	/// там на одной вкладке (В-27).
	/// </summary>
	private async Task<ActionEffect> OpenSponsorPlacement(PresentationObject part)
	{
		int? actionId = await _busy.RunAsync(() => Merlin.Classes.SponsorCampaignPartView.ActionIdOf(part));
		if (actionId != null)
			_navigation.NavigateTo(FogSoft.Web.Components.Pages.ActionPage.SponsorshipUrl(actionId.Value,
				Merlin.Classes.SponsorCampaignPartView.CampaignIdOf(part)));
		return ActionEffect.None;
	}

	/// <summary>Issue.UpdatePosition: позиция, пересчёт акции и сообщение о её цене.</summary>
	private async Task<ActionEffect> SetIssuePosition(PresentationObject issue, string actionName)
	{
		string priceMessage = await _busy.RunAsync(() => Merlin.Classes.RollerIssueChange.SetPosition(issue, actionName));
		await ShowInfo(Tr.T(issue.Entity.ActionList?.FirstOrDefault(a => a.Name == actionName)?.Alias ?? actionName), priceMessage);
		return ActionEffect.Changed;
	}

	/// <summary>CampaignPart.DoAction(Delete) у выпуска: вопрос, удаление и пересчёт одной транзакцией, сообщение о цене.</summary>
	private async Task<ActionEffect> DeleteIssue(PresentationObject issue)
	{
		if (await _dialogs.ShowAsync(
				Tr.T("Удаление"),
				builder => builder.AddContent(0, issue.DeleteConfirmationText),
				okText: Tr.T("Удалить")) != DialogOutcome.Ok)
			return ActionEffect.None;

		string priceMessage = await _busy.RunAsync(() => Merlin.Classes.RollerIssueChange.Delete(issue));
		await ShowInfo(Tr.T("Удаление"), priceMessage);
		return ActionEffect.Deleted;
	}

	/// <summary>
	/// CampaignPart.SubstituteRollerForSingleIssue: выбор ролика фирмы («Выберите ролик для
	/// замены.»), замена в одном выпуске, пересчёт; незаменённое — первой строкой причины.
	/// </summary>
	private async Task<ActionEffect> SubstituteIssueRoller(PresentationObject issue)
	{
		string title = Tr.T("Заменить рекламный ролик");
		DataTable? candidates = await _busy.RunAsync(() => Merlin.Classes.RollerIssueChange.SubstituteCandidates(issue));
		if (await ChooseSubstituteRoller(title, candidates) is not int rollerId)
			return ActionEffect.None;

		string? warning = null;
		string priceMessage = await _busy.RunAsync(() => Merlin.Classes.RollerIssueChange.Substitute(issue, rollerId, out warning));
		// Незаменённое (прошлое, закрытый день…) — первой строкой, как в десктопе, затем цена акции.
		await ShowOutcome(title, warning, priceMessage);
		return ActionEffect.Changed;
	}

	/// <summary>
	/// Ролик на замену в одном выпуске — CampaignPart.SubstituteRollerForSingleIssue: роликов нет — сообщение, иначе выбор
	/// одного («Выберите ролик для замены.»), пустой выбор не принимается. null — менять не на что или отказ.
	/// </summary>
	private async Task<int?> ChooseSubstituteRoller(string title, DataTable? candidates)
	{
		if (candidates == null)
		{
			await ShowInfo(title, Tr.T("Нет роликов на замену для данной фирмы."));
			return null;
		}

		var model = new RollerChecklistForm.Model
		{
			Rollers = candidates,
			Multiple = false,
			Question = Tr.T("Выберите ролик для замены."),
		};
		while (true)
		{
			if (await _dialogs.ShowAsync(title, builder =>
				{
					builder.OpenComponent<RollerChecklistForm>(0);
					builder.AddComponentParameter(1, nameof(RollerChecklistForm.Value), model);
					builder.CloseComponent();
				}, okText: Tr.T("Заменить"), wide: true) != DialogOutcome.Ok)
				return null;
			if (model.Selected.Count > 0)
				return model.Selected.First();
			model.Message = Tr.T("Выберите ролик для замены.");
		}
	}

	/// <summary>Итог действия над выпуском: что не вышло (если есть) — первым абзацем, затем текст о цене акции.</summary>
	private Task ShowOutcome(string caption, string? warning, string text) =>
		_dialogs.ShowAsync(caption, builder =>
		{
			if (warning != null)
			{
				builder.OpenElement(0, "p");
				builder.AddContent(1, warning);
				builder.CloseElement();
			}
			builder.AddContent(2, text);
		}, okText: Tr.T("Ок"), showCancel: false);

	/// <summary>
	/// Issue.UpdatePosition у выпуска модуля: позиция (ModuleIssueChange.SetPosition — свежая строка, проверка повтора позиции
	/// в акции, Д-20), пересчёт акции и сообщение о её цене.
	/// </summary>
	private async Task<ActionEffect> SetModuleIssuePosition(PresentationObject issue, string actionName)
	{
		int id = ModuleIssueIdOf(issue);
		Merlin.Classes.ModuleIssueChange.Result result = await _busy.RunAsync(() =>
			Merlin.Classes.ModuleIssueChange.SetPosition(id, Merlin.Classes.ModuleIssueChange.PositionOf(actionName)));
		await ShowInfo(Tr.T(issue.Entity.ActionList?.FirstOrDefault(a => a.Name == actionName)?.Alias ?? actionName), result.PriceMessage);
		return ActionEffect.Changed;
	}

	/// <summary>
	/// «Удалить» у выпуска модуля — CampaignPart.DoAction(Delete): вопрос тем же текстом (DeleteConfirmationText), модуль
	/// снимается на весь день, один пересчёт, сообщение о цене акции (ModuleIssueChange.Delete). Дерево журналов зовёт с пустым
	/// <paramref name="createdHere"/>; вкладка «Модули» — со своими кампаниями «создана здесь» и набором (В-21): опустевшая
	/// кампания удаляется в той же транзакции, <paramref name="campaignDeleted"/> узнаёт о ней сразу после записи, до сообщения.
	/// Отказ — исключение (текст — ErrorPresenter.Describe у владельца экрана).
	/// </summary>
	/// <returns>Выпуск удалён; false — пользователь отказался.</returns>
	public async Task<bool> DeleteModuleIssue(PresentationObject issue, ISet<int> createdHere,
		Merlin.Classes.ModuleDaySource.ModuleScope? scope, Action<int>? campaignDeleted)
	{
		int id = ModuleIssueIdOf(issue);
		// Вопрос десктопа и строкой ниже — что модуль снимается на весь день (все окна дня, а не одно).
		int windows = await _busy.RunAsync(() => Merlin.Classes.ModuleIssueChange.WindowCount(id));
		if (await _dialogs.ShowAsync(
				Tr.T("Удаление"),
				builder =>
				{
					builder.AddContent(0, issue.DeleteConfirmationText);
					builder.OpenElement(1, "p");
					builder.AddContent(2, Tr.Format("Модуль снимается на весь день — окон: {0}.", windows));
					builder.CloseElement();
				},
				okText: Tr.T("Удалить")) != DialogOutcome.Ok)
			return false;

		// Ролик, который пользователь видел в вопросе: заменили после вопроса — выпуск не удаляется (как «Удалить выпуски», 6.4).
		int acceptedRollerId = Convert.ToInt32(issue["rollerID"]);
		Merlin.Classes.ModuleIssueChange.Result result = await _busy.RunAsync(() =>
		{
			Merlin.Classes.ModuleIssueChange.Result removed = Merlin.Classes.ModuleIssueChange.Delete(id, acceptedRollerId, createdHere, scope);
			if (removed.DeletedCampaignId is int campaignId)
				campaignDeleted?.Invoke(campaignId);
			return removed;
		});
		// Опустевшую кампанию «создана здесь» удалить не вышло — причина первой строкой.
		await ShowOutcome(Tr.T("Удаление"), result.Warning, result.PriceMessage);
		return true;
	}

	/// <summary>
	/// ModuleIssue.DoAction(Substitute) — CampaignPart.SubstituteRollerForSingleIssue у выпуска модуля: ролик фирмы, затем
	/// RollerSubstitute на день выпуска (ModuleIssueChange.Substitute: ролик меняется во всех выпусках этого модуля кампании
	/// за день с тем же роликом, В-18); незаменённое — таблицей, как у замены ролика кампании, затем цена акции.
	/// Эффект — SiblingAdded, как там же: под днём меняются имена выпусков (модуль — ролик), перечитывать надо родителя
	/// (десктоп — OnParentChanged до кампании).
	/// </summary>
	private async Task<ActionEffect> SubstituteModuleIssueRoller(PresentationObject issue)
	{
		string title = Tr.T("Заменить рекламный ролик");
		int id = ModuleIssueIdOf(issue);
		DataTable? candidates = await _busy.RunAsync(() => Merlin.Classes.ModuleIssueChange.SubstituteCandidates(id));
		if (await ChooseSubstituteRoller(title, candidates) is not int rollerId)
			return ActionEffect.None;

		Merlin.Classes.ModuleIssueChange.Result result = await _busy.RunAsync(() => Merlin.Classes.ModuleIssueChange.Substitute(id, rollerId));
		if (result.Unsubstituted != null)
			await _tables.ShowAsync(Tr.T("Незамененные ролики"), result.Unsubstituted,
				new Entity.Attribute("windowDateOriginal", "Дата выпуска", "datetime"), // i18n-ok: Alias переводится при показе (ObjectList)
				new Entity.Attribute("message", "Ошибка", "nvarchar")); // i18n-ok: Alias переводится при показе (ObjectList)
		// Пересчёт после записанной замены не прошёл — причина первой строкой.
		await ShowOutcome(title, result.Warning, result.PriceMessage);
		return ActionEffect.SiblingAdded;
	}

	/// <summary>Campaign.ChangeAgency: правило «можно ли», агентства по правам, запись.</summary>
	private async Task<ActionEffect> ChangeCampaignAgency(PresentationObject campaign)
	{
		if (!Merlin.Classes.CampaignChange.IsPossible(campaign))
		{
			await ShowInfo(Tr.T("Сменить рекламное агентство"), Tr.T(Merlin.Properties.Resources.ChangeAgencyIsForbidden));
			return ActionEffect.None;
		}

		Entity agencies = EntityManager.GetEntity((int)Merlin.Entities.Agency);
		DataTable? candidates = Merlin.Classes.CampaignChange.AgencyCandidates(campaign)?.ToTable();
		DataRow? agency = (await PickAsync(Tr.T("Рекламное агентство"), agencies, candidates, Tr.T("Сменить")))?[0];
		if (agency == null)
			return ActionEffect.None;

		await _busy.RunAsync(() => Merlin.Classes.CampaignChange.ApplyAgency(campaign, Convert.ToInt32(PickedId(agencies, agency))));
		return ActionEffect.Changed;
	}

	/// <summary>Campaign.ChangePaymentType: правило «можно ли», выбор типа оплаты, запись.</summary>
	private async Task<ActionEffect> ChangeCampaignPaymentType(PresentationObject campaign)
	{
		if (!Merlin.Classes.CampaignChange.IsPossible(campaign))
		{
			await ShowInfo(Tr.T("Сменить тип оплаты"), Tr.T(Merlin.Properties.Resources.ChangePaymentTypeIsForbidden));
			return ActionEffect.None;
		}

		Entity types = EntityManager.GetEntity((int)Merlin.Entities.PaymentType);
		DataRow? type = (await PickAsync(Tr.T("Типы оплаты"), types, null, Tr.T("Сменить")))?[0];
		if (type == null)
			return ActionEffect.None;

		await _busy.RunAsync(() => Merlin.Classes.CampaignChange.ApplyPaymentType(campaign, Convert.ToInt32(PickedId(types, type))));
		return ActionEffect.Changed;
	}

	/// <summary>
	/// Выбор из списка — веб-аналог SelectionForm(entity, dataView, caption[, showCheckboxes,
	/// проверка]). <paramref name="rows"/> null — все строки сущности. Проверка выбора, как
	/// делегат SelectionForm: текст ошибки над списком, окно открыто снова с теми же отметками.
	/// </summary>
	/// <returns>Выбранные строки (одна без <paramref name="multiselect"/>); null — отказ.</returns>
	/// <param name="initiallySelected">Отмеченные при открытии (набор уже привязанных объектов).</param>
	private async Task<IReadOnlyList<DataRow>?> PickAsync(string caption, Entity entity, DataTable? rows, string okText,
		bool multiselect = false, Func<IReadOnlyList<DataRow>, string?>? validate = null,
		IReadOnlyList<DataRow>? initiallySelected = null)
	{
		ObjectSelector? selector = null;
		string? message = null;
		IReadOnlyList<DataRow>? previouslySelected = initiallySelected;

		while (true)
		{
			RenderFragment body = builder =>
			{
				if (message != null)
				{
					builder.OpenElement(0, "div");
					builder.AddAttribute(1, "class", "alert alert-danger");
					builder.AddContent(2, message);
					builder.CloseElement();
				}

				builder.OpenComponent<ObjectSelector>(3);
				builder.AddComponentParameter(4, nameof(ObjectSelector.SourceEntity), entity);
				builder.AddComponentParameter(5, nameof(ObjectSelector.SourceRows), rows);
				builder.AddComponentParameter(6, nameof(ObjectSelector.Multiselect), multiselect);
				builder.AddComponentParameter(7, nameof(ObjectSelector.InitialSelectedRows), previouslySelected);
				builder.AddComponentReferenceCapture(8, c => selector = (ObjectSelector)c);
				builder.CloseComponent();
			};

			if (await _dialogs.ShowAsync(caption, body, okText: okText) != DialogOutcome.Ok || selector == null)
				return null;

			IReadOnlyList<DataRow> selected = multiselect
				? selector.SelectedRows
				: selector.SelectedRow is { } row ? new[] { row } : Array.Empty<DataRow>();
			if (!multiselect && selected.Count == 0)
				return null;

			message = validate?.Invoke(selected);
			if (message == null)
				return selected;

			previouslySelected = selected;
		}
	}

	/// <summary>Ключ выбранной строки — то же, что SelectedObject.IDs[0] у SelectionForm.</summary>
	private static object PickedId(Entity entity, DataRow row) => row[entity.PKColumns[0]];

	private Task ShowInfo(string caption, string text) =>
		_dialogs.ShowAsync(caption, builder => builder.AddContent(0, text), okText: Tr.T("Ок"), showCancel: false);

	/// <summary>FakeContainer, ветка AddNew — то же для корня древовидного экрана.</summary>
	private async Task<ActionEffect> AddNew(object target)
	{
		var container = (FakeContainer)target;
		PresentationObject newObject = await _busy.RunAsync(container.CreateNewObject);
		if (!await _passports.ShowAsync(newObject, isNew: true))
			return ActionEffect.None;

		await _busy.RunAsync(() => container.CompleteNewObject(newObject));
		return ActionEffect.ChildAdded;
	}

	// ---------- Объект как обработчик действий ----------

	// IActionHandler в ядре нет — он объявлен в UI-половине, потому что его
	// DoAction принимает IWin32Window. Нужные три члена есть у обоих классов,
	// которые бывают целью меню, но общего интерфейса у них в вебе нет.

	private static Entity.Action[]? ActionList(object target) => target switch
	{
		PresentationObject po => po.ActionList,
		FakeContainer fc => fc.ActionList,
		_ => null
	};

	private bool IsEnabled(object target, string actionName, ViewType view) => target switch
	{
		// Карточка акции — страница акции: в метаданных у сущности 77 «Свойств» нет, а десктоп
		// открывает ActionForm без проверки (TreeView2.EditCurrentObject: нет «Редактировать» —
		// ShowPassport). Видна акция — страница открывается, без права правки — на просмотр.
		Merlin.Classes.ActionOnMassmedia action when actionName == Constants.EntityActions.ShowPassport
			=> Merlin.Classes.ActionWorkspace.CanView(action),
		// Паспорт «Свойства» акции — настоящее право Properties (как «Свойства» в десктопе).
		Merlin.Classes.ActionOnMassmedia action when actionName == ActionPropertiesName
			=> action.IsActionEnabled(Constants.EntityActions.ShowPassport, view),
		// Пункты выпуска модуля — по свежей строке и «Редактировать» акции (ModuleIssueChange.EnabledActions), а не по
		// строке списка или узла: у удалённой акции и без права погашены все. «Обновить» — как у всех.
		PresentationObject po when IsModuleIssue(po) && ClassActions["ModuleIssue"].ContainsKey(actionName)
			=> ModuleIssueEnabled(po).Contains(actionName),
		// Замена ролика и предмет рекламы у выпуска пакета и ролика модуля: десктоп забывает право группы.
		PresentationObject po when Merlin.Classes.CommonRollerAdvertType.SkipsGroupRight(po, actionName)
			=> po.IsActionEnabled(actionName, view) && po.Entity.IsActionEnabled(actionName, view),
		PresentationObject po => Merlin.Classes.PricelistWindows.EnabledCheckTarget(po, actionName).IsActionEnabled(actionName, view),
		FakeContainer fc => fc.IsActionEnabled(actionName, view),
		_ => false
	};

	private static bool IsModuleIssue(PresentationObject po) => po.Entity.Id == (int)Merlin.Entities.ModuleIssue;

	/// <summary>
	/// Есть ли у строки меню — без расчёта доступности пунктов, где он дорог: у выпуска модуля пункты есть всегда (хотя бы
	/// «Обновить»), а BuildMenu поднимает кампанию, акцию, прайс-лист и ролик. null — узнать через BuildMenu.
	/// </summary>
	public bool? KnownHasMenu(PresentationObject po) => IsModuleIssue(po) ? true : null;

	private static int ModuleIssueIdOf(PresentationObject issue) => Convert.ToInt32(issue.IDs[0]);

	/// <summary>
	/// Доступные действия выпуска модуля, посчитанные на время одного <see cref="BuildMenu"/>: EnabledActions поднимает
	/// кампанию, акцию, прайс-лист и ролик (170–250 мс), а меню спрашивает о каждом пункте. BuildMenu синхронный — поле живёт
	/// только внутри него; исполнение (ExecuteAsync) спрашивает ядро заново.
	/// </summary>
	private (PresentationObject Target, ISet<string> Enabled)? _menuModuleIssue;

	private ISet<string> ModuleIssueEnabled(PresentationObject issue) =>
		_menuModuleIssue is { } memo && ReferenceEquals(memo.Target, issue)
			? memo.Enabled
			: Merlin.Classes.ModuleIssueChange.EnabledActions(ModuleIssueIdOf(issue));

	/// <summary>
	/// Почему погашенное действие недоступно — там, где доменный класс умеет это
	/// объяснить. Десктоп причин не показывает; добавляются по мере вопросов.
	/// </summary>
	private static string? DisabledReason(object target, string actionName) => target switch
	{
		Merlin.Classes.PaymentCommon payment when actionName == Merlin.Classes.PaymentCommon.ActionNames.SelectActionsToPay
			=> payment.SelectActionsToPayUnavailableReason(),
		_ => null
	};

	/// <summary>
	/// Действия, которым в вебе отвечает не пункт меню, а элемент экрана. Они
	/// не «не перенесены» — их серый пункт врал бы, — поэтому прячутся совсем.
	///
	/// <c>ShowFilters</c>: в десктопе модальный диалог отбора, в вебе —
	/// постоянная панель на том же экране (FilterPanel). Объявлен он у корня
	/// ActionContainer (журналы рекламных акций) и у сущности 9 в метаданных;
	/// панель есть и там, и там.
	/// </summary>
	private static readonly string[] ReplacedByScreen = { "ShowFilters" };

	private static bool IsHidden(object target, string actionName, ViewType view) =>
		ReplacedByScreen.Contains(actionName) || target switch
		{
			PresentationObject po => po.IsActionHidden(actionName, view),
			FakeContainer fc => fc.IsActionHidden(actionName, view),
			_ => true
		};
}

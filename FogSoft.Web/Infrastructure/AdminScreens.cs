using FogSoft.WinForm;
using FogSoft.WinForm.Classes;

namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Экраны бывшего приложения <c>Protector</c> (пользователи, группы, права, системные настройки) —
/// только для администраторов, docs/tasks/web-protector.md.
///
/// Правило Protector — вход только с <c>isAdmin</c> (<c>FrmMain.CheckUser</c>), а не выдача пункта меню. Поэтому
/// пункты не заводятся в <c>iMenu</c>, а добавляются в дерево меню веба только администратору
/// (<see cref="AddToMenu"/>), и даже пункт с таким же <c>codeName</c>, заведённый в <c>iMenu</c> и выданный группе,
/// экрана не откроет (<see cref="IsAdminOnly"/> в <see cref="MenuAccess"/>). Иначе раздачу прав можно было бы выдать
/// группе тем же экраном «Доступ к пунктам меню», а десктоп показывал бы администраторам пункты, которые ничего не делают
/// (<c>MDIForm.MenuItemClick</c> на незнакомый код молчит).
///
/// Запись в сущности Protector не-администратору закрыта отдельно, на исполнении
/// (<see cref="WebActionAuthorization"/>, <see cref="EnsureAllowed"/>): в SQL проверки администратора нет ни в одной
/// процедуре, а <c>dbo.IsActionEnabled</c> у этих сущностей разрешает всё любому (<c>isGrantingAllowed = 0</c>).
/// </summary>
public static class AdminScreens
{
	/// <summary>«Администрация» — родитель пунктов (<c>iMenu.menuID</c>, одинаков в Artvis, ArtvisDev и Tumen).</summary>
	public const int AdministrationMenuId = 7;

	/// <summary>«Пользователи» — журнал пользователей (сущность 107).</summary>
	public const string Users = "miProtectorUsers";

	/// <summary>«Группы пользователей» — дерево групп (сценарий связей «Group»: группа → участники / права группы).</summary>
	public const string Groups = "miProtectorGroups";

	/// <summary>«Установить пользовательский коэффициент» — один коэффициент на период нескольким пользователям.</summary>
	public const string UsersDiscount = "miProtectorUsersDiscount";

	/// <summary>«Сменить пароль пользователя 'admin'» — пароль главного администратора (userID = 0, в журнале его нет).</summary>
	public const string AdminPassword = "miProtectorAdminPassword";

	/// <summary>«Пересчитать остатки в окнах» — <c>job_DeleteEmptyActions</c>.</summary>
	public const string RecalculateWindows = "miProtectorRecalculateWindows";

	/// <summary>«Системные настройки» — карточка сущности 214.</summary>
	public const string SysParams = "miProtectorSysParams";

	/// <summary>
	/// Пункты в порядке показа: код и подпись (переводится при показе); код <c>null</c> — разделитель. Порядок и
	/// подписи — меню Protector («Пользователи», затем «Администрирование»), кроме «Настройки...» — там это
	/// единственные настройки приложения, а в «Администрации» веба рядом другие пункты.
	/// </summary>
	private static readonly (string? Code, string Caption)[] Items =
	{
		(Users, "Пользователи"), // i18n-ok: переводится в AddToMenu
		(Groups, "Группы пользователей"), // i18n-ok: переводится в AddToMenu
		(UsersDiscount, "Установить пользовательский коэффициент"), // i18n-ok: переводится в AddToMenu
		(AdminPassword, "Сменить пароль пользователя 'admin'"), // i18n-ok: переводится в AddToMenu
		(null, "-"),
		(RecalculateWindows, "Пересчитать остатки в окнах"), // i18n-ok: переводится в AddToMenu
		(SysParams, "Системные настройки"), // i18n-ok: переводится в AddToMenu
	};

	/// <summary>
	/// Пункты, которые не открывают экран, а выполняются на месте (окно поверх текущего экрана) —
	/// <see cref="AdminCommands"/>.
	/// </summary>
	public static bool IsCommand(string? codeName) =>
		codeName != null && (string.Equals(codeName, UsersDiscount, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(codeName, AdminPassword, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(codeName, RecalculateWindows, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(codeName, SysParams, StringComparison.OrdinalIgnoreCase));

	/// <summary>
	/// Сущности Protector (<c>Protector/Domain/Entities.cs</c>), действия над которыми разрешены только администратору:
	/// пользователь и член группы, группа, пункты меню и их выдача, права групп и личные, станции пользователя,
	/// системные настройки, группы пользователя, коэффициенты.
	/// </summary>
	private static readonly HashSet<int> ProtectorEntities = new()
	{
		107, 108, 109, 110, 111, 112, 172, 197, 210, 213, 214, 220, 223, 224, 1265,
	};

	public static bool IsAdmin => SecurityManager.LoggedUser?.IsAdmin == true;

	public static bool IsAdminOnly(string? codeName) =>
		codeName != null && Items.Any(i => i.Code != null && string.Equals(i.Code, codeName, StringComparison.OrdinalIgnoreCase));

	/// <summary>
	/// Добавляет пункты в «Администрацию» администратору; остальным — ничего. Пункты — после разделителя, в конце
	/// группы. Если «Администрации» в меню нет, пункты не появляются: администратор видит всё меню
	/// (<c>UserMenuItems</c>, <c>dbo.f_IsAdmin</c>), значит, в такой базе меню устроено иначе, и место надо выбирать заново.
	/// </summary>
	public static void AddToMenu(List<MenuNode> roots)
	{
		if (!IsAdmin)
			return;

		MenuNode? administration = roots.FirstOrDefault(n => n.MenuId == AdministrationMenuId);
		if (administration == null)
			return;

		// Отрицательные id — не из iMenu, совпасть с настоящими не могут.
		int id = -1;
		administration.Children.Add(new MenuNode { MenuId = id--, Name = "-", CodeName = null, Enabled = true, ImgResourcePath = null });
		foreach (var (code, caption) in Items)
			administration.Children.Add(new MenuNode
			{
				MenuId = id--, Name = code == null ? caption : Tr.T(caption), CodeName = code, Enabled = true, ImgResourcePath = null,
			});
	}

	/// <summary>
	/// Отказ не-администратору в любом действии над сущностью Protector, чтение тоже: веб читает их только на экранах
	/// администратора. Выбор менеджера в основном приложении берёт пользователей другой сущности
	/// (<c>Merlin.Entities.User</c> = 199); на 107 не ссылается ни паспорт, ни фильтр, ни сценарий связей (запрос к
	/// ArtvisDev 11.12.2026), а <c>SecurityManager.GetUsers</c> вызывают только десктоп и Protector.
	/// </summary>
	public static void EnsureAllowed(int entityId, string actionName)
	{
		if (!ProtectorEntities.Contains(entityId) || IsAdmin)
			return;

		ErrorManager.Log.Warn(string.Format(
			"Отказано: действие над сущностью Protector не администратором. Пользователь: {0} (id {1}); сущность: {2}; действие: {3}.", // i18n-ok: лог
			SecurityManager.LoggedUser?.LoginName, SecurityManager.LoggedUser?.Id, entityId, actionName));

		throw new ActionNotAllowedException(Tr.T("Недостаточно прав: пользователи, группы и права доступны только администратору."));
	}
}

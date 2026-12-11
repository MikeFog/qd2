using System.Data;
using FogSoft.Web.Components;
using FogSoft.WinForm.Classes;
using Microsoft.AspNetCore.Components;
using ProtectorGroup = Protector.Domain.Group;
using ProtectorUser = Protector.Domain.User;

namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Пункты строки журнала «Пользователи» (сущность 107, Protector): права, пункты меню, группы и коэффициенты
/// пользователя — ветки десктопного User.DoAction (User.WinForms.cs), docs/tasks/web-protector.md, этап П.2.
/// Пункты группы на экране «Группы пользователей» — ветки Group.DoAction (Group.WinForms.cs), этап П.3.
///
/// Доступ — только администратору: каждое обращение к сущностям Protector проверяет сервер
/// (<see cref="AdminScreens.EnsureAllowed"/>), здесь отдельной проверки нет.
/// </summary>
public sealed partial class ObjectActions
{
	/// <summary>
	/// «Редактировать права для пользователя»: все раздаваемые действия, отмечено итоговое «разрешено».
	/// Записываются только изменения; процедура сама решает, личное это разрешение или запрет поверх групп.
	/// </summary>
	private async Task<ActionEffect> EditUserRights(ProtectorUser user)
	{
		var selection = new RightsSelection(await _busy.RunAsync(user.LoadAdditionalRights));
		bool admin = IsAdminUser(user);
		RenderFragment body = builder =>
		{
			AdminNote(builder, admin, Tr.T("Администратору доступны все права, изменить их нельзя."));
			builder.OpenComponent<RightsSelector>(10);
			builder.AddComponentParameter(11, nameof(RightsSelector.Selection), selection);
			builder.AddComponentParameter(12, nameof(RightsSelector.Disabled), admin);
			builder.CloseComponent();
		};

		string title = Tr.Format("Права для пользователя: {0}", user.Name);
		if (!await ShowUserSettings(title, body, admin))
			return ActionEffect.None;

		IReadOnlyList<object> added = selection.AddedIDs, deleted = selection.DeletedIDs;
		if (added.Count + deleted.Count > 0)
			await _busy.RunAsync(() => user.SaveAdditionalRights(added, deleted));
		return ActionEffect.None;
	}

	/// <summary>
	/// «Редактировать пункты меню для пользователя»: дерево меню, отмечены пункты, доступные пользователю.
	/// Отметки — как у десктопного TreeViewSelector (<see cref="TreeSelection.Preselected"/>): отметка пункта
	/// отмечает и всех предков, снятие снимает вложенные.
	/// </summary>
	private async Task<ActionEffect> EditUserMenus(ProtectorUser user)
	{
		TreeSelection selection = await _busy.RunAsync(() => LoadUserMenuSelection(user));
		bool admin = IsAdminUser(user);
		RenderFragment body = builder =>
		{
			AdminNote(builder, admin, Tr.T("Администратору доступны все пункты меню, изменить их нельзя."));
			builder.OpenElement(10, "div");
			builder.AddAttribute(11, "class", "text-muted small mb-2");
			builder.OpenElement(12, "i");
			builder.AddAttribute(13, "class", "bi bi-person-check");
			builder.AddAttribute(14, "aria-hidden", "true");
			builder.CloseElement();
			builder.AddContent(15, " " + Tr.T("— личная настройка пользователя (разрешение или запрет); без значка — пункты от групп."));
			builder.CloseElement();
			builder.OpenComponent<TreeSelector>(20);
			builder.AddComponentParameter(21, nameof(TreeSelector.Selection), selection);
			builder.AddComponentParameter(22, nameof(TreeSelector.Disabled), admin);
			builder.CloseComponent();
		};

		string title = Tr.Format("Пункты меню пользователя: {0}", user.Name);
		if (!await ShowUserSettings(title, body, admin))
			return ActionEffect.None;

		IReadOnlyList<object> added = selection.AddedIDs.ToList(), deleted = selection.DeletedIDs.ToList();
		if (added.Count + deleted.Count > 0)
			await _busy.RunAsync(() => user.SaveAdditionalMenus(added, deleted));
		return ActionEffect.None;
	}

	/// <summary>
	/// Дерево всех раздаваемых пунктов меню с отметками пользователя. Названия — на языке пользователя;
	/// у пунктов с личной записью (картинка tick.png десктопа) — значок.
	/// </summary>
	private static TreeSelection LoadUserMenuSelection(ProtectorUser user)
	{
		DataTable menus = user.LoadAdditionalMenus(WebLanguage.Russian);
		DataTable tree = LoadMenuTree();

		var personal = new HashSet<string>(menus.Rows.Cast<DataRow>()
			.Where(r => string.Equals(r["img"] as string, PersonalMenuImage, StringComparison.OrdinalIgnoreCase))
			.Select(r => r[ProtectorUser.ParamNames.MenuID].ToString() ?? ""));
		List<object> selected = menus.Rows.Cast<DataRow>()
			.Where(r => ParseHelper.GetBooleanFromObject(r[ProtectorUser.SelectedColumn], false))
			.Select(r => r[ProtectorUser.ParamNames.MenuID])
			.ToList();

		foreach (DataRow row in tree.Rows)
			if (personal.Contains(row[ProtectorUser.ParamNames.MenuID].ToString() ?? ""))
				row["image"] = PersonalMenuImage;

		return TreeSelection.Preselected(tree, MenuTree, selected);
	}

	/// <summary>Картинка десктопа у пункта меню с личной записью пользователя (UserAdditionalMenus.img).</summary>
	private const string PersonalMenuImage = "tick.png";

	/// <summary>«Группы пользователя»: журнал 223, в строке — «Удалить из группы».</summary>
	private async Task<ActionEffect> ShowUserGroups(ProtectorUser user)
	{
		Entity entity = EntityManager.GetEntity((int)Protector.Domain.Entities.UserGroup);
		string caption = Tr.Format("Группы пользователя: {0}", user.Name);
		await _dialogs.ShowAsync(caption, builder =>
		{
			builder.OpenComponent<LiveObjectList>(0);
			builder.AddComponentParameter(1, nameof(LiveObjectList.Entity), entity);
			builder.AddComponentParameter(2, nameof(LiveObjectList.Load), (Func<DataTable>)user.LoadGroups);
			builder.AddComponentParameter(3, nameof(LiveObjectList.Title), caption);
			builder.CloseComponent();
		}, okText: Tr.T("Закрыть"), wide: true, showCancel: false);
		return ActionEffect.None;
	}

	/// <summary>«Редактировать коэффициенты»: журнал 224 с «Создать» над списком; изменить и удалить — в строке.</summary>
	private async Task<ActionEffect> EditUserDiscounts(ProtectorUser user)
	{
		Entity entity = EntityManager.GetEntity((int)Protector.Domain.Entities.UserDiscount);
		string caption = Tr.Format("Коэффициенты пользователя: {0}", user.Name);
		Func<Task<bool>> add = () => _passports.ShowAsync(user.CreateDiscount(), isNew: true);
		await _dialogs.ShowAsync(caption, builder =>
		{
			builder.OpenComponent<LiveObjectList>(0);
			builder.AddComponentParameter(1, nameof(LiveObjectList.Entity), entity);
			builder.AddComponentParameter(2, nameof(LiveObjectList.Load), (Func<DataTable>)user.LoadDiscounts);
			builder.AddComponentParameter(3, nameof(LiveObjectList.Title), caption);
			builder.AddComponentParameter(4, nameof(LiveObjectList.Add), add);
			builder.AddComponentParameter(5, nameof(LiveObjectList.AddText), Tr.T("Создать"));
			builder.CloseComponent();
		}, okText: Tr.T("Закрыть"), wide: true, showCancel: false);
		return ActionEffect.None;
	}

	// ---------- Группа (П.3) ----------

	/// <summary>
	/// «Создать пользователя и добавить в группу»: карточка нового пользователя; UserIUD при создании включает его в
	/// группу (groupID группы). Десктоп: Group.AssignNewUser.
	/// </summary>
	private async Task<ActionEffect> AddNewGroupUser(ProtectorGroup group)
	{
		PresentationObject user = await _busy.RunAsync(group.CreateNewUser);
		if (!await _passports.ShowAsync(user, isNew: true))
			return ActionEffect.None;

		await _busy.RunAsync(() => group.CompleteNewUser(user));
		return ActionEffect.ChildAdded;
	}

	/// <summary>
	/// «Добавить в группу существующего пользователя»: выбор одного пользователя. В выборе только те, кого в группе ещё нет:
	/// десктоп (Group.AssignExistingUser) показывает всех, и повторное добавление падает на ключе GroupMember.
	/// </summary>
	private async Task<ActionEffect> AddExistingGroupUser(ProtectorGroup group)
	{
		Entity users = EntityManager.GetEntity((int)Protector.Domain.Entities.User);
		DataTable candidates = await _busy.RunAsync(() =>
		{
			var members = new HashSet<string>(group.GetUsers().Rows.Cast<DataRow>()
				.Select(r => r[ProtectorUser.ParamNames.UserID].ToString() ?? ""));
			// Кэш сущности (ObjectsIterator.GetContent) при том же отборе отдаёт ту же таблицу: читаем заново и
			// фильтруем копию, иначе удалённые строки пропали бы из кэша до конца сеанса.
			users.ClearCache();
			DataTable all = users.GetContent().Copy();
			foreach (DataRow row in all.Rows.Cast<DataRow>().ToList())
				if (members.Contains(row[ProtectorUser.ParamNames.UserID].ToString() ?? ""))
					all.Rows.Remove(row);
			return all;
		});

		DataRow? picked = (await PickAsync(Tr.Format("Добавить в группу: {0}", group.Name), users, candidates, Tr.T("Добавить")))?[0];
		if (picked == null)
			return ActionEffect.None;

		await _busy.RunAsync(() => group.AddExistingUser(picked[ProtectorUser.ParamNames.UserID]));
		return ActionEffect.ChildAdded;
	}

	/// <summary>
	/// «Редактировать доступ к пунктам меню»: дерево меню, отмечены пункты группы. Отметки — как в окне пользователя
	/// (<see cref="TreeSelection.Preselected"/>); записываются только изменения процедурой GroupMenuID.
	/// </summary>
	private async Task<ActionEffect> EditGroupMenus(ProtectorGroup group)
	{
		TreeSelection selection = await _busy.RunAsync(() =>
		{
			List<object> selected = group.LoadMenus().Rows.Cast<DataRow>()
				.Select(r => r[ProtectorGroup.ParamNames.MenuID])
				.ToList();
			return TreeSelection.Preselected(LoadMenuTree(), MenuTree, selected);
		});
		RenderFragment body = builder =>
		{
			builder.OpenComponent<TreeSelector>(0);
			builder.AddComponentParameter(1, nameof(TreeSelector.Selection), selection);
			builder.CloseComponent();
		};

		if (!await ShowUserSettings(Tr.Format("Пункты меню группы: {0}", group.Name), body, admin: false))
			return ActionEffect.None;

		IReadOnlyList<object> added = selection.AddedIDs.ToList(), deleted = selection.DeletedIDs.ToList();
		if (added.Count + deleted.Count > 0)
			await _busy.RunAsync(() => group.SaveMenus(added, deleted));
		return ActionEffect.None;
	}

	/// <summary>
	/// «Редактировать права для группы»: все раздаваемые действия, отмечены выданные группе; записываются только изменения
	/// процедурой GroupRightID. Список справа (права группы) после записи перечитывается.
	/// </summary>
	private async Task<ActionEffect> EditGroupRights(ProtectorGroup group)
	{
		var selection = new RightsSelection(await _busy.RunAsync(group.LoadRights));
		RenderFragment body = builder =>
		{
			builder.OpenComponent<RightsSelector>(0);
			builder.AddComponentParameter(1, nameof(RightsSelector.Selection), selection);
			builder.CloseComponent();
		};

		if (!await ShowUserSettings(Tr.Format("Права для группы: {0}", group.Name), body, admin: false))
			return ActionEffect.None;

		IReadOnlyList<object> added = selection.AddedIDs, deleted = selection.DeletedIDs;
		if (added.Count + deleted.Count == 0)
			return ActionEffect.None;

		await _busy.RunAsync(() => group.SaveRights(added, deleted));
		return ActionEffect.Changed;
	}

	/// <summary>«Показать пользователей» / «Показать права группы»: что показывает список справа (Group.ShowMembers / ShowRights).</summary>
	private static ActionEffect ShowGroupList(ProtectorGroup group, bool rights)
	{
		if (rights)
			group.ShowRights();
		else
			group.ShowMembers();
		return ActionEffect.Changed;
	}

	/// <summary>«Удалить из группы»: вопрос десктопа (GroupMember.Detach), затем DetachItem процедуры GroupMemberID.</summary>
	private async Task<ActionEffect> DetachGroupMember(Protector.Domain.GroupMember member)
	{
		if (await _dialogs.ShowAsync(
				Tr.T("Удалить из группы"),
				builder => builder.AddContent(0, Tr.Format("Удалить пользователя '{0}' из состава группы?", member.Name)),
				okText: Tr.T("Удалить из группы")) != DialogOutcome.Ok)
			return ActionEffect.None;

		await _busy.RunAsync(() => member.Detach(silenceFlag: true));
		return ActionEffect.Deleted;
	}

	/// <summary>Дерево всех раздаваемых пунктов меню, названия на языке пользователя (общее для пользователя и группы).</summary>
	private static DataTable LoadMenuTree()
	{
		DataTable tree = ProtectorUser.LoadMenuTree();
		tree.Columns.Add("image", typeof(string));
		foreach (DataRow row in tree.Rows)
			row["name"] = Tr.T(row["name"].ToString() ?? "");
		return tree;
	}

	private static readonly PassportTree MenuTree = new("", ProtectorUser.ParamNames.MenuID, "parentID", "name");

	/// <summary>
	/// Окно настройки пользователя. У администратора — только просмотр с кнопкой «Закрыть»: процедуры записи
	/// отказывают ему (CannotChangeRightsForAdmin / CannotChangeMenusForAdmin). true — нажали «Сохранить».
	/// </summary>
	private async Task<bool> ShowUserSettings(string title, RenderFragment body, bool admin)
	{
		if (admin)
		{
			await _dialogs.ShowAsync(title, body, okText: Tr.T("Закрыть"), wide: true, showCancel: false);
			return false;
		}
		return await _dialogs.ShowAsync(title, body, wide: true) == DialogOutcome.Ok;
	}

	private static void AdminNote(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder, bool admin, string text)
	{
		if (!admin)
			return;
		builder.OpenElement(0, "div");
		builder.AddAttribute(1, "class", "alert alert-info");
		builder.AddContent(2, text);
		builder.CloseElement();
	}

	/// <summary>Пользователь — администратор (User.isAdmin, то же, что f_IsAdmin процедур записи).</summary>
	private static bool IsAdminUser(ProtectorUser user) =>
		ParseHelper.GetBooleanFromObject(user["isAdmin"], false);
}

using System.Data;
using FogSoft.WinForm.Classes;

namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Состояние окна «Права для пользователя»: действия сущностей с галочками. Веб-аналог десктопной
/// SelectionForm над сущностью 210 (UserAdditionalRights) с её AddedItems / DeletedItems.
///
/// Галочка — итоговое «разрешено» (от групп с учётом личных записей), как колонка
/// <c>isObjectSelected</c> процедуры. Наружу — только изменения: что отметили и чего не было,
/// что сняли и что было. Что из этого станет личным разрешением или запретом, решает процедура
/// записи (UserAdditionalRightID).
///
/// Лежит отдельно от компонента: диалог может перерисовать тело заново, отметки не должны теряться.
/// </summary>
public sealed class RightsSelection
{
	public RightsSelection(DataTable rights)
	{
		// Личные записи есть только у прав пользователя (UserAdditionalRights); у прав группы (GroupRights) колонки нет.
		HasPersonal = rights.Columns.Contains(PersonalColumn);
		Items = rights.Rows.Cast<DataRow>()
			.Select(row => new RightsItem(
				row[Protector.Domain.User.EntityActionIdColumn],
				Tr.T(row["entityName"].ToString() ?? ""),
				TranslateAlias(row["alias"].ToString() ?? ""),
				ParseHelper.GetBooleanFromObject(row[Protector.Domain.User.SelectedColumn], false),
				HasPersonal && ParseHelper.GetBooleanFromObject(row[PersonalColumn], false)))
			.ToList();
	}

	private const string PersonalColumn = "isUserRight";

	/// <summary>Есть ли у строк признак личной записи (окно прав пользователя) — тогда показывается пояснение значка.</summary>
	public bool HasPersonal { get; }

	/// <summary>Все действия в порядке процедуры: по сущности, затем по названию действия.</summary>
	public IReadOnlyList<RightsItem> Items { get; }

	/// <summary>Строка поиска: подстрока без учёта регистра в названии сущности или действия.</summary>
	public string Search { get; set; } = "";

	/// <summary>Видимые по поиску действия, по сущностям.</summary>
	public IEnumerable<IGrouping<string, RightsItem>> Visible =>
		Items.Where(Matches).GroupBy(i => i.Entity);

	public int CheckedCount => Items.Count(i => i.Checked);

	public IReadOnlyList<object> AddedIDs => Items.Where(i => i.Checked && !i.Initial).Select(i => i.Id).ToList();

	public IReadOnlyList<object> DeletedIDs => Items.Where(i => !i.Checked && i.Initial).Select(i => i.Id).ToList();

	private bool Matches(RightsItem item) =>
		Search.Length == 0
		|| item.Entity.Contains(Search, StringComparison.CurrentCultureIgnoreCase)
		|| item.Action.Contains(Search, StringComparison.CurrentCultureIgnoreCase);

	/// <summary>
	/// Название вложенного действия процедура склеивает с родителем через «\» («Отчёты\Медиаплан»);
	/// переводится каждая часть отдельно.
	/// </summary>
	private static string TranslateAlias(string alias) =>
		string.Join("\\", alias.Split('\\').Select(Tr.T));
}

/// <summary>Действие сущности в окне прав.</summary>
public sealed class RightsItem
{
	public RightsItem(object id, string entity, string action, bool initial, bool personal)
	{
		Id = id;
		Entity = entity;
		Action = action;
		Initial = initial;
		Checked = initial;
		Personal = personal;
	}

	/// <summary>entityActionID.</summary>
	public object Id { get; }
	public string Entity { get; }
	public string Action { get; }

	/// <summary>Разрешено при открытии.</summary>
	public bool Initial { get; }

	/// <summary>Галочка на экране.</summary>
	public bool Checked { get; set; }

	/// <summary>Есть личная запись пользователя (разрешение или запрет), а не только права от групп.</summary>
	public bool Personal { get; }
}

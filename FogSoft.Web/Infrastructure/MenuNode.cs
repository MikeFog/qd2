namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Один узел дерева меню, построенного из плоских строк `UserMenuItems`.
/// Права уже посчитаны на стороне процедуры (столбец `enabled`) — здесь их
/// пересчитывать не нужно и не следует: это не то же самое, что права на
/// действие внутри экрана (см. docs/tasks/web-migration.md, раздел 7, п.1,
/// этап 1 — отдельная, ещё не сделанная задача).
/// </summary>
public sealed class MenuNode
{
	public required int MenuId { get; init; }
	public required string Name { get; init; }
	public required string? CodeName { get; init; }
	public required bool Enabled { get; init; }
	public required string? ImgResourcePath { get; init; }
	public List<MenuNode> Children { get; } = new();

	/// <summary>Пункт-разделитель ("-" в имени) — десктоп рисует его отдельной чертой.</summary>
	public bool IsSeparator => Name == "-";

	/// <summary>
	/// Есть ли в ветке хоть один доступный пункт: раздел и подпапку без доступных пунктов меню не показывает
	/// (решение Миши 15.12.2026). Считается по пунктам, а не по <see cref="Enabled"/> самого раздела: пункт бывает
	/// выдан и под закрытым разделом, и в вебе он открывается.
	/// </summary>
	public bool HasAvailableItems =>
		Children.Count > 0 ? Children.Any(c => c.HasAvailableItems) : Enabled && !IsSeparator;
}

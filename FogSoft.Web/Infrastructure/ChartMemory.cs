namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Диаграммы статистики на время сеанса: какой цвет у какого ряда и скрыта ли диаграмма.
///
/// Цвет принадлежит названию, а не месту по сумме: иначе Переславль был бы зелёным в кольце за сентябрь и жёлтым в
/// столбцах за год, где его обошла Кострома. Scoped, как <see cref="FilterMemory"/>; при смене пользователя не
/// чистится — здесь только номера цветов и личного отбора нет.
/// </summary>
public sealed class ChartMemory
{
	private readonly Dictionary<(string Dimension, string Name), int> _slots = new();

	/// <summary>Пользователь скрыл диаграмму кнопкой на экране.</summary>
	public bool Hidden { get; set; }

	/// <summary>
	/// Номера цветов рядов, с 1, без повторов. Ряд, уже показанный в этом сеансе, сохраняет свой номер; если его занял
	/// другой показанный сейчас ряд — получает свободный.
	/// </summary>
	/// <param name="names">Ряды по убыванию суммы: при первом показе крупный получает первый цвет.</param>
	public IReadOnlyDictionary<string, int> Slots(string dimension, IReadOnlyList<string> names)
	{
		var result = new Dictionary<string, int>();
		foreach (string name in names)
			if (_slots.TryGetValue((dimension, name), out int slot) && !result.ContainsValue(slot))
				result[name] = slot;

		foreach (string name in names.Where(n => !result.ContainsKey(n)))
		{
			int slot = 1;
			while (result.ContainsValue(slot))
				slot++;
			result[name] = slot;
			_slots[(dimension, name)] = slot;
		}
		return result;
	}
}

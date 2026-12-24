using System.Data;
using FogSoft.WinForm.Classes;

namespace FogSoft.Web.Infrastructure;

/// <summary>Какую диаграмму журнал показывает над таблицей (<see cref="JournalRoute.Chart"/>).</summary>
public enum StatChartKind
{
	None,

	/// <summary>Кольцо долей: «Объем реализации (Сводный)», одна разбивка; длинный список — крупнейшие и «Остальные».</summary>
	Ring,

	/// <summary>Столбцы по месяцам: «За период (с разбивкой по месяцам)», без разбивки или с одной.</summary>
	Months,
}

/// <param name="Slot">Номер цвета, с 1 (<see cref="ChartMemory"/>); 0 — «Остальные».</param>
public sealed record StatSeries(string Name, int Slot, decimal Total);

/// <param name="Partial">Месяц ещё не закончился или вошёл в период отбора не целиком: сравнивать его с соседними нельзя.</param>
/// <param name="Values">Суммы по рядам, в порядке <see cref="StatChart.Series"/>.</param>
public sealed record StatMonth(DateTime Month, bool Partial, decimal[] Values)
{
	public decimal Total => Values.Sum();
}

/// <summary>
/// Диаграмма над таблицей статистики (решение Миши 24.12.2026, docs/tasks/web-migration.md). Строится из тех же строк,
/// что показывает таблица, — второго запроса нет, поэтому отбор отчёта действует и на неё.
///
/// Показывается, только когда читаема: иначе <see cref="Build"/> возвращает null, и журнал остаётся обычной таблицей.
/// </summary>
public sealed record StatChart(StatChartKind Kind, IReadOnlyList<StatSeries> Series, IReadOnlyList<StatMonth> Months)
{
	/// <summary>Столько цветов в палитре, больше глаз и не различает: остаток сворачивается в «Остальные».</summary>
	public const int MaxSeries = 6;

	public decimal Total => Series.Sum(s => s.Total);

	/// <summary>
	/// Колонки разбивок обеих процедур (stat_VolumeOfRealization3, stat_VolumeOfRealizationByMonth3) → смысл разбивки.
	/// Имена у процедур местами разные, а цвет ряда должен быть один в обоих отчётах. Кроме менеджеров: «Сводный» пишет
	/// «Имя Фамилия», «По месяцам» — «Фамилия Имя», для <see cref="ChartMemory"/> это разные ряды.
	/// </summary>
	private static readonly (string Column, string Dimension)[] Dimensions =
	{
		("payment_type", "paymentType"),
		("campaign_type", "campaignType"),
		("massmedia", "massmedia"), ("mmName", "massmedia"),
		("massmedia_group", "massmediaGroup"),
		("firm", "firm"), ("firmName", "firm"),
		("head_company", "headCompany"),
		("manager", "manager"),
		("agency", "agency"), ("agencyName", "agency"),
		("adverttype", "advertType"),
		("topAdverttype", "advertTypeTop"),
	};

	/// <param name="filter">Отбор, по которому прочитаны <paramref name="data"/>.</param>
	public static StatChart? Build(StatChartKind kind, DataTable? data, IReadOnlyDictionary<string, object> filter,
		DateTime today, ChartMemory memory)
	{
		if (kind == StatChartKind.None || data == null || data.Rows.Count == 0)
			return null;

		var dimensions = Dimensions.Where(d => data.Columns.Contains(d.Column)).ToList();
		if (dimensions.Count > 1)
			return null;

		(string? column, string dimension) = dimensions.Count == 1 ? dimensions[0] : (null, "");
		return kind == StatChartKind.Ring
			? BuildRing(data, column, dimension, memory)
			: BuildMonths(data, column, dimension, filter, today, memory);
	}

	private static StatChart? BuildRing(DataTable data, string? column, string dimension, ChartMemory memory)
	{
		const string valueColumn = "sum1";
		if (column == null || !data.Columns.Contains(valueColumn))
			return null;

		var parts = data.Rows.Cast<DataRow>()
			.GroupBy(row => NameOf(row, column))
			.Select(g => (Name: g.Key, Total: g.Sum(row => ValueOf(row, valueColumn))))
			.OrderByDescending(p => p.Total)
			.ToList();
		if (parts.Count < 2 || parts.Any(p => p.Total <= 0))
			return null;

		var shown = parts.Take(MaxSeries).ToList();
		IReadOnlyDictionary<string, int> slots = memory.Slots(dimension, shown.Select(p => p.Name).ToList());
		// По убыванию суммы, а не по номеру цвета: «первые шесть» должны и читаться как первые шесть.
		List<StatSeries> series = shown.Select(p => new StatSeries(p.Name, slots[p.Name], p.Total)).ToList();
		if (parts.Count > shown.Count)
			series.Add(new StatSeries(Tr.T("Остальные"), 0, parts.Skip(shown.Count).Sum(p => p.Total)));
		return new StatChart(StatChartKind.Ring, series, Array.Empty<StatMonth>());
	}

	private static StatChart? BuildMonths(DataTable data, string? column, string dimension,
		IReadOnlyDictionary<string, object> filter, DateTime today, ChartMemory memory)
	{
		// Год и номер месяца процедура отдаёт с Deploy/126; колонка period — готовая подпись, даты в ней нет.
		const string valueColumn = "price", yearColumn = "periodYear", monthColumn = "periodMonth";
		if (!data.Columns.Contains(valueColumn) || !data.Columns.Contains(yearColumn) || !data.Columns.Contains(monthColumn))
			return null;

		var cells = data.Rows.Cast<DataRow>()
			.Select(row => (
				Month: new DateTime(Convert.ToInt32(row[yearColumn]), Convert.ToInt32(row[monthColumn]), 1),
				Name: column == null ? "" : NameOf(row, column),
				Value: ValueOf(row, valueColumn)))
			.ToList();

		DateTime first = cells.Min(c => c.Month), last = cells.Max(c => c.Month);
		if (first == last || cells.Any(c => c.Value < 0))
			return null;

		var totals = cells.GroupBy(c => c.Name)
			.Select(g => (Name: g.Key, Total: g.Sum(c => c.Value)))
			.OrderByDescending(t => t.Total)
			.ToList();
		var shown = totals.Take(totals.Count > MaxSeries ? MaxSeries - 1 : MaxSeries).ToList();
		IReadOnlyDictionary<string, int> slots = memory.Slots(dimension, shown.Select(t => t.Name).ToList());

		List<StatSeries> series = shown.Select(t => new StatSeries(t.Name, slots[t.Name], t.Total)).OrderBy(s => s.Slot).ToList();
		var index = series.Select((s, i) => (s.Name, i)).ToDictionary(x => x.Name, x => x.i);
		if (totals.Count > shown.Count)
			series.Add(new StatSeries(Tr.T("Остальные"), 0, totals.Skip(shown.Count).Sum(t => t.Total)));

		DateTime? start = DateOf(filter, "StartDay"), finish = DateOf(filter, "FinishDay");
		var months = new List<StatMonth>();
		// Месяц без продаж процедура не возвращает, а в столбцах он должен остаться пустым местом.
		for (DateTime month = first; month <= last; month = month.AddMonths(1))
		{
			DateTime next = month.AddMonths(1);
			bool partial = next > today.Date || start > month || finish < next.AddDays(-1);
			months.Add(new StatMonth(month, partial, new decimal[series.Count]));
		}

		foreach (var cell in cells)
		{
			int position = (cell.Month.Year - first.Year) * 12 + cell.Month.Month - first.Month;
			months[position].Values[index.TryGetValue(cell.Name, out int i) ? i : series.Count - 1] += cell.Value;
		}

		return new StatChart(StatChartKind.Months, series, months);
	}

	private static string NameOf(DataRow row, string column) =>
		row[column] is string name && name.Trim().Length > 0 ? name.Trim() : Tr.T("Не указано");

	private static decimal ValueOf(DataRow row, string column) =>
		row[column] == DBNull.Value ? 0 : Convert.ToDecimal(row[column]);

	// Дата отбора хранится строкой DateTime.ToString() — и умолчание из метаданных, и выбор в FilterPanel.
	private static DateTime? DateOf(IReadOnlyDictionary<string, object> filter, string field) =>
		filter.TryGetValue(field, out object? value) && DateTime.TryParse(value?.ToString(), out DateTime date) ? date.Date : null;
}

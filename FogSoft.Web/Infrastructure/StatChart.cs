using System.Data;
using FogSoft.WinForm.Classes;

namespace FogSoft.Web.Infrastructure;

/// <summary>Какую диаграмму журнал показывает над таблицей (<see cref="JournalRoute.Chart"/>).</summary>
public enum StatChartKind
{
	None,

	/// <summary>
	/// Кольцо долей: «Сводный» и «Объем продаж в секундах» — по одной разбивке, выручка от модулей и пакетных модулей —
	/// по модулям. Длинный список — крупнейшие и «Остальные».
	/// </summary>
	Ring,

	/// <summary>Столбцы по месяцам: «За период (с разбивкой по месяцам)», без разбивки или с одной.</summary>
	Months,

	/// <summary>Тепловая карта «% заполнения»: станции по дням или окна одной станции по дням.</summary>
	Heat,
}

/// <param name="Slot">Номер цвета, с 1 (<see cref="ChartMemory"/>); 0 — «Остальные».</param>
public sealed record StatSeries(string Name, int Slot, decimal Total);

/// <param name="Partial">Месяц ещё не закончился или вошёл в период отбора не целиком: сравнивать его с соседними нельзя.</param>
/// <param name="Values">Суммы по рядам, в порядке <see cref="StatChart.Series"/>.</param>
public sealed record StatMonth(DateTime Month, bool Partial, decimal[] Values)
{
	public decimal Total => Values.Sum();
}

/// <param name="Time">Продолжительность рекламы, как в таблице.</param>
public sealed record StatHeatCell(decimal Fill, string Time);

/// <param name="Group">Группа станций; пусто, если строки — окна.</param>
/// <param name="Cells">По дням <see cref="StatHeat.Days"/>; null — в отчёте нет строки.</param>
public sealed record StatHeatRow(string Group, string Name, StatHeatCell?[] Cells);

/// <param name="Station">Чьи окна показаны; пусто, если строки — станции.</param>
/// <param name="Top">С какого процента цвет самый тёмный.</param>
public sealed record StatHeat(string Station, IReadOnlyList<DateTime> Days, IReadOnlyList<StatHeatRow> Rows, int Top);

/// <summary>
/// Диаграмма над таблицей статистики (решение Миши 24.12.2026, docs/tasks/web-migration.md). Строится из тех же строк,
/// что показывает таблица, — второго запроса нет, поэтому отбор отчёта действует и на неё.
///
/// Строится, только когда читаема. Иначе <see cref="Build"/> возвращает null и причину: журнал пишет её на месте
/// диаграммы, чтобы её пропажа при смене отбора не выглядела ошибкой.
/// </summary>
public sealed record StatChart(StatChartKind Kind, IReadOnlyList<StatSeries> Series, IReadOnlyList<StatMonth> Months)
{
	/// <summary>Столько цветов в палитре, больше глаз и не различает: остаток сворачивается в «Остальные».</summary>
	public const int MaxSeries = 6;

	/// <summary>Тепловая карта: два полных месяца, дальше клетки не помещаются и по ширине, и по числу.</summary>
	private const int MaxHeatDays = 62;

	/// <summary>Суммы — секунды, а не деньги.</summary>
	public bool IsTime { get; init; }

	/// <summary>Только у <see cref="StatChartKind.Heat"/>.</summary>
	public StatHeat? Heat { get; init; }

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
	/// <param name="whyNot">Почему диаграммы нет, для пользователя; null — она есть, её тут не бывает или таблица пуста.</param>
	public static StatChart? Build(StatChartKind kind, DataTable? data, IReadOnlyDictionary<string, object> filter,
		DateTime today, ChartMemory memory, out string? whyNot)
	{
		whyNot = null;
		if (kind == StatChartKind.None || data == null || data.Rows.Count == 0)
			return null;

		if (kind == StatChartKind.Heat)
			return BuildHeat(data, out whyNot);

		var dimensions = Dimensions.Where(d => data.Columns.Contains(d.Column)).ToList();
		// Отчёты по модулям всегда разбиты по модулю, остальные их разбивки только дробят его строки — кольцо по модулям.
		if (data.Columns.Contains("mname"))
			dimensions = new() { ("mname", "module") };
		else if (data.Columns.Contains("pmname"))
			dimensions = new() { ("pmname", "packModule") };
		// «Объем продаж в секундах» пишет группу рядом со станцией всегда, это не вторая разбивка.
		else if (data.Columns.Contains(TimeColumn) && data.Columns.Contains("massmedia"))
			dimensions.RemoveAll(d => d.Column == "massmedia_group");

		if (dimensions.Count > 1)
		{
			whyNot = Tr.T("Диаграмма строится только по одной разбивке.");
			return null;
		}

		(string? column, string dimension) = dimensions.Count == 1 ? dimensions[0] : (null, "");
		return kind == StatChartKind.Ring
			? BuildRing(data, column, dimension, memory, out whyNot)
			: BuildMonths(data, column, dimension, filter, today, memory, out whyNot);
	}

	private static StatChart? BuildRing(DataTable data, string? column, string dimension, ChartMemory memory,
		out string? whyNot)
	{
		string? valueColumn = new[] { "sum1", "price", TimeColumn }.FirstOrDefault(data.Columns.Contains);
		whyNot = column == null ? Tr.T("Чтобы увидеть диаграмму, отметьте разбивку в отборе.") : null;
		if (column == null || valueColumn == null)
			return null;

		var parts = data.Rows.Cast<DataRow>()
			.GroupBy(row => NameOf(row, column))
			.Select(g => (Name: g.Key, Total: g.Sum(row => ValueOf(row, valueColumn))))
			.Where(p => p.Total != 0) // модуль, выходивший бесплатно: в таблице он есть, доли у него нет
			.OrderByDescending(p => p.Total)
			.ToList();
		// У модулей строк в таблице может быть много и при одном модуле — по фирмам, дням.
		whyNot = parts.Count < 2 ? dimension is "module" or "packModule"
				? Tr.T("Для диаграммы нужно хотя бы два модуля с ненулевой суммой.")
				: Tr.T("Для диаграммы нужно хотя бы две ненулевые строки.")
			: parts.Any(p => p.Total < 0) ? Tr.T("Диаграмма не строится: в отчёте есть отрицательные суммы.")
			: null;
		if (whyNot != null)
			return null;

		var shown = parts.Take(MaxSeries).ToList();
		IReadOnlyDictionary<string, int> slots = memory.Slots(dimension, shown.Select(p => p.Name).ToList());
		// По убыванию суммы, а не по номеру цвета: «первые шесть» должны и читаться как первые шесть.
		List<StatSeries> series = shown.Select(p => new StatSeries(p.Name, slots[p.Name], p.Total)).ToList();
		if (parts.Count > shown.Count)
			series.Add(new StatSeries(Tr.T("Остальные"), 0, parts.Skip(shown.Count).Sum(p => p.Total)));
		return new StatChart(StatChartKind.Ring, series, Array.Empty<StatMonth>()) { IsTime = valueColumn == TimeColumn };
	}

	private static StatChart? BuildMonths(DataTable data, string? column, string dimension,
		IReadOnlyDictionary<string, object> filter, DateTime today, ChartMemory memory, out string? whyNot)
	{
		whyNot = null;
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
		// Не «период из двух месяцев»: у фирмы и за год продажи бывают в одном месяце.
		whyNot = first == last ? Tr.T("Для диаграммы нужны продажи хотя бы в двух месяцах.")
			: cells.Any(c => c.Value < 0) ? Tr.T("Диаграмма не строится: в отчёте есть отрицательные суммы.")
			: null;
		if (whyNot != null)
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

	private static StatChart? BuildHeat(DataTable data, out string? whyNot)
	{
		const string dayColumn = "date", windowColumn = "tariffTime";
		bool byWindow = data.Columns.Contains(windowColumn);
		List<DataRow> rows = data.Rows.Cast<DataRow>().ToList();

		whyNot = data.Columns.Contains("paymentType") || data.Columns.Contains("campaignType")
				? Tr.T("С разбивкой по типу оплаты или типу кампаний тепловая карта не строится.")
			: !data.Columns.Contains(dayColumn)
				? Tr.T("Чтобы увидеть тепловую карту, отметьте в отборе разбивку по дням.")
			: byWindow && rows.Select(StationOf).Distinct().Count() > 1
				? Tr.T("Тепловая карта по рекламным окнам строится для одной радиостанции: выберите её в отборе.")
			: null;
		if (whyNot != null)
			return null;

		DateTime first = rows.Min(DayOf), last = rows.Max(DayOf);
		int count = (last - first).Days + 1;
		if (count > MaxHeatDays)
		{
			whyNot = Tr.T("Тепловая карта строится за период не больше двух месяцев.");
			return null;
		}

		var lines = rows
			.GroupBy(row => byWindow ? (Group: "", Name: TextOf(row, windowColumn)) : StationOf(row))
			.Select(g =>
			{
				var cells = new StatHeatCell?[count];
				foreach (DataRow row in g)
					cells[(DayOf(row) - first).Days] = new StatHeatCell(ValueOf(row, "fill"), TextOf(row, "realTime"));
				return new StatHeatRow(g.Key.Group, g.Key.Name, cells);
			});
		// Окна — по времени, как в сетке; станции внутри группы — от самой заполненной к самой пустой.
		lines = byWindow
			? lines.OrderBy(l => l.Name, StringComparer.Ordinal)
			: lines.OrderBy(l => l.Group).ThenByDescending(l => l.Cells.Sum(c => c?.Fill ?? 0));

		var (group, station) = StationOf(rows[0]);
		return new StatChart(StatChartKind.Heat, Array.Empty<StatSeries>(), Array.Empty<StatMonth>())
		{
			// Станция за день редко заполнена больше чем наполовину, а отдельное окно — и целиком.
			Heat = new StatHeat(byWindow ? WithGroup(station, group) : "",
				Enumerable.Range(0, count).Select(i => first.AddDays(i)).ToList(), lines.ToList(), byWindow ? 100 : 50)
		};

		static DateTime DayOf(DataRow row) => ((DateTime)row[dayColumn]).Date;
		static (string Group, string Name) StationOf(DataRow row) => (TextOf(row, "groupName"), TextOf(row, "massmedia"));
	}

	/// <summary>Продолжительность «Ч:ММ:СС» (fn_Int2Time).</summary>
	private const string TimeColumn = "duration";

	private static string TextOf(DataRow row, string column) => row[column].ToString()!.Trim();

	private static string NameOf(DataRow row, string column)
	{
		string name = TextOf(row, column);
		if (name.Length == 0)
			return Tr.T("Не указано");
		// Одноимённые модули и станции есть в разных местах; станция — в том же виде, что в «Сводном».
		if (column == "mname")
			return $"{name} — {WithGroup(TextOf(row, "mmname"), TextOf(row, "groupName"))}";
		return column == "massmedia" && row.Table.Columns.Contains("massmedia_group")
			? WithGroup(name, TextOf(row, "massmedia_group")) : name;
	}

	private static string WithGroup(string station, string group) => group.Length > 0 ? $"{station} ({group})" : station;

	private static decimal ValueOf(DataRow row, string column) =>
		row[column] == DBNull.Value ? 0
		: column == TimeColumn ? SecondsOf(TextOf(row, column))
		: Convert.ToDecimal(row[column]);

	// fn_Int2Time отдаёт varchar(8): со 100 часов у секунд обрезана цифра, с 1000 секунд нет совсем («1000:00:»).
	private static int SecondsOf(string time)
	{
		string[] parts = time.Split(':');
		int Part(int i) => i < parts.Length && int.TryParse(parts[i], out int value) ? value : 0;
		return Part(0) * 3600 + Part(1) * 60 + Part(2);
	}

	// Дата отбора хранится строкой DateTime.ToString() — и умолчание из метаданных, и выбор в FilterPanel.
	private static DateTime? DateOf(IReadOnlyDictionary<string, object> filter, string field) =>
		filter.TryGetValue(field, out object? value) && DateTime.TryParse(value?.ToString(), out DateTime date) ? date.Date : null;
}

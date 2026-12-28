using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using FogSoft.WinForm.Classes;

namespace Merlin.Classes
{
	/// <summary>Файл не читается как график размещения; текст — для пользователя.</summary>
	public sealed class MediaPlanFormatException : Exception
	{
		public MediaPlanFormatException(string message) : base(message) { }
	}

	/// <summary>
	/// Чтение «Графика размещения» из Excel (docs/tasks/web-mediaplan-import.md): обратное тому, что строит
	/// <see cref="MediaPlanBuilder"/>. Базу не трогает, названия оставляет строками — сопоставляет их MediaPlanImport.
	///
	/// Блок ищется по надписям («Радиостанция:», «Ролики:», «Время»), а не по адресам ячеек: у раскладок по кампаниям и по
	/// станциям разные колонки, а блоков на листе может быть несколько. Надписи — русские и на языке интерфейса.
	/// Время строки — точное («09:15») или интервал («09:00-09:30», «09:00-10:00»), конец интервала не включается.
	/// </summary>
	public sealed class MediaPlanFile
	{
		public sealed class Block
		{
			public string Sheet { get; internal set; }
			public string Firm { get; internal set; }
			public string Agency { get; internal set; }
			public string Station { get; internal set; }
			public string Territory { get; internal set; }
			/// <summary>Итоговые строки файла о стоимости и скидке — как написаны, только для показа.</summary>
			public List<string> PriceLines { get; } = new List<string>();
			public Dictionary<int, RollerLine> Rollers { get; } = new Dictionary<int, RollerLine>();
			public List<Placement> Placements { get; } = new List<Placement>();
		}

		public sealed class RollerLine
		{
			public string Name { get; internal set; }
			public int Duration { get; internal set; }
		}

		/// <summary>Один выпуск: день, время строки, ролик и позиция.</summary>
		public sealed class Placement
		{
			public DateTime Date { get; internal set; }
			/// <summary>Минуты от начала дня; у точного времени To = From.</summary>
			public int From { get; internal set; }
			public int To { get; internal set; }
			public RollerLine Roller { get; internal set; }
			public RollerPositions Position { get; internal set; }

			public bool IsExact => To == From;

			public string When => Date.ToString("dd.MM.yyyy ") + TimeText(From) + (IsExact ? "" : "-" + TimeText(To));
		}

		private sealed class CellValue
		{
			public string Text;
			/// <summary>Число Excel (дата, время, номер ролика); null — в ячейке текст.</summary>
			public double? Number;
		}

		private const int HeaderRows = 6;

		private static readonly Regex TimePattern = new Regex(
			@"^(\d{1,2})[:.](\d{2})(?::\d{2})?(?:\s*[-–—]\s*(\d{1,2})[:.](\d{2})(?::\d{2})?)?$");
		private static readonly Regex IssuePattern = new Regex(@"^(\d+)\s*(?:\(\s*([FSL])\s*\))?$", RegexOptions.IgnoreCase);
		private static readonly Regex DurationPattern = new Regex(@"^(?:(\d{1,2}):)?(\d{1,3}):(\d{2})$");
		private static readonly string[] PriceLabels =
		{
			"Стоимость спланированной рекламы: {0:c}", "Стоимость спланированной рекламы по тарифам: {0:c}",
			"Скидка: {0}", "Стоимость спланированной рекламы с учетом скидки: {0:c}",
		};
		private static readonly string[] DateFormats = { "d.M.yyyy", "d.M.yy", "d/M/yyyy", "yyyy-M-d" };

		public List<Block> Blocks { get; } = new List<Block>();

		/// <summary>Что в файле прочитать не удалось или не сходится; остальное загружается.</summary>
		public List<string> Problems { get; } = new List<string>();

		private MediaPlanFile() { }

		internal static string TimeText(int minutes) => DateTimeUtils.Time2String(minutes);

		public static MediaPlanFile Read(Stream stream)
		{
			MediaPlanFile file = new MediaPlanFile();
			SpreadsheetDocument document;
			try
			{
				document = SpreadsheetDocument.Open(stream, false);
			}
			catch (Exception ex) when (ex is FileFormatException || ex is OpenXmlPackageException || ex is InvalidDataException)
			{
				throw new MediaPlanFormatException(Tr.T("Файл не открывается как книга Excel. Нужен файл .xlsx."));
			}

			using (document)
			{
				WorkbookPart workbook = document.WorkbookPart;
				List<string> shared = workbook?.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>()
					.Select(PlainText).ToList() ?? new List<string>();
				foreach (Sheet sheet in workbook?.Workbook?.Sheets?.Elements<Sheet>() ?? Enumerable.Empty<Sheet>())
					if (sheet.Id != null && workbook.GetPartById(sheet.Id) is WorksheetPart part)
						file.ReadSheet(sheet.Name, LoadCells(part, shared));
			}

			if (file.Blocks.Count == 0 && file.Problems.Count == 0)
				throw new MediaPlanFormatException(
					Tr.T("Это не похоже на график размещения: в файле нет строки «Радиостанция:» и таблицы «Время»."));
			return file;
		}

		// ---------- Ячейки ----------

		private static string PlainText(SharedStringItem item) =>
			item.Text != null ? item.Text.Text : string.Concat(item.Elements<Run>().Select(r => r.Text?.Text));

		private static SortedDictionary<int, SortedDictionary<int, CellValue>> LoadCells(WorksheetPart part, List<string> shared)
		{
			var rows = new SortedDictionary<int, SortedDictionary<int, CellValue>>();
			foreach (Cell cell in part.Worksheet.Descendants<Cell>())
			{
				string text = null;
				double? number = null;
				string raw = cell.CellValue?.Text;
				if (cell.DataType != null && cell.DataType.Value == CellValues.SharedString)
					text = int.TryParse(raw, out int index) && index < shared.Count ? shared[index] : null;
				else if (cell.DataType != null && cell.DataType.Value == CellValues.InlineString)
					text = cell.InlineString?.InnerText;
				else
				{
					text = raw;
					if ((cell.DataType == null || cell.DataType.Value == CellValues.Number)
						&& double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
						number = value;
				}
				text = text?.Replace('\u00A0', ' ').Trim();
				if (string.IsNullOrEmpty(text) || cell.CellReference == null)
					continue;
				SplitReference(cell.CellReference.Value, out int row, out int column);
				if (!rows.TryGetValue(row, out SortedDictionary<int, CellValue> cells))
					rows[row] = cells = new SortedDictionary<int, CellValue>();
				cells[column] = new CellValue { Text = text, Number = number };
			}
			return rows;
		}

		private static void SplitReference(string reference, out int row, out int column)
		{
			column = 0;
			int i = 0;
			for (; i < reference.Length && char.IsLetter(reference[i]); i++)
				column = column * 26 + (char.ToUpperInvariant(reference[i]) - 'A' + 1);
			row = int.Parse(reference.Substring(i), CultureInfo.InvariantCulture);
		}

		private static string Address(int row, int column)
		{
			string letters = "";
			for (int c = column; c > 0; c = (c - 1) / 26)
				letters = (char)('A' + (c - 1) % 26) + letters;
			return letters + row;
		}

		/// <summary>Текст после надписи шаблона (до «{0}»), русской или на языке интерфейса; null — надпись другая.</summary>
		private static string AfterLabel(string text, string template)
		{
			foreach (string label in new[] { template, Tr.T(template) })
			{
				int end = label.IndexOf("{0", StringComparison.Ordinal);
				string prefix = (end < 0 ? label : label.Substring(0, end)).TrimEnd();
				if (text.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
					return text.Substring(prefix.Length).Trim();
			}
			return null;
		}

		// ---------- Лист и блок ----------

		private void ReadSheet(string sheet, SortedDictionary<int, SortedDictionary<int, CellValue>> rows)
		{
			// Начало блока — строка «Радиостанция:»; блок длится до шапки следующего.
			List<int> starts = rows.Where(r => r.Value.Values.Any(c => AfterLabel(c.Text, "Радиостанция: {0}") != null))
				.Select(r => r.Key).ToList();
			for (int i = 0; i < starts.Count; i++)
			{
				int last = i + 1 < starts.Count ? starts[i + 1] - 3 : int.MaxValue;
				ReadBlock(sheet, rows, starts[i], last);
			}
		}

		private void ReadBlock(string sheet, SortedDictionary<int, SortedDictionary<int, CellValue>> rows, int start, int last)
		{
			Block block = new Block { Sheet = sheet };
			foreach (CellValue cell in rows.Where(r => r.Key > start - HeaderRows && r.Key < start + HeaderRows && r.Key <= last)
				.SelectMany(r => r.Value.Values))
			{
				// У подписей «Исполнитель:» и «Заказчик:» внизу листа значения нет — пустые не берём.
				block.Firm = Value(cell, "Заказчик: {0}") ?? block.Firm;
				block.Agency = Value(cell, "Исполнитель: {0}") ?? Value(cell, "Исполнители: {0}") ?? block.Agency;
				block.Station = Value(cell, "Радиостанция: {0}") ?? block.Station;
				block.Territory = Value(cell, "Территория распространения: {0}") ?? block.Territory;
			}

			var body = rows.Where(r => r.Key > start && r.Key <= last).ToList();
			int timeRow = 0, timeColumn = 0, rollersRow = 0, rollersColumn = 0;
			foreach (var row in body)
				foreach (var cell in row.Value)
				{
					string text = cell.Value.Text;
					if (timeRow == 0 && IsLabel(text, "Время"))
					{
						timeRow = row.Key;
						timeColumn = cell.Key;
					}
					else if (rollersRow == 0 && IsLabel(text, "Ролики:"))
					{
						rollersRow = row.Key;
						rollersColumn = cell.Key;
					}
					else if (PriceLabels.Any(label => AfterLabel(text, label) != null))
						block.PriceLines.Add(text);
				}

			if (HasPrograms(rows, start, last))
				Problem(sheet, Tr.Format("спонсорские программы радиостанции {0} не загружаются, поставьте их вручную.", block.Station));
			if (rollersRow == 0 || timeRow == 0)
			{
				Problem(sheet, Tr.Format("у радиостанции {0} нет списка роликов или таблицы выпусков.", block.Station));
				return;
			}

			Dictionary<int, int> declared = ReadRollers(sheet, block, rows, rollersRow, rollersColumn, timeRow);
			ReadIssues(sheet, block, rows, timeRow, timeColumn, last);
			foreach (var roller in block.Rollers)
			{
				int read = block.Placements.Count(p => p.Roller == roller.Value);
				if (declared.TryGetValue(roller.Key, out int count) && count != read)
					Problem(sheet, Tr.Format("у ролика №{0} в списке указано выпусков {1}, а в таблице их {2}.", roller.Key, count, read));
			}
			if (block.Placements.Count > 0)
				Blocks.Add(block);
			else
				Problem(sheet, Tr.Format("у радиостанции {0} нет ни одного выпуска.", block.Station));
		}

		private static bool IsLabel(string text, string label) =>
			string.Equals(text, label, StringComparison.CurrentCultureIgnoreCase)
			|| string.Equals(text, Tr.T(label), StringComparison.CurrentCultureIgnoreCase);

		private static string Value(CellValue cell, string template)
		{
			string value = AfterLabel(cell.Text, template);
			return string.IsNullOrEmpty(value) ? null : value;
		}

		private static bool HasPrograms(SortedDictionary<int, SortedDictionary<int, CellValue>> rows, int start, int last) =>
			// Пустой список программ — одна надпись «Программы:»; в раскладке по станциям она стоит в строке дат.
			rows.Any(r => r.Key > start && r.Key <= last && r.Value.Any(c => IsLabel(c.Value.Text, "Программы:")
				&& r.Value.TryGetValue(c.Key + 1, out CellValue next) && !TryParseDate(next, out _)));

		private void Problem(string sheet, string text) => Problems.Add(Tr.Format("Лист «{0}»: {1}", sheet, text));

		/// <summary>Список роликов: «№1 | 00:15 | 146 | название». Возвращает заявленное число выпусков по номеру ролика.</summary>
		private Dictionary<int, int> ReadRollers(string sheet, Block block, SortedDictionary<int, SortedDictionary<int, CellValue>> rows,
			int firstRow, int labelColumn, int timeRow)
		{
			var declared = new Dictionary<int, int>();
			for (int row = firstRow; row < timeRow; row++)
			{
				if (!rows.TryGetValue(row, out SortedDictionary<int, CellValue> cells))
					break;
				// В строке дат таблицы роликов уже нет; даты числом Excel сошли бы за номера.
				Match number = row < timeRow - 1 && cells.TryGetValue(labelColumn + 1, out CellValue numberCell)
					? Regex.Match(numberCell.Text, @"^\D{0,3}(\d+)$") : Match.Empty;
				if (!number.Success || !int.TryParse(number.Groups[1].Value, out int index))
					break;
				int duration = cells.TryGetValue(labelColumn + 2, out CellValue durationCell) ? ParseDuration(durationCell) : 0;
				if (duration <= 0)
				{
					Problem(sheet, Tr.Format("не распознана длительность ролика №{0}, ячейка {1}.", index, Address(row, labelColumn + 2)));
					continue;
				}
				if (cells.TryGetValue(labelColumn + 3, out CellValue countCell) && int.TryParse(countCell.Text, out int count))
					declared[index] = count;
				block.Rollers[index] = new RollerLine
				{
					Duration = duration,
					Name = cells.TryGetValue(labelColumn + 4, out CellValue name) ? name.Text : "",
				};
			}
			return declared;
		}

		private void ReadIssues(string sheet, Block block, SortedDictionary<int, SortedDictionary<int, CellValue>> rows,
			int timeRow, int timeColumn, int last)
		{
			// Даты — строкой выше заголовка «Время», дни недели — в его строке.
			var dates = new SortedDictionary<int, DateTime>();
			if (rows.TryGetValue(timeRow - 1, out SortedDictionary<int, CellValue> dateCells))
				foreach (var cell in dateCells.Where(c => c.Key > timeColumn && !IsLabel(c.Value.Text, "Программы:")))
				{
					if (!TryParseDate(cell.Value, out DateTime date))
						Problem(sheet, Tr.Format("не распознана дата «{0}», ячейка {1}: выпуски этого дня пропущены.",
							cell.Value.Text, Address(timeRow - 1, cell.Key)));
					else if (rows[timeRow].TryGetValue(cell.Key, out CellValue day) && IsOtherWeekDay(day.Text, date))
						Problem(sheet, Tr.Format("дата {0:dd.MM.yyyy} — не «{1}», ячейка {2}: выпуски этого дня пропущены.",
							date, day.Text, Address(timeRow - 1, cell.Key)));
					else
						dates[cell.Key] = date;
				}

			if (dates.Count == 0)
				return;
			List<int> rowTotals = rows[timeRow].Where(c => IsLabel(c.Value.Text, "Цена") || IsLabel(c.Value.Text, "Прод-ть"))
				.Select(c => c.Key).ToList();
			int lastTime = rows.Where(r => r.Key > timeRow && r.Key <= last && r.Value.TryGetValue(timeColumn, out CellValue cell)
				&& TryParseTime(cell, out _, out _)).Select(r => r.Key).DefaultIfEmpty(0).Last();
			foreach (var row in rows.Where(r => r.Key > timeRow && r.Key <= last))
			{
				if (!row.Value.TryGetValue(timeColumn, out CellValue timeCell))
				{
					// Без времени — строка сумм по дням: таблица кончилась. Но если время есть ниже или заполнена цена
					// либо продолжительность (у сумм их нет), это строка выпусков, где время забыли.
					bool hasIssues = row.Value.Keys.Any(dates.ContainsKey);
					if (row.Key > lastTime && !(hasIssues && rowTotals.Any(row.Value.ContainsKey)))
						break;
					if (hasIssues)
						Problem(sheet, Tr.Format("нет времени, ячейка {0}: выпуски строки пропущены.", Address(row.Key, timeColumn)));
					continue;
				}
				bool timeRead = TryParseTime(timeCell, out int from, out int to);
				if (!timeRead)
					Problem(sheet, Tr.Format("не распознано время «{0}», ячейка {1}: выпуски строки пропущены.",
						timeCell.Text, Address(row.Key, timeColumn)));
				foreach (var cell in row.Value.Where(c => timeRead && dates.ContainsKey(c.Key)))
				{
					// «1,1» Excel с русскими настройками хранит числом 1.1000000000000001: берём 15 значащих цифр, точка — тоже
					// разделитель.
					string numbers = cell.Value.Number?.ToString("G15", CultureInfo.InvariantCulture) ?? cell.Value.Text;
					foreach (string part in numbers.Split(new[] { ',', ';', '.' }, StringSplitOptions.RemoveEmptyEntries))
					{
						Match issue = IssuePattern.Match(part.Trim());
						RollerLine roller = null;
						if (!issue.Success || !int.TryParse(issue.Groups[1].Value, out int index) || !block.Rollers.TryGetValue(index, out roller))
						{
							Problem(sheet, Tr.Format("не распознан ролик «{0}», ячейка {1}.", part.Trim(), Address(row.Key, cell.Key)));
							continue;
						}
						block.Placements.Add(new Placement
						{
							Date = dates[cell.Key],
							From = from,
							To = to,
							Roller = roller,
							Position = ParsePosition(issue.Groups[2].Value),
						});
					}
				}
			}
		}

		// ---------- Значения ----------

		private static RollerPositions ParsePosition(string letter)
		{
			switch (letter.ToUpperInvariant())
			{
				case "F": return RollerPositions.First;
				case "S": return RollerPositions.Second;
				case "L": return RollerPositions.Last;
				default: return RollerPositions.Undefined;
			}
		}

		private static bool TryParseDate(CellValue cell, out DateTime date)
		{
			// 36526…73050 — 2000…2099 годы: номер ролика или сумма за дату не сойдут.
			if (cell.Number.HasValue)
			{
				bool isDate = cell.Number >= 36526 && cell.Number <= 73050;
				date = isDate ? DateTime.FromOADate(cell.Number.Value).Date : DateTime.MinValue;
				return isDate;
			}
			return DateTime.TryParseExact(cell.Text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
		}

		/// <summary>Подпись — день недели, но не этой даты (опечатка в дате). Незнакомую подпись не проверяем.</summary>
		private static bool IsOtherWeekDay(string text, DateTime date)
		{
			for (int i = 0; i < 7; i++)
				if (IsLabel(text.TrimEnd('.') + ".", DateTimeUtils.ResolveWeekDayName(date.AddDays(i).DayOfWeek, DateTimeUtils.WeekDayNameFormat.Short)))
					return i != 0;
			return false;
		}

		private static bool TryParseTime(CellValue cell, out int from, out int to)
		{
			from = to = 0;
			if (cell.Number.HasValue)
			{
				from = to = (int)Math.Round((cell.Number.Value - Math.Floor(cell.Number.Value)) * 24 * 60);
				return cell.Number >= 0 && from < 24 * 60;
			}
			Match match = TimePattern.Match(cell.Text);
			if (!match.Success)
				return false;
			from = int.Parse(match.Groups[1].Value) * 60 + int.Parse(match.Groups[2].Value);
			to = from;
			if (match.Groups[3].Success)
			{
				to = int.Parse(match.Groups[3].Value) * 60 + int.Parse(match.Groups[4].Value);
				if (to == 0)
					to = 24 * 60; // «23:00-00:00»
				if (to <= from)
					return false;
			}
			return from < 24 * 60 && to <= 24 * 60;
		}

		private static int ParseDuration(CellValue cell)
		{
			if (cell.Number.HasValue)
			{
				// «00:15», введённое в Excel временем, хранится как 15 минут, а не секунд.
				int seconds = (int)Math.Round(cell.Number.Value * 24 * 60 * 60);
				return cell.Number >= 1 ? 0 : seconds >= 300 ? seconds / 60 : seconds;
			}
			Match match = DurationPattern.Match(cell.Text);
			if (!match.Success)
				return 0;
			int hours = match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : 0;
			return hours * 3600 + int.Parse(match.Groups[2].Value) * 60 + int.Parse(match.Groups[3].Value);
		}
	}
}

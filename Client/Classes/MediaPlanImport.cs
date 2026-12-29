using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FogSoft.WinForm;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.DataAccess;

namespace Merlin.Classes
{
	/// <summary>
	/// Загрузка графика размещения из Excel в макет рекламной акции (docs/tasks/web-mediaplan-import.md): общая часть
	/// десктопа (MediaPlanImportForm) и веба (/media-plan-import).
	///
	/// Порядок: <see cref="Load"/> читает файл и подставляет то, что нашлось однозначно; остальное выбирает пользователь
	/// (<see cref="SetFirm"/>, <see cref="Station.Set"/>, агентство, ролики, тип оплаты); <see cref="BuildPlan"/> подбирает
	/// окна и показывает, что не загрузится; <see cref="Create"/> записывает всё одной транзакцией. До Create база не меняется.
	/// </summary>
	public sealed class MediaPlanImport
	{
		/// <summary>Насколько далеко от точного времени файла ищется ближайшее окно, минут.</summary>
		private const int NearestMinutes = 30;

		private const int RollerNameLength = 64;

		private readonly DataTable _firms;

		private MediaPlanImport(MediaPlanFile file, DataTable firms, DataTable stations, DataTable paymentTypes)
		{
			File = file;
			_firms = firms;
			StationRows = stations;
			PaymentTypes = paymentTypes;
		}

		public MediaPlanFile File { get; }

		/// <summary>Действующие типы оплаты: id, name.</summary>
		public DataTable PaymentTypes { get; }

		/// <summary>Станции, куда пользователь может ставить.</summary>
		public DataTable StationRows { get; }

		/// <summary>Фирмы-заказчики для выбора.</summary>
		public DataTable Firms => _firms;

		/// <summary>Заказчик, как написан в файле.</summary>
		public string FirmText { get; private set; }

		/// <summary>Выбранная фирма — строка <see cref="Firms"/>; null — не выбрана.</summary>
		public DataRow Firm { get; private set; }

		/// <summary>В файле типа оплаты нет — выбирают всегда.</summary>
		public int? PaymentTypeId { get; set; }

		/// <summary>Точного окна нет: true — ставить в ближайшее, false — пропускать, null — не решено.</summary>
		public bool? TakeNearest { get; set; }

		public List<Station> Stations { get; } = new List<Station>();

		public List<RollerChoice> Rollers { get; } = new List<RollerChoice>();

		/// <summary>Радиостанция файла (вместе с агентством: у одной станции их может быть несколько).</summary>
		public sealed class Station
		{
			private readonly MediaPlanImport _owner;

			internal Station(MediaPlanImport owner, IGrouping<string, MediaPlanFile.Block> blocks)
			{
				_owner = owner;
				Blocks = blocks.ToList();
			}

			internal List<MediaPlanFile.Block> Blocks { get; }

			public string Text => Blocks[0].Station;
			public string Territory => Blocks[0].Territory;
			public string AgencyText => Blocks[0].Agency;
			public int Issues => Blocks.Sum(b => b.Placements.Count);
			public IEnumerable<string> PriceLines => Blocks.SelectMany(b => b.PriceLines);

			/// <summary>Наша станция — строка <see cref="StationRows"/>; null — не выбрана.</summary>
			public DataRow Row { get; private set; }

			/// <summary>Действующие агентства выбранной станции: agencyID, name.</summary>
			public DataTable Agencies { get; private set; }

			public int? AgencyId { get; set; }

			public int? MassmediaId => Row == null ? (int?)null : Convert.ToInt32(Row[Massmedia.ParamNames.MassmediaId]);

			/// <summary>Выбирает станцию; агентство из файла подставляется, если оно есть среди агентств станции.</summary>
			public void Set(DataRow row)
			{
				Row = row;
				Agencies = null;
				AgencyId = null;
				if (row == null)
					return;
				Agencies = ((Massmedia)EntityManager.GetEntity((int)Entities.MassMedia).CreateObject(row)).Agencies;
				// В списке агентств станции нет формы собственности («ИП»), а медиаплан печатает её — берём из карточки.
				List<int> found = Agencies.Rows.Cast<DataRow>().Select(a => Convert.ToInt32(a[Agency.ParamNames.AgencyId]))
					.Where(id => Key(Agency.GetAgencyByID(id).PrefixWithName) == Key(AgencyText)).ToList();
				if (found.Count == 1)
					AgencyId = found[0];
			}

			/// <summary>Станции для выбора: сначала группы (города) из файла.</summary>
			public IEnumerable<DataRow> Candidates =>
				_owner.StationRows.Rows.Cast<DataRow>().OrderBy(r => InTerritory(r) ? 0 : 1);

			internal void Match()
			{
				// Одно название бывает в нескольких городах, поэтому город из файла должен совпасть.
				List<DataRow> found = _owner.StationRows.Rows.Cast<DataRow>()
					.Where(r => Key(NameOf(r)) == Key(Text) && (Key(Territory) == "" || InTerritory(r))).ToList();
				if (found.Count == 1)
					Set(found[0]);
			}

			private bool InTerritory(DataRow row) => Key(Territory) != "" && Key(GroupOf(row)) == Key(Territory);

			private static string NameOf(DataRow row) => Convert.ToString(row[Massmedia.ParamNames.Name]);
			private static string GroupOf(DataRow row) => Convert.ToString(row[Massmedia.ParamNames.GroupName]);

			/// <summary>«Радио (Город)» — подпись станции в списке выбора.</summary>
			public static string Label(DataRow row) =>
				GroupOf(row) == "" ? NameOf(row).Trim() : NameOf(row).Trim() + " (" + GroupOf(row).Trim() + ")";
		}

		/// <summary>Ролик файла: название и длительность. Один и тот же на разных листах — одна строка.</summary>
		public sealed class RollerChoice
		{
			internal RollerChoice(string name, int duration, int issues, IEnumerable<DataRow> advertTypes)
			{
				Name = PureName = name;
				Duration = duration;
				Issues = issues;

				// Медиаплан с предметами рекламы пишет «название - предмет»; у ролика без предмета остаётся «название - ».
				Match parts = Regex.Match(name, @"^(.+)\s[-–—](?:\s+(.*))?$");
				if (!parts.Success)
					return;
				string tail = Key(parts.Groups[2].Value);
				List<DataRow> found = advertTypes.Where(a => Key(Convert.ToString(a["name"])) == tail).ToList();
				if (tail != "" && found.Count != 1)
					return; // не предмет, а часть названия: «Ролик - 00:00:15»
				PureName = parts.Groups[1].Value.Trim();
				if (tail == "")
					return;
				AdvertTypeId = Convert.ToInt32(found[0][AdvertType.ParamNames.AdvertTypeId]);
				AdvertTypeName = Convert.ToString(found[0]["name"]).Trim();
			}

			/// <summary>Как написано в файле.</summary>
			public string Name { get; }
			/// <summary>Название без предмета рекламы.</summary>
			internal string PureName { get; }
			/// <summary>Предмет рекламы из файла; null — его там нет или он не из нашего справочника.</summary>
			internal int? AdvertTypeId { get; }
			private string AdvertTypeName { get; }
			public int Duration { get; }
			public int Issues { get; }
			public string DurationText => DateTimeUtils.Time2String(Duration);

			/// <summary>Ролики фирмы той же длительности: rollerID, name.</summary>
			public List<DataRow> Candidates { get; internal set; } = new List<DataRow>();

			/// <summary>Ролик фирмы; null — создать пустышку с названием и предметом рекламы из файла.</summary>
			public int? RollerId { get; set; }

			/// <summary>Подпись первой строки списка выбора — «новый ролик-пустышка».</summary>
			public string NewLabel => AdvertTypeId == null
				? Tr.T("Новый ролик-пустышка")
				: Tr.Format("Новый ролик-пустышка, предмет рекламы: {0}", AdvertTypeName);

			/// <summary>
			/// Ролик фирмы, который имеет в виду файл: сначала настоящий, потом с названием из файла целиком, с тем же предметом
			/// рекламы (у пустышки — и с тем же отсутствием предмета), самый новый. У настоящего ролика предмет может быть другим:
			/// он остаётся как в базе — ролик общий для акций.
			/// </summary>
			internal int? Match()
			{
				DataRow found = Candidates.Where(IsSame).OrderBy(r => IsMute(r) ? 1 : 0)
					.ThenBy(r => IsPrintedSame(r) || Key(RollerName(r)) == Key(Name) ? 0 : 1)
					.ThenBy(r => AdvertTypeOf(r) == AdvertTypeId || AdvertTypeId == null && !IsMute(r) ? 0 : 1)
					.ThenByDescending(r => Convert.ToInt32(r[Roller.ParamNames.RollerId])).FirstOrDefault();
				return found == null ? (int?)null : Convert.ToInt32(found[Roller.ParamNames.RollerId]);
			}

			/// <summary>
			/// Медиаплан напечатал бы этот ролик так же: «название - предмет». Предмет здесь берётся у ролика, а не из справочника:
			/// там он бывает неоднозначным (одно название в двух разделах, « - » внутри, предмет 1-го уровня).
			/// </summary>
			private bool IsPrintedSame(DataRow roller) => AdvertTypeOf(roller) != null && Key(RollerLabel(roller)) == Key(Name);

			private bool IsSame(DataRow roller)
			{
				if (IsPrintedSame(roller))
					return true;
				string name = Key(RollerName(roller));
				if (name != Key(Name) && name != Key(PureName))
					return false;
				if (!IsMute(roller) || AdvertTypeOf(roller) == AdvertTypeId)
					return true;
				// Пустышка с другим предметом — другой ролик. Предмета в файле нет: подходит пустышка со своим названием, а у
				// обычной («Ролик - 00:00:15», их у фирмы много) предмет чужой.
				return AdvertTypeId == null && name != Key("Ролик - " + DateTimeUtils.Time2StringHHMMSS(Duration)); // i18n-ok: название из GetMuteRoller
			}

			private static bool IsMute(DataRow roller) => Convert.ToBoolean(roller[Roller.ParamNames.IsMute]);

			private static int? AdvertTypeOf(DataRow roller) =>
				roller[AdvertType.ParamNames.AdvertTypeId] == DBNull.Value ? (int?)null : Convert.ToInt32(roller[AdvertType.ParamNames.AdvertTypeId]);
		}

		// ---------- Чтение и сопоставление ----------

		/// <summary>Те же права, что у мастера новой акции (ActionWorkspace.CanCreateActions).</summary>
		public static bool CanImport() =>
			EntityManager.GetEntity((int)Entities.Action).IsActionEnabled(Constants.EntityActions.Edit, ViewType.Journal)
			&& EntityManager.GetEntity((int)Entities.GeneralCampaign).IsActionEnabled(Constants.EntityActions.Edit, ViewType.Journal);

		/// <exception cref="MediaPlanFormatException">Файл не читается как график размещения.</exception>
		public static MediaPlanImport Load(Stream stream)
		{
			MediaPlanFile file = MediaPlanFile.Read(stream);
			DataSet choices = (DataSet)DataAccessor.DoAction(DataAccessor.PrepareParameters(
				EntityManager.GetEntity((int)Entities.CampaignOnMassmedia), InterfaceObjects.PropertyPage, Constants.Actions.Load));
			// Фирму или предмет рекламы могли добавить после прошлой загрузки файла, а веб помнит справочники весь сеанс.
			EntityManager.GetEntity((int)Entities.Firm).ClearCache();
			MediaPlanImport import = new MediaPlanImport(file, Merlin.Classes.Firm.GetFirmCandidates(),
				choices.Tables["massmedia"], choices.Tables["payment_type"]);

			foreach (var blocks in file.Blocks.GroupBy(b => Key(b.Station) + "|" + Key(b.Territory) + "|" + Key(b.Agency)))
				import.Stations.Add(new Station(import, blocks));
			foreach (Station station in import.Stations)
				station.Match();

			// Предметы рекламы 2-го уровня: роликам назначают их.
			Entity advertType = EntityManager.GetEntity((int)Entities.AdvertTypeChild);
			advertType.ClearCache();
			List<DataRow> advertTypes = advertType.GetContent().Rows.Cast<DataRow>().ToList();
			foreach (var roller in file.Blocks.SelectMany(b => b.Placements).GroupBy(p => RollerKey(p.Roller)))
				import.Rollers.Add(new RollerChoice(roller.First().Roller.Name, roller.First().Roller.Duration, roller.Count(), advertTypes));

			List<string> firms = file.Blocks.Select(b => b.Firm).Where(f => f != null).Distinct().ToList();
			import.FirmText = string.Join("; ", firms);
			if (firms.Select(Key).Distinct().Count() == 1)
				import.SetFirm(Single(import.Firms, firms[0]));
			return import;
		}

		/// <summary>Выбирает фирму и заново подбирает ролики: ролик той же длительности с тем же названием, иначе пустышка.</summary>
		public void SetFirm(DataRow firm)
		{
			List<DataRow> rollers = firm == null
				? new List<DataRow>()
				: new Firm(firm).GetRollers().Rows.Cast<DataRow>().ToList();
			Firm = firm; // после чтения: при сбое базы остаются прежние фирма и её ролики
			foreach (RollerChoice choice in Rollers)
			{
				choice.Candidates = rollers.Where(r => Convert.ToInt32(r[Roller.ParamNames.Duration]) == choice.Duration).ToList();
				choice.RollerId = choice.Match();
			}
		}

		private static string RollerName(DataRow roller) => Convert.ToString(roller["name"]);

		/// <summary>«Название - предмет рекламы», как в медиаплане, — подпись ролика в списке выбора.</summary>
		public static string RollerLabel(DataRow roller)
		{
			string advertType = Convert.ToString(roller[Roller.ParamNames.AdvertTypeName]).Trim();
			return advertType == "" ? RollerName(roller) : RollerName(roller) + " - " + advertType;
		}

		/// <summary>«ООО Ромашка» — название с формой собственности, как его печатает медиаплан.</summary>
		public static string OrganizationName(DataRow row)
		{
			string prefix = row.Table.Columns.Contains("prefix") ? Convert.ToString(row["prefix"]) : "";
			return (prefix + " " + row["name"]).Trim();
		}

		/// <summary>Единственная организация с таким названием: сначала буква в букву, потом без кавычек, пробелов и регистра.</summary>
		private static DataRow Single(DataTable table, string text)
		{
			if (Key(text) == "")
				return null;
			List<DataRow> rows = table.Rows.Cast<DataRow>().ToList();
			List<DataRow> found = rows.Where(r => OrganizationName(r) == text.Trim()).ToList();
			if (found.Count == 0)
				found = rows.Where(r => Key(OrganizationName(r)) == Key(text)).ToList();
			return found.Count == 1 ? found[0] : null;
		}

		/// <summary>Название для сравнения: только буквы и цифры, без регистра, «ё» = «е».</summary>
		private static string Key(string text) =>
			new string((text ?? "").ToLowerInvariant().Replace('ё', 'е').Where(char.IsLetterOrDigit).ToArray());

		private static string RollerKey(MediaPlanFile.RollerLine roller) => Key(roller.Name) + "|" + roller.Duration;

		/// <summary>Чего не хватает для <see cref="Create"/>; null — всё выбрано. Станции первыми: без них нет и расчёта.</summary>
		public string Missing()
		{
			Station station = Stations.FirstOrDefault(s => s.Row == null);
			if (station != null)
				return Tr.Format("Выберите радиостанцию для «{0}».", station.Text);
			if (Firm == null)
				return Tr.T("Выберите фирму-заказчика.");
			if (PaymentTypeId == null)
				return Tr.T("Выберите тип оплаты.");
			station = Stations.FirstOrDefault(s => s.AgencyId == null);
			return station == null ? null : Tr.Format("Выберите агентство для «{0}».", station.Text);
		}

		// ---------- Подбор окон ----------

		/// <summary>Выпуск файла, который не загрузится, и почему.</summary>
		public sealed class Refusal
		{
			internal Refusal(string station, string when, string reason)
			{
				Station = station;
				When = when;
				Reason = reason;
			}

			public string Station { get; }
			public string When { get; }
			public string Reason { get; }
		}

		public sealed class StationPlan
		{
			internal Station Source { get; set; }
			internal List<PlannedIssue> Planned { get; } = new List<PlannedIssue>();

			public string Name { get; internal set; }
			public int Issues { get; internal set; }
			public int Placed => Planned.Count;
			/// <summary>Стоимость по нашим тарифам с надбавками за позицию, до скидок.</summary>
			public decimal TariffPrice { get; internal set; }
			public string FilePrice { get; internal set; }
		}

		internal sealed class PlannedIssue
		{
			public Window Window;
			public RollerChoice Roller;
			public RollerPositions Position;
			public string When;
		}

		public sealed class Plan
		{
			public List<StationPlan> Stations { get; } = new List<StationPlan>();
			public List<Refusal> Refusals { get; } = new List<Refusal>();

			/// <summary>«Радиостанция: 09:15 → 09:20» — точного окна нет, но рядом есть другое.</summary>
			public List<string> Nearest { get; } = new List<string>();

			public int Issues => Stations.Sum(s => s.Issues);
			public int Placed => Stations.Sum(s => s.Placed);
			public decimal TariffPrice => Stations.Sum(s => s.TariffPrice);
		}

		/// <summary>Окно станции и то, что в него уже определил этот план.</summary>
		internal sealed class Window
		{
			private readonly int _confirmed;
			private readonly int _unconfirmed;
			private readonly int _duration;
			private int _planned;
			private readonly HashSet<RollerPositions> _positions = new HashSet<RollerPositions>();

			public Window(DataRow row)
			{
				Row = row;
				Date = Convert.ToDateTime(row[TariffWindow.ParamNames.WindowDateActual]);
				Id = Convert.ToInt32(row[TariffWindow.ParamNames.WindowId]);
				Refusal = Convert.ToString(row["refusal"]);
				_duration = Convert.ToInt32(row["duration"]);
				_confirmed = Convert.ToInt32(row["timeInUseConfirmed"]);
				_unconfirmed = Convert.ToInt32(row["timeInUseUnconfirmed"]);
				if (Convert.ToBoolean(row["isFirstPositionOccupied"])) _positions.Add(RollerPositions.First);
				if (Convert.ToBoolean(row["isSecondPositionOccupied"])) _positions.Add(RollerPositions.Second);
				if (Convert.ToBoolean(row["isLastPositionOccupied"])) _positions.Add(RollerPositions.Last);
			}

			public DataRow Row { get; }
			public DateTime Date { get; }
			public int Id { get; }
			/// <summary>Почему в этот день ставить нельзя (ключ iMessage); пусто — можно.</summary>
			public string Refusal { get; }
			/// <summary>Сколько выпусков этой же загрузки уже определено в окно.</summary>
			public int Count { get; private set; }
			/// <summary>Свободно с учётом макетов.</summary>
			public int Free => _duration - _confirmed - _unconfirmed - _planned;
			public int Minute => Date.Hour * 60 + Date.Minute;

			/// <summary>С роликом не превышена продолжительность окна по подтверждённым (активация проверяет это у тех, кому нельзя переполнять окна).</summary>
			public bool Fits(int seconds) => _confirmed + _planned + seconds <= _duration;
			public bool IsPositionFree(RollerPositions position) => position == RollerPositions.Undefined || !_positions.Contains(position);

			public void Take(int seconds, RollerPositions position)
			{
				_planned += seconds;
				Count++;
				if (position != RollerPositions.Undefined)
					_positions.Add(position);
			}

			public decimal PriceOf(int seconds, RollerPositions position)
			{
				// Как fn_GetIssuePrice.
				string charge = position == RollerPositions.First ? "extraChargeFirst"
					: position == RollerPositions.Second ? "extraChargeSecond"
					: position == RollerPositions.Last ? "extraChargeLast" : null;
				decimal price = seconds * Convert.ToDecimal(Row[TariffWindow.ParamNames.Price]);
				return Math.Round(price + (charge == null ? 0 : price * Convert.ToDecimal(Row[charge]) / 100), 2, MidpointRounding.AwayFromZero);
			}
		}

		/// <summary>
		/// Подбирает окна, ничего не записывая. Сначала точное время, потом интервалы от коротких к длинным: у широкого
		/// выбора больше. В интервале — окно без выпусков этой загрузки, из них самое свободное с учётом макетов, из равных —
		/// случайное (зерно постоянное: повторный подбор по тем же данным даёт те же окна).
		/// Нужны только станции: фирма, агентство и тип оплаты на окна и стоимость не влияют. null — выбраны не все станции.
		/// </summary>
		public Plan BuildPlan()
		{
			if (Stations.Any(s => s.Row == null))
				return null;

			Plan plan = new Plan();
			Random random = new Random(1);
			var windowsByStation = new Dictionary<int, ILookup<DateTime, Window>>();
			Dictionary<string, RollerChoice> rollers = Rollers.ToDictionary(r => Key(r.Name) + "|" + r.Duration);
			foreach (Station station in Stations)
			{
				int massmediaId = station.MassmediaId.Value;
				if (!windowsByStation.TryGetValue(massmediaId, out ILookup<DateTime, Window> windows))
					windowsByStation[massmediaId] = windows = LoadWindows(massmediaId);

				StationPlan target = new StationPlan
				{
					Source = station,
					Name = Station.Label(station.Row),
					Issues = station.Issues,
					FilePrice = string.Join("; ", station.PriceLines),
				};
				plan.Stations.Add(target);
				var nearest = new SortedSet<string>();
				foreach (MediaPlanFile.Placement issue in station.Blocks.SelectMany(b => b.Placements)
					.OrderBy(p => p.To - p.From).ThenBy(p => p.Date).ThenBy(p => p.From))
				{
					List<Window> candidates = Candidates(windows[issue.Date].ToList(), issue, nearest, out string reason);
					Window window = reason != null ? null : Choose(candidates, issue, random, out reason);
					if (window == null)
					{
						plan.Refusals.Add(new Refusal(target.Name, issue.When, reason));
						continue;
					}
					window.Take(issue.Roller.Duration, issue.Position);
					target.TariffPrice += window.PriceOf(issue.Roller.Duration, issue.Position);
					target.Planned.Add(new PlannedIssue
					{
						Window = window,
						Roller = rollers[RollerKey(issue.Roller)],
						Position = issue.Position,
						When = window.Date.ToString("dd.MM.yyyy HH:mm"),
					});
				}
				plan.Nearest.AddRange(nearest.Select(n => target.Name + ": " + n));
			}
			return plan;
		}

		private ILookup<DateTime, Window> LoadWindows(int massmediaId)
		{
			List<DateTime> dates = Stations.Where(s => s.MassmediaId == massmediaId)
				.SelectMany(s => s.Blocks).SelectMany(b => b.Placements).Select(p => p.Date).ToList();
			Dictionary<string, object> parameters = DataAccessor.CreateParametersDictionary();
			parameters[Massmedia.ParamNames.MassmediaId] = massmediaId;
			parameters["startDate"] = dates.Min();
			parameters["finishDate"] = dates.Max();
			return DataAccessor.LoadDataSet("MediaPlanImportWindows", parameters).Tables[0].Rows.Cast<DataRow>()
				.Select(r => new Window(r)).ToLookup(w => w.Date.Date);
		}

		/// <summary>Окна дня, подходящие строке по времени.</summary>
		private List<Window> Candidates(List<Window> day, MediaPlanFile.Placement issue, ISet<string> nearest, out string reason)
		{
			reason = null;
			List<Window> found = issue.IsExact
				? day.Where(w => w.Minute == issue.From).ToList()
				: day.Where(w => w.Minute >= issue.From && w.Minute < issue.To).ToList();
			if (found.Count > 0)
				return found;

			Window near = !issue.IsExact ? null : day.Where(w => Math.Abs(w.Minute - issue.From) <= NearestMinutes)
				.OrderBy(w => Math.Abs(w.Minute - issue.From)).ThenBy(w => w.Minute).FirstOrDefault();
			if (near == null)
			{
				reason = Tr.T("Нет рекламного окна на это время.");
				return found;
			}
			string time = MediaPlanFile.TimeText(near.Minute);
			nearest.Add(MediaPlanFile.TimeText(issue.From) + " → " + time);
			if (TakeNearest != true)
				reason = Tr.Format("Точного окна нет, ближайшее — {0}.", time);
			return day.Where(w => w.Minute == near.Minute).ToList();
		}

		private static Window Choose(List<Window> candidates, MediaPlanFile.Placement issue, Random random, out string reason)
		{
			reason = null;
			List<Window> open = candidates.Where(w => w.Refusal == "").ToList();
			if (open.Count == 0)
			{
				reason = candidates[0].Refusal == "DeadLineViolation"
					? Tr.T("Трафик-менеджер закрыл этот период.")
					: Tr.T("Дата выхода уже наступила.");
				return null;
			}
			List<Window> free = open.Where(w => w.IsPositionFree(issue.Position)).ToList();
			if (free.Count == 0)
			{
				reason = Tr.T("Позиция в рекламном окне занята.");
				return null;
			}
			// Полное окно — не отказ, как при ручной работе с макетом, но берётся, только если с местом нет.
			if (free.Any(w => w.Fits(issue.Roller.Duration)))
				free = free.Where(w => w.Fits(issue.Roller.Duration)).ToList();
			int count = free.Min(w => w.Count);
			int space = free.Where(w => w.Count == count).Max(w => w.Free);
			List<Window> best = free.Where(w => w.Count == count && w.Free == space).ToList();
			return best[random.Next(best.Count)];
		}

		// ---------- Запись ----------

		public sealed class Result
		{
			/// <summary>Созданная акция; null — ни один выпуск не встал, ничего не записано.</summary>
			public ActionOnMassmedia Action { get; internal set; }
			public int Placed { get; internal set; }
			/// <summary>Отказы базы при записи (окно закрыли или заняли после подбора).</summary>
			public List<Refusal> Refusals { get; } = new List<Refusal>();
		}

		private sealed class NothingPlacedException : Exception { }

		/// <summary>
		/// Макет одной транзакцией: акция, кампании станций, у которых есть что ставить, пустышки, выпуски и один пересчёт.
		/// </summary>
		public Result Create(Plan plan)
		{
			if (!CanImport())
				throw new InvalidOperationException(Tr.T(Properties.Resources.OperationNotAllowed));
			string missing = Missing();
			if (missing != null)
				throw new InvalidOperationException(missing);

			Result result = new Result();
			ActionOnMassmedia action = new ActionOnMassmedia(EntityManager.GetEntity((int)Entities.Firm).CreateObject(Firm));
			try
			{
				DbTransaction.Run(() =>
				{
					action.Update();
					action.Refresh();
					var rollers = new Dictionary<RollerChoice, Roller>();
					var issues = new List<KeyValuePair<Campaign, PlannedIssue>>();
					// Станция и агентство — одна кампания (уникальный ключ Campaign), даже если в файле они на двух листах.
					foreach (var group in plan.Stations.Where(s => s.Placed > 0)
						.GroupBy(s => new { s.Source.MassmediaId, s.Source.AgencyId }))
					{
						Campaign campaign = Campaign.CreateInstance((int)Campaign.CampaignTypes.Simple, PaymentTypeId.Value,
							group.Key.MassmediaId, group.Key.AgencyId.Value);
						campaign.Action = action;
						campaign.Update();
						issues.AddRange(group.SelectMany(s => s.Planned).Select(p => new KeyValuePair<Campaign, PlannedIssue>(campaign, p)));
					}
					// По возрастанию номера окна — один порядок блокировок у всех пачек.
					foreach (var pair in issues.OrderBy(i => i.Value.Window.Id))
					{
						PlannedIssue issue = pair.Value;
						if (!rollers.TryGetValue(issue.Roller, out Roller roller))
							rollers[issue.Roller] = roller = RollerFor(issue.Roller);
						try
						{
							pair.Key.AddIssue(roller, new TariffWindowWithRollerIssues(issue.Window.Row, Entities.TariffWindow), issue.Position, null);
							result.Placed++;
						}
						catch (SqlException ex) when (ex.Number == 50000 && ex.Class == 16)
						{
							// Отказ по бизнес-правилу — до записи; остальные выпуски ставятся дальше.
							string station = plan.Stations.First(s => s.Planned.Contains(issue)).Name;
							result.Refusals.Add(new Refusal(station, issue.When, ErrorManager.GetErrorMessage(ex)));
						}
					}
					if (result.Placed == 0)
						throw new NothingPlacedException();
					action.Recalculate();
				});
				result.Action = action;
			}
			catch (NothingPlacedException)
			{
				// Пустой макет не нужен: транзакция откачена, причины — в отказах.
			}
			return result;
		}

		private Roller RollerFor(RollerChoice choice)
		{
			if (choice.RollerId.HasValue)
				return new Roller(choice.RollerId.Value);
			string name = choice.PureName.Length > RollerNameLength ? choice.PureName.Substring(0, RollerNameLength) : choice.PureName;
			int firmId = Convert.ToInt32(Firm[Merlin.Classes.Firm.ParamNames.FirmId]);
			return MuteRoller.GetRoller(choice.Duration, firmId, choice.AdvertTypeId, name == "" ? null : name);
		}
	}
}

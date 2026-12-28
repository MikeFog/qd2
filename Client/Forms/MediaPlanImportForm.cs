using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.Forms;
using Merlin.Classes;

namespace Merlin.Forms
{
	// «Загрузить график размещения» (docs/tasks/web-mediaplan-import.md): Excel в формате нашего медиаплана — макет
	// рекламной акции. Веб — /media-plan-import, общая часть — MediaPlanImport. Найденное в базе подставлено, остальное
	// выбирает пользователь; как только выбраны станции, окна подбираются сами и видно, что не загрузится. «Создать» ждёт
	// ещё фирму, агентства и тип оплаты. До «Создать» база не меняется.
	public class MediaPlanImportForm : Form
	{
		private const string NotSelected = "— выберите —";
		private const string RefusalsTitle = "Что не загрузится";

		/// <summary>Больше — таблицам не останется места; отказы по каждому выпуску есть в нижней таблице.</summary>
		private const int MaxNearestLines = 5;

		private readonly IContainer components = null;
		private readonly TableLayoutPanel _layout = new TableLayoutPanel();
		private readonly Label _lblFile = NewLabel("Файл не выбран.");
		private readonly TextBox _txtProblems = new TextBox();
		private readonly Label _lblFirm = NewLabel("");
		private readonly Button _btnFirm = NewButton("Выбрать");
		private readonly ComboBox _cmbPaymentType = new ComboBox();
		private readonly DataGridView _stations = NewGrid(true);
		private readonly DataGridView _rollers = NewGrid(true);
		private readonly Label _lblMissing = NewLabel("");
		private readonly DataGridView _plans = NewGrid(false);
		private readonly Label _lblNearest = NewLabel("");
		private readonly RadioButton _rbNearest = NewRadio("Ставить в ближайшее окно");
		private readonly RadioButton _rbSkip = NewRadio("Пропустить эти выпуски");
		private readonly FlowLayoutPanel _pnlNearest = NewFlow(FlowDirection.TopDown);
		private readonly Label _lblRefusals = NewLabel(RefusalsTitle);
		private readonly DataGridView _refusals = NewGrid(false);
		private readonly Label _lblCreateMissing = NewLabel("");
		private readonly Button _btnCreate = NewButton("Создать");

		private MediaPlanImport _import;
		private MediaPlanImport.Plan _plan;

		/// <summary>Форма заполняется программно: события списков — не выбор пользователя.</summary>
		private bool _filling;

		public MediaPlanImportForm()
		{
			InitializeComponent();
			ShowImport();
		}

		/// <summary>Созданный макет; null — ничего не создано.</summary>
		public ActionOnMassmedia Action { get; private set; }

		protected override void Dispose(bool disposing)
		{
			if (disposing && components != null) components.Dispose();
			base.Dispose(disposing);
		}

		// ---------- Выбор пользователя ----------

		private void SelectFile(object sender, EventArgs e)
		{
			using (OpenFileDialog dialog = new OpenFileDialog { Filter = "Excel (*.xlsx)|*.xlsx" })
			{
				if (dialog.ShowDialog(this) != DialogResult.OK)
					return;
				Run(() =>
				{
					_import = null;
					_plan = null;
					_lblFile.Text = dialog.FileName;
					// Файл может быть открыт в Excel — читаем, не мешая ему.
					using (FileStream stream = new FileStream(dialog.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
						_import = MediaPlanImport.Load(stream);
					_plan = _import.BuildPlan();
				});
				ShowImport();
			}
		}

		private void SelectFirm(object sender, EventArgs e)
		{
			using (SelectionForm selector = new SelectionForm(EntityManager.GetEntity((int)Entities.Firm), _import.Firms.DefaultView, "Фирма-заказчик"))
			{
				if (selector.ShowDialog(this) != DialogResult.OK || selector.SelectedObject == null)
					return;
				string id = selector.SelectedObject.IDs[0].ToString();
				Change(() => _import.SetFirm(_import.Firms.Rows.Cast<DataRow>()
					.First(r => r[Firm.ParamNames.FirmId].ToString() == id)), false);
			}
		}

		private void PaymentTypeChanged(object sender, EventArgs e)
		{
			if (!_filling)
				Change(() => _import.PaymentTypeId = IdOf(_cmbPaymentType.SelectedValue), false);
		}

		private void StationCellChanged(object sender, DataGridViewCellEventArgs e)
		{
			if (_filling || e.RowIndex < 0)
				return;
			MediaPlanImport.Station station = (MediaPlanImport.Station)_stations.Rows[e.RowIndex].Tag;
			int? id = IdOf(_stations[e.ColumnIndex, e.RowIndex].Value);
			if (e.ColumnIndex == 1)
				Change(() => station.Set(_import.StationRows.Rows.Cast<DataRow>()
					.FirstOrDefault(r => Convert.ToInt32(r[Massmedia.ParamNames.MassmediaId]) == id)));
			else if (e.ColumnIndex == 2)
				Change(() => station.AgencyId = id, false);
		}

		private void RollerCellChanged(object sender, DataGridViewCellEventArgs e)
		{
			// На подбор окон ролик не влияет: длительность та же.
			if (!_filling && e.RowIndex >= 0 && e.ColumnIndex == 3)
				((MediaPlanImport.RollerChoice)_rollers.Rows[e.RowIndex].Tag).RollerId = IdOf(_rollers[3, e.RowIndex].Value);
		}

		private void NearestChanged(object sender, EventArgs e)
		{
			if (!_filling && ((RadioButton)sender).Checked)
				Change(() => _import.TakeNearest = sender == _rbNearest);
		}

		/// <summary>Правка выбора и сразу подбор окон.</summary>
		/// <param name="replan">false — выбор на окна и стоимость не влияет: готовый расчёт остаётся.</param>
		private void Change(System.Action change, bool replan = true)
		{
			if (replan)
				_plan = null;
			Run(() =>
			{
				change();
				if (_plan == null)
					_plan = _import.BuildPlan();
			});
			// Список в ячейке ещё закрывается: перестраивать таблицу можно только после его события.
			BeginInvoke(new System.Action(ShowImport));
		}

		private void Create(object sender, EventArgs e)
		{
			MediaPlanImport.Result result = null;
			_btnCreate.Enabled = false;
			Run(() => result = _import.Create(_plan));
			_btnCreate.Enabled = true;
			// Ошибка — откат, не записано ничего: можно поправить и повторить.
			if (result == null)
				return;
			if (result.Refusals.Count > 0)
				ShowRefusals(result);
			if (result.Action == null)
				return;
			Action = result.Action;
			DialogResult = DialogResult.OK;
		}

		private void Run(System.Action work)
		{
			try
			{
				Cursor.Current = Cursors.WaitCursor;
				work();
			}
			catch (MediaPlanFormatException ex)
			{
				UserMessage.ShowExclamation(ex.Message);
			}
			catch (Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
			finally
			{
				Cursor.Current = Cursors.Default;
			}
		}

		// ---------- Показ ----------

		private void ShowImport()
		{
			if (IsDisposed)
				return;
			_filling = true;
			SuspendLayout();
			try
			{
				bool loaded = _import != null;
				_txtProblems.Visible = loaded && _import.File.Problems.Count > 0;
				_txtProblems.Text = loaded
					? "В файле прочитано не всё:" + Environment.NewLine + string.Join(Environment.NewLine, _import.File.Problems)
					: "";

				_btnFirm.Enabled = _cmbPaymentType.Enabled = loaded;
				_btnFirm.Text = loaded && _import.Firm != null ? "Изменить" : "Выбрать";
				_lblFirm.Text = !loaded ? ""
					: _import.Firm != null ? MediaPlanImport.OrganizationName(_import.Firm)
					: "не выбрана, в файле: " + _import.FirmText;

				Fill(_cmbPaymentType, loaded ? _import.PaymentTypes.Rows.Cast<DataRow>() : new DataRow[0],
					r => Choice(r["id"], r["name"]), loaded ? _import.PaymentTypeId : null);
				ShowStations();
				ShowRollers();
				ShowPlan();
			}
			finally
			{
				ResumeLayout(true);
				_filling = false;
			}
		}

		private void ShowStations()
		{
			_stations.Rows.Clear();
			if (_import == null)
				return;
			foreach (MediaPlanImport.Station station in _import.Stations)
			{
				DataGridViewRow row = _stations.Rows[_stations.Rows.Add((station.Text + " " + station.Territory).Trim())];
				row.Tag = station;
				Fill((DataGridViewComboBoxCell)row.Cells[1], NotSelected,
					station.Candidates.Select(r => Choice(r[Massmedia.ParamNames.MassmediaId], MediaPlanImport.Station.Label(r))), station.MassmediaId);
				Fill((DataGridViewComboBoxCell)row.Cells[2], NotSelected + " (в файле: " + station.AgencyText + ")",
					station.Agencies == null ? new KeyValuePair<int, string>[0]
						: station.Agencies.Rows.Cast<DataRow>().Select(r => Choice(r[Agency.ParamNames.AgencyId], r["name"])), station.AgencyId);
				row.Cells[2].ReadOnly = station.Agencies == null;
				row.Cells[3].Value = station.Issues;
			}
		}

		private void ShowRollers()
		{
			_rollers.Rows.Clear();
			if (_import == null)
				return;
			foreach (MediaPlanImport.RollerChoice roller in _import.Rollers)
			{
				DataGridViewRow row = _rollers.Rows[_rollers.Rows.Add(roller.Name, roller.DurationText, roller.Issues)];
				row.Tag = roller;
				Fill((DataGridViewComboBoxCell)row.Cells[3], roller.NewLabel,
					roller.Candidates.Select(r => Choice(r[Roller.ParamNames.RollerId], MediaPlanImport.RollerLabel(r))), roller.RollerId);
			}
		}

		private void ShowPlan()
		{
			_plans.Rows.Clear();
			_refusals.Rows.Clear();
			if (_plan != null)
			{
				foreach (MediaPlanImport.StationPlan station in _plan.Stations)
				{
					DataGridViewRow row = _plans.Rows[_plans.Rows.Add(station.Name, station.Issues, station.Placed,
						station.TariffPrice.ToString("c"), station.FilePrice)];
					if (station.Placed < station.Issues)
						row.Cells[2].Style.ForeColor = Color.Firebrick;
				}
				FillRefusals(_refusals, _plan.Refusals);
			}
			bool nearest = _plan != null && _plan.Nearest.Count > 0;
			_pnlNearest.Visible = nearest;
			_lblNearest.Text = nearest
				? "Точного окна нет, ближайшее по времени:\n" + string.Join("\n", _plan.Nearest.Take(MaxNearestLines))
					+ (_plan.Nearest.Count > MaxNearestLines ? "\n… и ещё " + (_plan.Nearest.Count - MaxNearestLines) : "")
				: "";
			_rbNearest.Checked = _import?.TakeNearest == true;
			_rbSkip.Checked = _import?.TakeNearest == false;
			string missing = _import?.Missing();
			_lblMissing.Visible = _plan == null && missing != null;
			_lblMissing.Text = missing;
			_lblCreateMissing.Text = _plan == null ? "" : missing;
			_lblRefusals.Text = _plan == null ? RefusalsTitle
				: string.Format(RefusalsTitle + ": {0} из {1}", _plan.Refusals.Count, _plan.Issues);
			_btnCreate.Enabled = _plan != null && missing == null && _plan.Placed > 0 && (!nearest || _import.TakeNearest != null);
		}

		private static void FillRefusals(DataGridView grid, IEnumerable<MediaPlanImport.Refusal> refusals)
		{
			// Отказов бывают тысячи: строки добавляются разом, высота считается только у видимых.
			grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells;
			grid.Rows.AddRange(refusals.Select(refusal =>
			{
				DataGridViewRow row = new DataGridViewRow();
				row.CreateCells(grid, refusal.Station, refusal.When, refusal.Reason);
				return row;
			}).ToArray());
		}

		/// <summary>Отказы базы при записи: заголовок — счётчики, как у остальных массовых операций.</summary>
		private void ShowRefusals(MediaPlanImport.Result result)
		{
			using (Form form = new Form())
			{
				DataGridView grid = NewGrid(false);
				AddRefusalColumns(grid);
				FillRefusals(grid, result.Refusals);
				Button close = NewButton("Закрыть");
				close.DialogResult = DialogResult.Cancel;
				FlowLayoutPanel buttons = NewFlow(FlowDirection.RightToLeft);
				buttons.Dock = DockStyle.Bottom;
				buttons.Controls.Add(close);
				form.Font = Font;
				form.Text = string.Format("Поставлено выпусков: {0}, не поставлено: {1}", result.Placed, result.Refusals.Count);
				form.ClientSize = new Size(ClientSize.Width * 3 / 4, ClientSize.Height / 2);
				form.StartPosition = FormStartPosition.CenterParent;
				form.ShowIcon = form.ShowInTaskbar = form.MinimizeBox = false;
				form.CancelButton = close;
				form.Controls.Add(grid);
				form.Controls.Add(buttons);
				form.ShowDialog(this);
			}
		}

		// ---------- Списки ----------

		private static KeyValuePair<int, string> Choice(object id, object name) =>
			new KeyValuePair<int, string>(Convert.ToInt32(id), Convert.ToString(name));

		/// <summary>0 — строка «не выбрано».</summary>
		private static int? IdOf(object value) => value is int id && id != 0 ? id : (int?)null;

		private static void Fill(ComboBox combo, IEnumerable<DataRow> rows, Func<DataRow, KeyValuePair<int, string>> choice, int? selected)
		{
			combo.DisplayMember = "Value";
			combo.ValueMember = "Key";
			combo.DataSource = new[] { Choice(0, NotSelected) }.Concat(rows.Select(choice)).ToList();
			combo.SelectedValue = selected ?? 0;
		}

		private static void Fill(DataGridViewComboBoxCell cell, string empty, IEnumerable<KeyValuePair<int, string>> choices, int? selected)
		{
			cell.DisplayMember = "Value";
			cell.ValueMember = "Key";
			cell.DataSource = new[] { Choice(0, empty) }.Concat(choices).ToList();
			cell.Value = selected ?? 0;
		}

		// ---------- Раскладка ----------

		private static Label NewLabel(string text) =>
			new Label { AutoSize = true, Text = text, Margin = new Padding(3, 8, 3, 4), UseMnemonic = false };

		private static Button NewButton(string text) =>
			new Button { Text = text, Size = new Size(100, 33), Margin = new Padding(3, 4, 3, 4), FlatStyle = FlatStyle.System };

		private static RadioButton NewRadio(string text) => new RadioButton { AutoSize = true, Text = text };

		private static FlowLayoutPanel NewFlow(FlowDirection direction) => new FlowLayoutPanel
		{
			AutoSize = true,
			AutoSizeMode = AutoSizeMode.GrowAndShrink,
			Dock = DockStyle.Fill,
			FlowDirection = direction,
			Margin = new Padding(0),
			WrapContents = direction != FlowDirection.TopDown,
		};

		private static DataGridView NewGrid(bool editable) => new DataGridView
		{
			AllowUserToAddRows = false,
			AllowUserToDeleteRows = false,
			AllowUserToResizeRows = false,
			AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
			AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
			BackgroundColor = SystemColors.Window,
			ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
			Dock = DockStyle.Fill,
			EditMode = DataGridViewEditMode.EditOnEnter,
			ReadOnly = !editable,
			RowHeadersVisible = false,
			SelectionMode = editable ? DataGridViewSelectionMode.CellSelect : DataGridViewSelectionMode.FullRowSelect,
		};

		private static void AddColumn(DataGridView grid, string title, float weight, bool number = false, bool choice = false)
		{
			DataGridViewColumn column = choice ? new DataGridViewComboBoxColumn { FlatStyle = FlatStyle.Flat } : (DataGridViewColumn)new DataGridViewTextBoxColumn();
			column.HeaderText = title;
			column.FillWeight = weight;
			column.ReadOnly = !choice;
			column.SortMode = DataGridViewColumnSortMode.NotSortable;
			column.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
			if (number)
				column.DefaultCellStyle.Alignment = column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
			grid.Columns.Add(column);
		}

		private static void AddRefusalColumns(DataGridView grid)
		{
			AddColumn(grid, "Радиостанция", 30);
			AddColumn(grid, "Выпуск", 25);
			AddColumn(grid, "Причина", 45);
		}

		private void AddRow(Control control, RowStyle style)
		{
			_layout.RowStyles.Add(style);
			_layout.Controls.Add(control, 0, _layout.RowCount++);
		}

		private void AddTitle(Label title)
		{
			title.Font = new Font(Font, FontStyle.Bold);
			AddRow(title, new RowStyle());
		}

		private void InitializeComponent()
		{
			SuspendLayout();
			_layout.SuspendLayout();

			Button btnFile = NewButton("Выбрать файл");
			btnFile.AutoSize = true;
			btnFile.Click += SelectFile;
			FlowLayoutPanel file = NewFlow(FlowDirection.LeftToRight);
			file.Controls.AddRange(new Control[] { btnFile, _lblFile });

			_txtProblems.Dock = DockStyle.Fill;
			_txtProblems.Multiline = true;
			_txtProblems.ReadOnly = true;
			_txtProblems.ScrollBars = ScrollBars.Vertical;
			_txtProblems.BackColor = Color.LemonChiffon;
			_txtProblems.Height = 110;

			_btnFirm.Click += SelectFirm;
			_cmbPaymentType.DropDownStyle = ComboBoxStyle.DropDownList;
			_cmbPaymentType.Width = 220;
			_cmbPaymentType.Margin = new Padding(3, 5, 3, 4);
			_cmbPaymentType.SelectedValueChanged += PaymentTypeChanged;
			FlowLayoutPanel head = NewFlow(FlowDirection.LeftToRight);
			head.Controls.AddRange(new Control[] { NewLabel("Тип оплаты:"), _cmbPaymentType, NewLabel("Фирма-заказчик:"), _btnFirm, _lblFirm });

			AddColumn(_stations, "Радиостанция в файле", 27);
			AddColumn(_stations, "Радиостанция", 30, choice: true);
			AddColumn(_stations, "Агентство", 33, choice: true);
			AddColumn(_stations, "Выпусков", 10, number: true);
			AddColumn(_rollers, "Ролик в файле", 38);
			AddColumn(_rollers, "Длительность", 12, number: true);
			AddColumn(_rollers, "Выпусков", 10, number: true);
			AddColumn(_rollers, "Рекламный ролик", 40, choice: true);
			AddColumn(_plans, "Радиостанция", 24);
			AddColumn(_plans, "Выпусков в файле", 12, number: true);
			AddColumn(_plans, "Загрузится", 11, number: true);
			AddColumn(_plans, "Стоимость по нашим тарифам", 17, number: true);
			AddColumn(_plans, "Стоимость в файле", 36);
			AddRefusalColumns(_refusals);
			foreach (DataGridView grid in new[] { _stations, _rollers })
			{
				DataGridView source = grid;
				// Выбор в списке действует сразу, а не после ухода из ячейки.
				source.CurrentCellDirtyStateChanged += (s, e) =>
				{
					if (source.IsCurrentCellDirty)
						source.CommitEdit(DataGridViewDataErrorContexts.Commit);
				};
			}
			_stations.CellValueChanged += StationCellChanged;
			_rollers.CellValueChanged += RollerCellChanged;

			_rbNearest.CheckedChanged += NearestChanged;
			_rbSkip.CheckedChanged += NearestChanged;
			_pnlNearest.Controls.AddRange(new Control[] { _lblNearest, _rbNearest, _rbSkip });

			Button btnCancel = NewButton("Отмена");
			btnCancel.DialogResult = DialogResult.Cancel;
			_btnCreate.Click += Create;
			FlowLayoutPanel buttons = NewFlow(FlowDirection.RightToLeft);
			buttons.Controls.AddRange(new Control[] { btnCancel, _btnCreate, _lblCreateMissing });

			_layout.Dock = DockStyle.Fill;
			_layout.Padding = new Padding(9);
			_layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
			_layout.RowCount = 0;
			Font = new Font("Segoe UI Variable Display", 9F, FontStyle.Regular, GraphicsUnit.Point, 204);
			AddRow(file, new RowStyle());
			AddRow(_txtProblems, new RowStyle());
			AddRow(head, new RowStyle());
			AddTitle(NewLabel("Радиостанции"));
			AddRow(_stations, new RowStyle(SizeType.Percent, 27F));
			AddTitle(NewLabel("Ролики"));
			AddRow(_rollers, new RowStyle(SizeType.Percent, 20F));
			AddTitle(NewLabel("Предварительный расчёт"));
			AddRow(_lblMissing, new RowStyle());
			AddRow(_plans, new RowStyle(SizeType.Percent, 25F));
			AddRow(_pnlNearest, new RowStyle());
			AddTitle(_lblRefusals);
			AddRow(_refusals, new RowStyle(SizeType.Percent, 28F));
			AddRow(buttons, new RowStyle());

			AutoScaleDimensions = new SizeF(10F, 24F);
			AutoScaleMode = AutoScaleMode.Font;
			CancelButton = btnCancel;
			ClientSize = new Size(1500, 950);
			Controls.Add(_layout);
			MinimizeBox = false;
			MinimumSize = new Size(1000, 800);
			Name = "MediaPlanImportForm";
			ShowIcon = false;
			ShowInTaskbar = false;
			StartPosition = FormStartPosition.CenterParent;
			Text = "Загрузить график размещения";
			_layout.ResumeLayout(false);
			ResumeLayout(false);
		}
	}
}

using FogSoft.WinForm.Classes;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using FogSoft.WinForm.Forms;

namespace FogSoft.WinForm.Controls
{
    public partial class SmartGrid : UserControl, IObjectControl
    {
        #region Events ----------------------------------------
        public event EmptyDelegate RefreshAll;
        public event EmptyDelegate DblClick;
        public event ObjectDelegate ObjectDeleted;
        public event ObjectsDelegate ObjectsDeleted;
        public event ObjectDelegate ObjectChanged;
        public event ObjectDelegate ObjectSelected;
        public event ObjectDelegate ObjectCreated;
        public event ContainerDelegate ContainerRefreshed;
        public event ColumnSelectedDelegate ColumnSelected;
        public event ObjectCheckedDelegate ObjectChecked;
        public event ObjectParentChange EntityParentChanged;
        public event EventHandler<int> RecordCountChanged;
        #endregion

        #region Members ---------------------------------------

        private BindingManagerBase bm;
        private PresentationObject selectedObject;
        private Entity entity;
        private InterfaceObjects interfaceObject = InterfaceObjects.SimpleJournal;
        private RelationScenario relationScenario;
        private bool isMenuEnabled = true;
        private bool checkboxes = false;
        private bool showMultiselectColumn = true;
        private bool showRowNumbers = false;
        private DataGridViewColumn currentColumn;
        private List<PresentationObject> added2Checked, removedFromChecked;
        private SmartGrid dependantGrid;
        private bool _suppressAdjustColumnsWidth = false;
        #endregion

        private const string QuickSearchText = "Поиск по полю";
        public const string COL_IsSelected = "isObjectSelected";
        private const string COL_RowNumber = "smartGridRowNumber";
        private const string ROW_STYLE = "row_style";

        /// <summary>
        /// Фон строки row_style = 'united' — объединённые тарифы (TariffUnion). Тот же цвет у ячеек
        /// объединённых тарифов в трафик-менеджменте (TrafficGrid.MarkCellAsUnited).
        /// </summary>
        public static readonly Color UnitedBackColor = Color.FromArgb(217, 242, 208);

        private const string MASS_DELETE_ERROR_ENTITY_PK = "__id";
        private const string MASS_DELETE_ERROR_NAME = "name";
        private const string MASS_DELETE_ERROR_TEXT = "error";
        private const int MASS_DELETE_ERROR_ENTITY_ID = -5001;
        private static readonly string[] ObjectNameCandidates = { Constants.Parameters.Name, "title", "caption" };

        public SmartGrid()
        {
            InitializeComponent();
            dataGrid.AutoGenerateColumns = false;
            dataGrid.ColumnWidthChanged += (s, e) => RepositionCheckBoxHeader();
            // Высота заголовков подстраивается сама (AutoSize): до раскладки формы заголовки узких
            // колонок переносятся и шапка выше — без этого чекбокс «все» остаётся по центру старой
            // высоты и наезжает на первую строку.
            dataGrid.ColumnHeadersHeightChanged += (s, e) => RepositionCheckBoxHeader();
            dataGrid.Scroll += (s, e) => RepositionCheckBoxHeader();
            dataGrid.Sorted += (s, e) => RepositionCheckBoxHeader();
            dataGrid.ColumnHeaderMouseClick += (s, e) =>
            {
                BeginInvoke(new Action(() => RepositionCheckBoxHeader()));
            };
            dataGrid.DataBindingComplete += (s, e) =>
            {
                foreach (DataGridViewColumn col in dataGrid.Columns)
                {
                    if (col.Width > 400)
                    {
                        col.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
                        col.Width = 400;
                    }
                }
            };
            // dataGrid.RowStateChanged -= убрана подписка
            dataGrid.CellContentClick += DataGrid_CellContentClick;
            dataGrid.KeyDown += DataGrid_KeyDown;
            dataGrid.CellFormatting += DataGrid_RowNumberCellFormatting;
            dataGrid.CellFormatting += DataGrid_DateTimeCellFormatting;
            dataGrid.CellToolTipTextNeeded += DataGrid_SignalCellToolTip;
        }

        /// <summary>Подсказка к кружку колонки-светофора (<see cref="SignalColumn"/>): колонка «имя+Hint» того же результата.</summary>
        private void DataGrid_SignalCellToolTip(object sender, DataGridViewCellToolTipTextNeededEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            DataGridViewColumn column = dataGrid.Columns[e.ColumnIndex];
            if (!(column.CellTemplate is DataGridViewSignalCell)) return;
            if (!(dataGrid.Rows[e.RowIndex].DataBoundItem is DataRowView rowView)) return;

            string hintColumn = SignalColumn.HintColumn(column.DataPropertyName);
            if (rowView.Row.Table.Columns.Contains(hintColumn) && rowView.Row[hintColumn] != DBNull.Value)
                e.ToolTipText = rowView.Row[hintColumn].ToString();
        }

        private void DataGrid_RowNumberCellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (!showRowNumbers) return;
            if (!dataGrid.Columns.Contains(COL_RowNumber)) return;
            if (e.ColumnIndex != dataGrid.Columns[COL_RowNumber].Index) return;

            e.Value = GetRowNumberText(e.RowIndex);
            e.FormattingApplied = true;
        }

        /// <summary>
        /// Дата со временем — час двумя цифрами («09:30», не «9:30»): без формата грид берёт короткое
        /// время культуры «H:mm», и при выравнивании дат вправо строки с часом до 10 съезжают.
        /// Полночь — «00:00», если в колонке есть другое время (выпуски окна 00:00), иначе только дата:
        /// решает колонка целиком (<see cref="ColumnHasTime"/>). Явный формат колонки не трогаем.
        /// </summary>
        private void DataGrid_DateTimeCellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.FormattingApplied || !(e.Value is DateTime date)) return;
            if (!string.IsNullOrEmpty(e.CellStyle.Format)) return;
            if (date.TimeOfDay == TimeSpan.Zero && !ColumnHasTime(dataGrid.Columns[e.ColumnIndex].DataPropertyName)) return;

            e.Value = date.ToString(System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern + " HH:mm");
            e.FormattingApplied = true;
        }

        // Колонки дат текущего источника: есть ли в колонке время. Считается один раз при первом показе
        // полуночи, дальше поддерживается по изменениям строк — без обхода таблицы на каждую ячейку.
        private readonly Dictionary<string, bool> timeColumns = new Dictionary<string, bool>();
        private DataView timeColumnsView;

        private bool ColumnHasTime(string columnName)
        {
            if (timeColumnsView == null || string.IsNullOrEmpty(columnName)) return false;
            if (!timeColumns.TryGetValue(columnName, out bool hasTime))
                timeColumns[columnName] = hasTime = DateTimeUtils.HasTimeOfDay(timeColumnsView.Table, columnName);
            return hasTime;
        }

        /// <summary>Подписываться до привязки грида: автоподбор ширины при добавлении строки форматирует ячейки.</summary>
        private void TrackTimeColumns(DataView view)
        {
            if (timeColumnsView != null) timeColumnsView.ListChanged -= TimeColumnsView_ListChanged;
            timeColumns.Clear();
            timeColumnsView = view;
            if (timeColumnsView != null) timeColumnsView.ListChanged += TimeColumnsView_ListChanged;
        }

        private void TimeColumnsView_ListChanged(object sender, ListChangedEventArgs e)
        {
            if (e.ListChangedType == ListChangedType.Reset)
            {
                timeColumns.Clear();
                return;
            }
            // ItemMoved — правка значения в колонке сортировки: строка переехала.
            if (e.ListChangedType != ListChangedType.ItemAdded && e.ListChangedType != ListChangedType.ItemChanged
                && e.ListChangedType != ListChangedType.ItemMoved) return;
            if (e.NewIndex < 0 || e.NewIndex >= timeColumnsView.Count) return;

            DataRowView row = timeColumnsView[e.NewIndex];
            foreach (string columnName in timeColumns.Where(c => !c.Value).Select(c => c.Key).ToList())
            {
                if (!timeColumnsView.Table.Columns.Contains(columnName) || !DateTimeUtils.HasTimeOfDay(row[columnName])) continue;
                timeColumns[columnName] = true;
                dataGrid.Invalidate(); // полночь в уже показанных строках — теперь «00:00»
                // Ручная ширина (AdjustColumnsWidthExt после первой строки) посчитана по дате без времени.
                foreach (DataGridViewColumn column in dataGrid.Columns)
                    if (column.DataPropertyName == columnName && column.InheritedAutoSizeMode == DataGridViewAutoSizeColumnMode.None)
                        dataGrid.AutoResizeColumn(column.Index, DataGridViewAutoSizeColumnMode.AllCells);
            }
        }

        private string GetRowNumberText(int rowIndex)
        {
            if (string.IsNullOrEmpty(RowNumberSource))
                return (rowIndex + 1).ToString();

            DataView view = dataGrid.DataSource as DataView;
            if (view == null || rowIndex < 0 || rowIndex >= view.Count) return string.Empty;
            if (!view.Table.Columns.Contains(RowNumberSource)) return string.Empty;

            object value = view[rowIndex][RowNumberSource];
            return value == DBNull.Value ? string.Empty : value.ToString();
        }

        public new bool Enabled
        {
            get { return base.Enabled; }
            set
            {
                base.Enabled = value;
                dataGrid.ForeColor = value ? SystemColors.ControlText : SystemColors.GrayText;
            }
        }

        public bool QuickSearchVisible
        {
            get { return panelSearch.Visible; }
            set { panelSearch.Visible = value; }
        }

        public string Caption
        {
            get { return lblCaption.Text; }
            set { lblCaption.Text = value; }
        }

        public bool CaptionVisible
        {
            get { return lblCaption.Visible; }
            set { lblCaption.Visible = value; }
        }

        public bool CheckBoxes
        {
            get { return checkboxes; }
            set { checkboxes = value; }
        }

        public bool ShowMultiselectColumn
        {
            get { return showMultiselectColumn; }
            set { showMultiselectColumn = value; }
        }

        public bool ShowRowNumbers
        {
            get { return showRowNumbers; }
            set { showRowNumbers = value; }
        }

        /// <summary>
        /// Имя колонки источника данных, откуда брать номер для колонки "№". Пусто (по
        /// умолчанию) - номер позиционный, 1..N. Задаётся, когда номера приходят снаружи и
        /// в этом гриде показан лишь их поднабор (например, чек-лист замены роликов в веере
        /// показывает номера из списка "Ролики"). Колонка "№" тогда привязана к этому полю и
        /// сортируется как обычная, а сортировка остальных колонок не отключается — номера
        /// ездят вместе со строкой. Задавать до присвоения DataSource.
        /// </summary>
        [Browsable(false)]
        public string RowNumberSource { get; set; }

        [Browsable(false)]
        public int ItemsCount
        {
            get { return (bm == null) ? 0 : bm.Count; }
        }

        [Browsable(false)]
        public Entity Entity
        {
            get { return entity; }
            set
            {
                SelectedObject = null;
                if (value == null) return;
                entity = value;
                ApplyMultiSelect();
            }
        }

        [Browsable(false)]
        public SmartGrid DependantGrid
        {
            get { return dependantGrid; }
            set
            {
                dependantGrid = value;
                if (dependantGrid != null)
                    dependantGrid.ObjectDeleted += DependantGrid_ObjectDeleted;
            }
        }

        [DefaultValue((int)InterfaceObjects.SimpleJournal)]
        public InterfaceObjects InterfaceObject
        {
            get { return interfaceObject; }
            set { interfaceObject = value; }
        }

        [Browsable(false)]
        public RelationScenario RelationScenario
        {
            set { relationScenario = value; }
        }

        [Browsable(false)]
        public DataGridView InternalGrid
        {
            get { return dataGrid; }
        }

        public bool MenuEnabled
        {
            get { return isMenuEnabled; }
            set { isMenuEnabled = value; }
        }

        [Browsable(false)]
        public List<PresentationObject> Added2Checked
        {
            get { return added2Checked; }
        }

        [Browsable(false)]
        public List<PresentationObject> RemovedFromChecked
        {
            get { return removedFromChecked; }
        }

        [Browsable(false)]
        public DataView DataSource
        {
            get { return dataGrid.DataSource as DataView; }
            set
            {
                // Признак первой загрузки: до этого источника данных не было.
                // В этом случае COL_IsSelected, пришедший с сервера, нужно сохранить.
                bool isFirstLoad = (dataGrid.DataSource == null);   // ← ДОБАВЛЕНО

                // Сохраняем PK чекнутых объектов ДО Clear()
                HashSet<string> checkedKeys = SaveCheckedKeys();
                List<ColumnLayout> columnLayouts = SaveColumnLayouts();

                Clear();
                // AdjustColumnsWidthExt (его зовёт и AddRow) переводит весь грид на ручные ширины
                // (None) и шапку в 60 px — раскладка для колонок, что были тогда. Новые колонки
                // унаследовали бы None и ширину по умолчанию 100 px: после добавления объекта в
                // дереве все следующие списки разъезжались. Поэтому — снова автоподбор, как в
                // дизайнере; ручные ширины тех же колонок вернёт RestoreColumnLayouts.
                dataGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells;
                dataGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
                if (value == null) return;
                TrackTimeColumns(value);

                if (entity != null)
                {
                    if (checkboxes && !value.Table.Columns.Contains(COL_IsSelected))
                    {
                        DataColumn checkColumn = new DataColumn(COL_IsSelected, typeof(bool));
                        checkColumn.DefaultValue = false;
                        value.Table.Columns.Add(checkColumn);
                    }
                    else if (checkboxes && value.Table.Columns.Contains(COL_IsSelected))
                    {
                        // Таблица переиспользуется — сбрасываем старые значения чекбоксов.
                        // Но при первой загрузке сервер мог прислать уже отмеченные строки —
                        // их трогать не нужно, checkedKeys всё равно пуст.
                        if (!isFirstLoad)                           // ← ДОБАВЛЕНО
                        {
                            foreach (DataRow row in value.Table.Rows)
                                row[COL_IsSelected] = false;
                        }
                    }

                    SetTablePKColumn(value.Table);
                    SetColumnHeaders(value.Table.Columns);
                    dataGrid.DataSource = value;

                    bm = BindingContext[dataGrid.DataSource];
                    bm.PositionChanged += new EventHandler(Bm_PositionChanged);
                    if (selectedObject != null)
                        SelectedObject = selectedObject;
                    if (checkboxes && showMultiselectColumn)
                        AddCheckBox2ColumnHeader();

                    // Восстанавливаем чекбоксы по сохранённым PK
                    if (checkboxes && checkedKeys.Count > 0)
                        RestoreCheckedKeys(value.Table, checkedKeys);

                    RefreshDependantGrid();
                    FireObjectSelected();
                }
                else
                {
                    dataGrid.AutoGenerateColumns = true;
                    dataGrid.DataSource = value;
                }
                RestoreColumnLayouts(columnLayouts);
                if (dataGrid.Columns.Count > 0)
                {
                    currentColumn = InitialSearchColumn(value) ?? CheckCurrentColumnData(dataGrid.Columns[0]);
                    if (currentColumn != null)
                    {
                        txQuickSearch.ReadOnly = false;
                        SelectObject();
                    }
                }
                HighlightRows();
            }
        }

        [Browsable(false)]
        public string ColumnNameHighlight { get; set; }

        [Browsable(false)]
        [DefaultValue((int)ColorHighlight.Red)]
        public ColorHighlight ColorHighlight { get; set; }

        [Browsable(false)]
        public bool IsNeedHighlight { get; set; }

        [Browsable(false)]
        public bool IsHighlightInvertColor { get; set; }

        public void HighlightRows()
        {
            if (IsNeedHighlight && !string.IsNullOrEmpty(ColumnNameHighlight))
            {
                if (dataGrid.DataSource is DataView dataView && dataView.Count > 0)
                {
                    if (!dataView.Table.Columns.Contains(ColumnNameHighlight))
                    {
                        ColumnNameHighlight = null;
                        IsNeedHighlight = false;
                        return;
                    }

                    DataRow[] mins = dataView.Table.Select(string.Format("[{0}] is not null ", ColumnNameHighlight)
                        , string.Format("[{0}] asc ", ColumnNameHighlight));
                    DataRow[] maxs = dataView.Table.Select(string.Format("[{0}] is not null ", ColumnNameHighlight)
                        , string.Format("[{0}] desc ", ColumnNameHighlight));

                    object min = null;
                    object max = null;

                    if (mins.Length > 0)
                        min = mins[0][ColumnNameHighlight];

                    if (maxs.Length > 0)
                        max = maxs[0][ColumnNameHighlight];

                    if (StringUtil.IsDBNullOrNull(min) || StringUtil.IsDBNullOrNull(max))
                        return;

                    CurrencyManager manager = (CurrencyManager)bm;
                    DataView dv = (DataView)manager.List;
                    for (int i = 0; i < dv.Count; i++)
                    {
                        object o = dv[i][ColumnNameHighlight];

                        if (StringUtil.IsDBNullOrNull(o))
                            continue;

                        Color color = GetColor(o, min, max);
                        foreach (DataGridViewCell cell in dataGrid.Rows[i].Cells)
                        {
                            if (cell.Style.BackColor != Color.LightYellow) // This is quick search color
                                cell.Style.BackColor = color;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Get Palit Color by find percentage
        /// </summary>
        /// <param name="o"></param>
        /// <param name="min"></param>
        /// <param name="max"></param>
        /// <returns></returns>
        private Color GetColor(object o, object min, object max)
        {
            int colorVal;
            const int maxColor = 255;
            if (o is float)
            {
                float fMin = ParseHelper.GetFloatFromObject(min, float.MinValue);
                float fMax = ParseHelper.GetFloatFromObject(max, float.MaxValue);
                float val = ParseHelper.GetFloatFromObject(o, fMin);
                if (fMax - fMin == 0)
                    return Color.White;
                colorVal = 255 - (int)((float)maxColor * (val - fMin) / (fMax - fMin));
            }
            else if (o is decimal)
            {
                decimal dMin = ParseHelper.GetDecimalFromObject(min, decimal.MinValue);
                decimal dMax = ParseHelper.GetDecimalFromObject(max, decimal.MaxValue);
                decimal val = ParseHelper.GetDecimalFromObject(o, dMin);
                if (dMax - dMin == 0)
                    return Color.White;
                colorVal = 255 - (int)((decimal)maxColor * (val - dMin) / (dMax - dMin));
            }
            else if (o is int)
            {
                int iMin = ParseHelper.GetInt32FromObject(min, int.MinValue);
                int iMax = ParseHelper.GetInt32FromObject(max, int.MaxValue);
                int val = ParseHelper.GetInt32FromObject(o, iMin);
                if (iMax - iMin == 0)
                    return Color.White;
                colorVal = 255 - (int)((float)maxColor * ((float)val - (float)iMin) / ((float)iMax - (float)iMin));
            }
            else if (o is DateTime)
            {
                DateTime dMax = ParseHelper.GetDateTimeFromObject(max, DateTime.MaxValue);
                DateTime dMin = ParseHelper.GetDateTimeFromObject(min, DateTime.MinValue);
                DateTime val = ParseHelper.GetDateTimeFromObject(o, dMin);
                if ((dMax - dMin).TotalMinutes == 0)
                    return Color.White;
                colorVal = 255 - (int)((float)maxColor * (((float)(val - dMin).TotalMinutes)) / ((float)(dMax - dMin).TotalMinutes));
            }
            else if (o is double)
            {
                double dMax = ParseHelper.GetDoubleFromObject(max, double.MaxValue);
                double dMin = ParseHelper.GetDoubleFromObject(min, double.MinValue);
                double val = ParseHelper.GetDoubleFromObject(o, dMin);
                if (dMax - dMin == 0)
                    return Color.White;
                colorVal = 255 - (int)((double)maxColor * ((double)val - (double)dMin) / ((double)dMax - (double)dMin));
            }
            else
                throw new NotImplementedException();

            if (IsHighlightInvertColor)
                colorVal = 255 - colorVal;

            return Color.FromArgb(ColorHighlight != WinForm.Controls.ColorHighlight.Red ? colorVal : maxColor
                                  , ColorHighlight != WinForm.Controls.ColorHighlight.Green ? colorVal : maxColor
                                  , ColorHighlight != WinForm.Controls.ColorHighlight.Blue ? colorVal : maxColor);
        }

        /// <summary>
        /// Колонка быстрого поиска после загрузки — первая текстовая. QuickSearch ищет только по строковым
        /// колонкам: если первая числовая (номер фирмы, «№ Акции»), набор текста давал бы предупреждение
        /// SearchForTextColumnsOnlyWarning. Текстовых нет — null, тогда как раньше: первая колонка с данными.
        /// </summary>
        private DataGridViewColumn InitialSearchColumn(DataView view)
        {
            foreach (DataGridViewColumn column in dataGrid.Columns)
            {
                if (!column.Visible || string.IsNullOrEmpty(column.DataPropertyName))
                    continue;
                DataColumn dataColumn = view.Table.Columns[column.DataPropertyName];
                if (dataColumn != null && dataColumn.DataType == typeof(string))
                    return column;
            }
            return null;
        }

        private DataGridViewColumn CheckCurrentColumnData(DataGridViewColumn column)
        {
            if (column == null || string.IsNullOrEmpty(column.DataPropertyName))
            {
                if (currentColumn != null)
                    return currentColumn;

                if (dataGrid.Columns.Count <= 0)
                    return null;

                column = dataGrid.Columns[0];
                while (string.IsNullOrEmpty(column.DataPropertyName))
                {
                    int index = dataGrid.Columns.IndexOf(column);
                    if ((index + 1) < dataGrid.Columns.Count)
                        column = dataGrid.Columns[dataGrid.Columns.IndexOf(column) + 1];
                    else
                        return null;
                }
            }

            return column;
        }

        public void AdjustColumnsWidthExt(int maxAutoColumnWidth = 400)
        {
            if (dataGrid.Columns.Count == 0 || _suppressAdjustColumnsWidth)
                return;

            dataGrid.SuspendLayout();
            try
            {
                dataGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;

                dataGrid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
                dataGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.EnableResizing;
                dataGrid.ColumnHeadersHeight = 60;

                foreach (DataGridViewColumn col in dataGrid.Columns)
                {
                    col.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;

                    if (col is DataGridViewCheckBoxColumn)
                    {
                        col.Width = 50;
                        continue;
                    }

                    int headerWidth = GetWrappedHeaderPreferredWidth(col, dataGrid.ColumnHeadersHeight);
                    if (col is DataGridViewImageColumn)
                    {
                        if (string.IsNullOrWhiteSpace(col.HeaderText))
                        {
                            col.Width = 24;
                        }
                        else
                        {
                            col.AutoSizeMode = DataGridViewAutoSizeColumnMode.ColumnHeader;
                        }

                        continue;
                    }

                    int dataWidth = col.GetPreferredWidth(
                        DataGridViewAutoSizeColumnMode.DisplayedCellsExceptHeader,
                        true);



                    int width = Math.Max(dataWidth, headerWidth);

                    if (width > maxAutoColumnWidth)
                        width = maxAutoColumnWidth;

                    if (width < 50)
                        width = 50;

                    col.Width = width;
                }

                RepositionCheckBoxHeader();
            }
            finally
            {
                dataGrid.ResumeLayout();
            }
        }

        private static string NormalizeHeaderText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            text = text
                .Replace('\u00A0', ' ')
                .Replace('\t', ' ')
                .Replace("\r\n", " ")
                .Replace("\r", " ")
                .Replace("\n", " ");

            return Regex.Replace(text, @"\s+", " ").Trim();
        }

        private int GetWrappedHeaderPreferredWidth(DataGridViewColumn col, int headerHeight)
        {
            string text = NormalizeHeaderText(col.HeaderText);

            if (string.IsNullOrEmpty(text))
                return 20;

            Font font = dataGrid.ColumnHeadersDefaultCellStyle.Font ?? dataGrid.Font;

            const int padding = 18;

            int singleLineWidth = TextRenderer.MeasureText(
                text,
                font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine |
                TextFormatFlags.NoPadding
            ).Width + padding;

            // Если это одно слово, его нельзя нормально перенести.
            // Значит, возвращаем полную ширину одной строки.
            if (text.IndexOf(' ') < 0)
                return singleLineWidth;

            int maxTextHeight = Math.Max(20, headerHeight - 12);

            for (int width = 40; width <= 400; width += 5)
            {
                Size measuredSize = TextRenderer.MeasureText(
                    text,
                    font,
                    new Size(width, int.MaxValue),
                    TextFormatFlags.WordBreak |
                    TextFormatFlags.TextBoxControl |
                    TextFormatFlags.NoPadding
                );

                if (measuredSize.Height <= maxTextHeight)
                    return Math.Min(width + padding, singleLineWidth);
            }

            return Math.Min(singleLineWidth, 400);
        }

        public void AdjustColumnsWidth(int maxAutoColumnWidth = 400)
        {
            if (dataGrid.Columns.Count == 0)
                return;

            dataGrid.SuspendLayout();
            try
            {
                // Сначала сбрасываем режимы, чтобы можно было пересчитать заново
                foreach (DataGridViewColumn col in dataGrid.Columns)
                {
                    col.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
                }

                DataGridViewColumn fillColumn = null;

                foreach (DataGridViewColumn col in dataGrid.Columns)
                {
                    // Служебные колонки
                    if (col is DataGridViewCheckBoxColumn)
                    {
                        col.Width = 50;
                        continue;
                    }

                    if (col is DataGridViewImageColumn)
                    {
                        col.Width = 24;
                        continue;
                    }

                    // Для денежных / числовых / дат — под контент
                    if (col.ValueType == typeof(DateTime) ||
                        col.ValueType == typeof(decimal) ||
                        col.ValueType == typeof(double) ||
                        col.ValueType == typeof(float) ||
                        col.ValueType == typeof(int) ||
                        col.ValueType == typeof(long) ||
                        col.ValueType == typeof(short))
                    {
                        col.AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
                        continue;
                    }

                    // Строковые колонки:
                    // если это последняя "нормальная" колонка — растягиваем
                    fillColumn = col;
                    col.AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
                }

                // Ограничиваем слишком широкие колонки
                foreach (DataGridViewColumn col in dataGrid.Columns)
                {
                    if (col.AutoSizeMode == DataGridViewAutoSizeColumnMode.AllCells && col.Width > maxAutoColumnWidth)
                    {
                        col.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
                        col.Width = maxAutoColumnWidth;
                    }
                }

                // Последнюю подходящую текстовую колонку растягиваем
                if (fillColumn != null &&
                    !(fillColumn is DataGridViewCheckBoxColumn) &&
                    !(fillColumn is DataGridViewImageColumn))
                {
                    fillColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;

                    if (fillColumn.MinimumWidth < 120)
                        fillColumn.MinimumWidth = 120;
                }

                RepositionCheckBoxHeader();
            }
            finally
            {
                dataGrid.ResumeLayout();
            }
        }

        public PresentationObject SelectedObject
        {
            get
            {
                if (dataGrid.DataSource == null) return null;
                return CreateObject(CurrentRowView);
            }
            set
            {
                selectedObject = value;
                SelectObject();
            }
        }

        public void AddRow(PresentationObject presentationObject)
        {
            if (entity == null || !IsAllowedEntity(presentationObject.Entity)) return;

            bool gridHadRows = dataGrid.DataSource != null && dataGrid.RowCount > 0;

            if (dataGrid.DataSource == null)
            {
                DataSource = entity.LoadSingleObject(presentationObject).DefaultView;
                // если объект "фейковый", как выпуск веерного размещения, то из БД он не загрузится
                if (dataGrid.RowCount == 0) Globals.AddObject2DataTable(GridTable, presentationObject); ;
            }
            else
                Globals.AddObject2DataTable(GridTable, presentationObject);

            GridTable.AcceptChanges();
            // Ширины колонок считаем только при первом заполнении грида: пересчёт по всем колонкам
            // занимает ~1,2 с на каждое добавление строки и сбрасывает ручные ширины пользователя.
            if (!gridHadRows) AdjustColumnsWidthExt();
            SelectedObject = presentationObject;

            FireObjectCreated(presentationObject);
        }

        public void UpdateRow(PresentationObject presentationObject)
        {
            if (dataGrid.DataSource == null || !IsAllowedEntity(presentationObject.Entity)) return;

            try
            {
                Cursor = Cursors.WaitCursor;
                // recognize current object -----------------------------
                DataRow row = GridTable.Rows.Find(presentationObject.IDs);
                if (row != null)
                {
                    foreach (DataColumn column in row.Table.Columns)
                        row[column] = presentationObject[column.Caption] ?? DBNull.Value;
                }

                //GridTable.AcceptChanges();
                //SetColumnsWidth();
                FireObjectChanged(presentationObject);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private DataTable GridTable
        {
            get
            {
                DataView dataView = (DataView)dataGrid.DataSource;
                return dataView.Table;
            }
        }

        private bool IsAllowedEntity(Entity entityCandidate)
        {
            return entityCandidate.Equals(entity) ||
                   (entity.ParentId != null && ParseHelper.ParseToInt32(entityCandidate.ParentId.ToString()) == entity.Id);
        }

        public void DeleteRow(PresentationObject presentationObject, bool withFireEvent = true)
        {
            if (dataGrid.DataSource == null || !IsAllowedEntity(presentationObject.Entity)) return;

            // recognize current object -----------------------------
            if (GridTable.PrimaryKey.Length > 0)
            {
                DataRow row = GridTable.Rows.Find(presentationObject.IDs);
                if (row != null)
                {
                    dependantGrid?.Clear();

                    row.Delete();
                    if (added2Checked.Contains(presentationObject))
                        added2Checked.Remove(presentationObject);
                    GridTable.AcceptChanges();
                }
            }
            if (withFireEvent)
                ObjectDeleted?.Invoke(presentationObject);
        }

        public void CalculateColumnSummary()
        {
            if (!(dataGrid.DataSource is DataView dataView)) return;

            DataTable dataTable = dataView.Table;
            if (string.IsNullOrEmpty(dataView.Sort) || dataView.Sort.Length < 1)
                return;
            Match m = Regex.Match(dataView.Sort, @"\[.+\]");
            string columnName = m.Value.Substring(1, m.Value.Length - 2);
            object res = dataTable.Compute(string.Format("Sum([{0}])", columnName), null);
            UserMessage.ShowInformation(FormatColumnSummary(res, dataTable.Columns[columnName]));
        }

        private static string FormatColumnSummary(object summa, DataColumn tableColumn)
        {
            string res;

            if (tableColumn.DataType == typeof(decimal) || tableColumn.DataType == typeof(double))
            {
                res = decimal.Parse(summa.ToString()).ToString("N");
            }
            else
            {
                res = summa.ToString();
            }

            return string.Format("Сумма по колонке равна {0}", res);
        }

        public void Clear()
        {
            dataGrid.DataSource = null;
            TrackTimeColumns(null);
            dataGrid.Columns.Clear();
            lbQuickSearch.Text = QuickSearchText;
            ClearQuickSearch();
            currentColumn = null;
            txQuickSearch.ReadOnly = true;
            added2Checked = new List<PresentationObject>();
            removedFromChecked = new List<PresentationObject>();

            CheckBox headerBox = CheckboxHeader;
            if (headerBox != null) headerBox.Checked = false;
        }

        private CheckBox CheckboxHeader
        {
            get
            {
                Control[] res = dataGrid.Controls.Find("checkboxHeader", true);
                if (res.Length > 0) return (CheckBox)res[0];
                return null;
            }
        }

        private void ClearQuickSearch()
        {
            txQuickSearch.TextChanged -= TxQuickSearch_TextChanged;
            txQuickSearch.Text = string.Empty;
            txQuickSearch.BackColor = SystemColors.Window;
            txQuickSearch.TextChanged += TxQuickSearch_TextChanged;
        }

        private PresentationObject CreateObject(DataRowView drv)
        {
            if (drv == null) return null;

            PresentationObject presentationObject = ResolveEntityForSelectedRow(drv).CreateObject(drv.Row);
            if (presentationObject is IObjectContainer objectContainer)
            {
                if (relationScenario != null)
                    objectContainer.RelationScenario = relationScenario;
                else if (dependantGrid != null)
                    objectContainer.ChildEntity = dependantGrid.Entity;
            }
            return presentationObject;
        }

        private Entity ResolveEntityForSelectedRow(DataRowView drv)
        {
            if (drv.DataView.Table.Columns.Contains(Constants.ParamNames.EntityId))
                return EntityManager.GetEntity(ParseHelper.ParseToInt32(drv[Constants.ParamNames.EntityId].ToString()));
            return entity;
        }

        private void SetTablePKColumn(DataTable table)
        {
            // Set PK columns in the DataTable to find necessary row quickly
            if (entity.PKColumns.Length > 0)
            {
                DataColumn[] pkColumns = new DataColumn[entity.PKColumns.Length];
                for (int i = 0; i < entity.PKColumns.Length; i++)
                    pkColumns[i] = table.Columns[entity.PKColumns[i]];
                table.PrimaryKey = pkColumns;
            }
        }

        private struct ColumnLayout
        {
            public string Key;
            public DataGridViewAutoSizeColumnMode AutoSizeMode;
            public int Width;
        }

        /// <summary>
        /// Ширины колонок до перепривязки: Clear() пересоздаёт колонки с шириной по умолчанию,
        /// и после обновления данных грид «разваливался», если форма не звала AdjustColumnsWidthExt.
        /// </summary>
        private List<ColumnLayout> SaveColumnLayouts()
        {
            return dataGrid.Columns.Cast<DataGridViewColumn>()
                .Select(c => new ColumnLayout { Key = ColumnLayoutKey(c), AutoSizeMode = c.AutoSizeMode, Width = c.Width })
                .ToList();
        }

        /// <summary>
        /// Восстанавливает ширины, только если набор колонок тот же (то же самое обновилось),
        /// чтобы не переносить ширины на грид с другой сущностью или другими колонками.
        /// </summary>
        private void RestoreColumnLayouts(List<ColumnLayout> layouts)
        {
            if (layouts.Count == 0 || layouts.Count != dataGrid.Columns.Count)
                return;
            for (int i = 0; i < layouts.Count; i++)
                if (ColumnLayoutKey(dataGrid.Columns[i]) != layouts[i].Key)
                    return;

            for (int i = 0; i < layouts.Count; i++)
            {
                DataGridViewColumn col = dataGrid.Columns[i];
                col.AutoSizeMode = layouts[i].AutoSizeMode;
                if (col.InheritedAutoSizeMode == DataGridViewAutoSizeColumnMode.None)
                    col.Width = layouts[i].Width;
            }
            RepositionCheckBoxHeader();
        }

        // Name у колонок сущности не задаётся — различаем по полю данных и заголовку.
        private static string ColumnLayoutKey(DataGridViewColumn c)
        {
            return c.Name + "|" + c.DataPropertyName + "|" + c.HeaderText;
        }

        private HashSet<string> SaveCheckedKeys()
        {
            var keys = new HashSet<string>();
            if (!checkboxes || added2Checked == null || entity == null) return keys;

            foreach (PresentationObject po in added2Checked)
                keys.Add(BuildCheckedKey(po.IDs));

            return keys;
        }

        private static string BuildCheckedKey(object[] ids)
        {
            return string.Join("|", ids);
        }

        private void RestoreCheckedKeys(DataTable table, HashSet<string> checkedKeys)
        {
            // Итерируем через DefaultView, а не table.Rows,
            // чтобы учитывать активный RowFilter
            DataView view = table.DefaultView;
            for (int i = 0; i < view.Count; i++)
            {
                DataRow row = view[i].Row;

                object[] pkValues = new object[entity.PKColumns.Length];
                for (int j = 0; j < entity.PKColumns.Length; j++)
                    pkValues[j] = row[entity.PKColumns[j]];

                if (checkedKeys.Contains(BuildCheckedKey(pkValues)))
                {
                    row[COL_IsSelected] = true;
                    PresentationObject po = entity.CreateObject(row);
                    added2Checked.Add(po);
                }
            }
        }

        private void SetColumnHeaders(DataColumnCollection columns)
        {
            if (checkboxes) AddMultiSelectColumn();
            // Номера из данных (RowNumberSource) — колонка привязана к полю, сортировка работает
            // как у обычных колонок; позиционные 1..N — вычисляются на лету, см. ниже.
            bool numbersFromData = !string.IsNullOrEmpty(RowNumberSource) && columns.Contains(RowNumberSource);
            if (showRowNumbers) AddRowNumberColumn(numbersFromData);

            Image icon = null;
            if (Globals.IconLoader != null) icon = Globals.IconLoader(entity.IconName);

            if (icon != null) AddImageColumn(icon);

            foreach (Entity.Attribute entityAttribute in entity.SortedAttributes)
            {
                if (columns.Contains(entityAttribute.Name))
                    AddColumn(entityAttribute, columns[entityAttribute.Name].DataType);
            }

            if (showRowNumbers && !numbersFromData)
            {
                // Нумерация строк (e.RowIndex + 1) актуальна только для исходного порядка.
                // Сортировка любой колонки перемешает строки, но номера останутся 1..N —
                // видимость упорядоченности теряется, поэтому сортировку целиком отключаем.
                // Номера из данных (RowNumberSource) ездят вместе со строкой — им это не грозит.
                foreach (DataGridViewColumn column in dataGrid.Columns)
                    column.SortMode = DataGridViewColumnSortMode.NotSortable;
            }

            //dataGrid.Columns[dataGrid.Columns.Count-1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        }

        private DataRowView CurrentRowView
        {
            get
            {
                if (bm == null || bm.Position < 0) return null;
                return bm.Current as DataRowView;
            }
        }

        private void AddImageColumn(Image icon)
        {
            Bitmap resized = new Bitmap(16, 16);

            using (Graphics g = Graphics.FromImage(resized))
            {
                g.DrawImage(icon, new Rectangle(0, 0, 16, 16));
            }

            // MinimumWidth — по той же причине, что у колонки галочек (AddMultiSelectColumn).
            // Картинка всегда 16x16 px, поэтому без поправки на DPI.
            DataGridViewImageColumn column = new DataGridViewImageColumn(true)
            {
                Image = resized,
                ValuesAreIcons = false,
                Resizable = DataGridViewTriState.False,
                MinimumWidth = 21
            };
            dataGrid.Columns.Add(column);
        }

        private void AddColumn(Entity.Attribute entityAttribute, Type dataType)
        {
            DataGridViewColumn column = CreateDataGridColumn(entityAttribute);
            // Даты и время — по правому краю, как деньги и числа. Тип — по колонке данных: у вычисляемых
            // полей (startDate журнала акций и т.п.) в метаданных тип не задан.
            if (dataType == typeof(DateTime) && column is DataGridViewTextBoxColumn)
                column.CellTemplate.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            column.DataPropertyName = entityAttribute.Name;
            column.HeaderText = entityAttribute.Alias;
            if (!(column is DataGridViewComboBoxColumn))
            {
                column.ReadOnly = true;
            }

            dataGrid.Columns.Add(column);
        }

        private void AddMultiSelectColumn()
        {
            // MinimumWidth — обычная ширина колонки галочки. Если данные привязаны, пока в гриде
            // не видно ни одной строки (грид ещё не растянут или строку закрыл горизонтальный
            // скроллбар), DisplayedCells подгоняет колонку под пустой заголовок (~5 px) и
            // потом сам не пересчитывает.
            DataGridViewCheckBoxColumn column = new DataGridViewCheckBoxColumn
            {
                DataPropertyName = COL_IsSelected,
                ReadOnly = false,
                MinimumWidth = dataGrid.LogicalToDeviceUnits(21)
            };

            dataGrid.Columns.Add(column);
        }

        private void AddRowNumberColumn(bool numbersFromData)
        {
            DataGridViewTextBoxColumn column = new DataGridViewTextBoxColumn
            {
                Name = COL_RowNumber,
                HeaderText = "№",
                ReadOnly = true,
                SortMode = numbersFromData ? DataGridViewColumnSortMode.Automatic : DataGridViewColumnSortMode.NotSortable,
                Resizable = DataGridViewTriState.False,
                Width = 35
            };
            if (numbersFromData)
                column.DataPropertyName = RowNumberSource;
            column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;

            dataGrid.Columns.Add(column);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            if (checkboxes && showMultiselectColumn)
                AddCheckBox2ColumnHeader();
        }

        private void AddCheckBox2ColumnHeader()
        {
            if (dataGrid.Columns.Count > 0)
            {
                // Asegurar que la primera columna tenga ancho suficiente
                if (dataGrid.Columns[0].Width < 50)
                {
                    dataGrid.Columns[0].Width = 50;
                }

                // Verificar si ya existe un checkbox con este nombre
                CheckBox existingCheckbox = dataGrid.Controls.Find("checkboxHeader", false).FirstOrDefault() as CheckBox;

                if (existingCheckbox == null)
                {
                    Rectangle rect = dataGrid.GetCellDisplayRectangle(0, -1, true);

                    // Para el header, a veces el rectángulo no incluye los bordes correctamente
                    // Usar el ancho real de la columna
                    int columnWidth = dataGrid.Columns[0].Width;

                    // Debug: ver los valores
                    System.Diagnostics.Debug.WriteLine($"rect.X: {rect.X}, rect.Width: {rect.Width}, columnWidth: {columnWidth}");

                    // Tamaño del checkbox
                    Size checkboxSize = new Size(16, 16);

                    // Centrar X usando el ancho de la columna y ajustando por el padding del header
                    int centerX = rect.X + ((columnWidth - checkboxSize.Width) / 2);

                    // Para headers, a veces necesitas un offset adicional
                    if (centerX - rect.X < 5) // Si está muy pegado a la izquierda
                    {
                        centerX = rect.X + (columnWidth / 2) - (checkboxSize.Width / 2) + 1;
                    }

                    // Centrar Y: (alto de celda - alto de checkbox) / 2
                    int centerY = rect.Y + ((rect.Height - checkboxSize.Height) / 2);

                    System.Diagnostics.Debug.WriteLine($"centerX calculado: {centerX}, centerY: {centerY}");

                    CheckBox checkboxHeader = new CheckBox
                    {
                        Name = "checkboxHeader",
                        Size = checkboxSize,
                        Location = new Point(centerX, centerY)
                    };

                    checkboxHeader.CheckedChanged += new EventHandler(CheckboxHeader_CheckedChanged);
                    dataGrid.Controls.Add(checkboxHeader);
                }
            }
        }

        // Метод для репозиционирования чекбокса при изменении размеров
        public void RepositionCheckBoxHeader()
        {
            /*
            CheckBox existingCheckbox = dataGrid.Controls.Find("checkboxHeader", false).FirstOrDefault() as CheckBox;
            if (existingCheckbox != null && dataGrid.Columns.Count > 0)
            {
                Rectangle rect = dataGrid.GetCellDisplayRectangle(0, -1, true);

                // Recalcular posición centrada
                int centerX = rect.X + ((rect.Width - existingCheckbox.Width) / 2);
                int centerY = rect.Y + ((rect.Height - existingCheckbox.Height) / 2);

                existingCheckbox.Location = new Point(centerX, centerY);
            }
			*/
            CheckBox existingCheckbox = dataGrid.Controls.Find("checkboxHeader", false).FirstOrDefault() as CheckBox;
            if (existingCheckbox != null && dataGrid.Columns.Count > 0)
            {
                Rectangle rect = dataGrid.GetCellDisplayRectangle(0, -1, true);

                if (rect != Rectangle.Empty)
                {
                    int columnWidth = dataGrid.Columns[0].Width;

                    // Recalcular posición centrada
                    int centerX = rect.X + ((columnWidth - existingCheckbox.Width) / 2);

                    // Ajuste adicional si es necesario
                    if (centerX - rect.X < 5)
                    {
                        centerX = rect.X + (columnWidth / 2) - (existingCheckbox.Width / 2);
                    }

                    int centerY = rect.Y + ((rect.Height - existingCheckbox.Height) / 2);

                    existingCheckbox.Location = new Point(centerX, centerY);
                    existingCheckbox.BringToFront(); // Важно! Выводит checkbox на передний план
                }
            }
        }



        private void CheckboxHeader_CheckedChanged(object sender, EventArgs e)
        {
            MultiSelectCheckAll(CheckboxHeader.Checked);
        }

        private DataGridViewColumn CreateDataGridColumn(Entity.Attribute attribute)
        {
            entity.ColumnsInfo.TryGetValue(attribute.Name, out ColumnInfo columnInfo);

            if (SignalColumn.IsSignal(attribute))
            {
                // Светофор: текстовая колонка (значение — название цвета, сортировка и выгрузка работают как у
                // текста), а кружок рисует клетка. Ширина — по кружку, а не по слову «orange».
                return new DataGridViewTextBoxColumn
                {
                    CellTemplate = new DataGridViewSignalCell(),
                    SortMode = DataGridViewColumnSortMode.Automatic,
                    Resizable = DataGridViewTriState.False
                };
            }

            if (ColumnInfo.IsBooleanData(columnInfo, attribute))
            {
                DataGridViewImageColumn column = new DataGridViewImageColumn
                {
                    CellTemplate = new DataGridViewExBooleanCell(),
                    SortMode = DataGridViewColumnSortMode.Automatic,
                    Resizable = DataGridViewTriState.False
                };
                return column;
            }

            if (ColumnInfo.IsMoneyData(columnInfo, attribute))
            {
                DataGridViewTextBoxColumn column = new DataGridViewTextBoxColumn();
                column.CellTemplate.Style.Format = "c";
                column.CellTemplate.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
                return column;
            }

            if (ColumnInfo.IsFloatData(columnInfo, attribute))
            {
                DataGridViewTextBoxColumn column = new DataGridViewTextBoxColumn();
                column.CellTemplate.Style.Format = "f";
                column.CellTemplate.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
                return column;
            }

            return new DataGridViewTextBoxColumn();
        }

        private void DataGrid_MouseDown(object sender, MouseEventArgs e)
        {
            try
            {
                if (e.Button == MouseButtons.Right && isMenuEnabled)
                {
                    PresentationObject currentObject = SelectedObject;
                    if (currentObject != null) DisplayPopUpMenu(currentObject);
                }
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void DisplayPopUpMenu(IActionHandler currentObject)
        {
            dataGrid.ContextMenuStrip =
                MenuManager.CreatePopupMenu(currentObject, MenuItemClick, ViewType.Journal);
        }

        private void MenuItemClick(object sender, EventArgs e)
        {
            try
            {
                ToolStripMenuItem menuItem = (ToolStripMenuItem)sender;
                PresentationObject currentObject = SelectedObject;

                IActionHandler actionHandler = currentObject;
                actionHandler.ObjectCreated -= OnObjectCreated;
                actionHandler.ObjectCreated += OnObjectCreated;

                currentObject.ObjectDeleted -= OnObjectDeleted;
                currentObject.ObjectChanged -= OnObjectChanged;

                currentObject.ObjectDeleted += OnObjectDeleted;
                currentObject.ObjectChanged += OnObjectChanged;

                currentObject.ObjectCloned -= OnObjectCreated;
                currentObject.ObjectCloned -= OnObjectCloned;
                currentObject.ObjectCloned += OnObjectCreated;
                currentObject.ObjectCloned += OnObjectCloned;

                currentObject.ParentChanged -= OnParentChanged;
                currentObject.ParentChanged += OnParentChanged;

                currentObject.ParentChanged2 -= OnObjectParentChange2;
                currentObject.ParentChanged2 += OnObjectParentChange2;

                currentObject.RefreshAllData -= RefreshAll;
                currentObject.RefreshAllData += RefreshAll;

                if (currentObject is IVisualContainer objectContainer)
                {
                    objectContainer.ContainerRefreshed -= OnContainerRefreshed;
                    objectContainer.ContainerRefreshed += OnContainerRefreshed;
                }

                currentObject.DoAction(menuItem.Name, ParentForm, interfaceObject);
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
            finally
            {
                dataGrid.ContextMenuStrip = null;
            }
        }

        private void OnParentChanged(PresentationObject presentationObject, int i)
        {
            EntityParentChanged?.Invoke(presentationObject, i);
        }

        private void OnObjectParentChange2(PresentationObject presentationObject, Func<PresentationObject, bool> isParent)
        {
            RebuildTree?.Invoke(presentationObject, isParent);
        }

        private void OnObjectCreated(PresentationObject presentationObject)
        {
            try
            {
                dependantGrid?.AddRow(presentationObject);
                RefreshDependantGrid();
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
        }

        private void OnObjectCloned(PresentationObject presentationObject)
        {
            try
            {
                AddRow(presentationObject);

                RefreshDependantGrid();
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
        }

        private void OnObjectDeleted(PresentationObject presentationObject)
        {
            try
            {
                DeleteRow(presentationObject);
                RefreshDependantGrid();
                RebuildCurrentNode?.Invoke(presentationObject);
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
        }

        private void OnObjectChanged(PresentationObject presentationObject)
        {
            try
            {
                UpdateRow(presentationObject);
                ObjectChanged?.Invoke(presentationObject);

                RefreshDependantGrid();
                RebuildCurrentNode?.Invoke(presentationObject);
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
        }

        private void OnContainerRefreshed(IObjectContainer container)
        {
            try
            {
                ContainerRefreshed?.Invoke(container);
                if (RebuildCurrentNode != null && container is PresentationObject po) RebuildCurrentNode(po);

            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
        }

        private void Bm_PositionChanged(object sender, EventArgs e)
        {
            PresentationObject po = SelectedObject;
            if (po != null && po.Equal(selectedObject)) return;
            selectedObject = po;
            FireObjectSelected();
            RefreshDependantGrid();
        }

        private void RefreshDependantGrid()
        {
            if (dependantGrid != null)
            {
                if (SelectedObject is IObjectContainer objectContainer)
                {
                    SetDependantGridCaption(objectContainer);
                    dependantGrid.DataSource = objectContainer.GetContent().DefaultView;
                }
                else
                {
                    SetDependantGridCaption(null);
                    dependantGrid.DataSource = null;
                }
            }
        }

        private void SetDependantGridCaption(IObjectContainer objectContainer)
        {
            dependantGrid.Caption = objectContainer == null ? string.Empty : string.Format("{0} / {1}", SelectedObject.Name, objectContainer.ChildEntity.Name);
        }

        private void FireGridDblClicked()
        {
            DblClick?.Invoke();
        }

        private void FireObjectSelected()
        {
            if (ObjectSelected != null && SelectedObject != null)
                ObjectSelected(SelectedObject);
        }

        private void FireObjectChecked(PresentationObject po, bool state)
        {
            ObjectChecked?.Invoke(po, state);
        }

        private void FireObjectDeleted(PresentationObject presentationObject)
        {
            ObjectDeleted?.Invoke(presentationObject);
        }

        private void FireObjectsDeleted(IList<PresentationObject> presentationObjects)
        {
            if (presentationObjects != null && presentationObjects.Count > 0)
                ObjectsDeleted?.Invoke(presentationObjects);
        }

        /// <summary>
        /// Публичная обёртка над FireObjectsDeleted для внешних сценариев массового удаления,
        /// которые формируют список удалённых объектов сами (например, удаление выпусков по
        /// выбранным окнам тарифной сетки в CampaignForm). Событие поднимается только при
        /// наличии хотя бы одного удалённого объекта.
        /// </summary>
        public void RaiseObjectsDeleted(IList<PresentationObject> presentationObjects)
        {
            FireObjectsDeleted(presentationObjects);
        }

        private void FireObjectChanged(PresentationObject presentationObject)
        {
            ObjectChanged?.Invoke(presentationObject);
        }

        private void FireObjectCreated(PresentationObject presentationObject)
        {
            ObjectCreated?.Invoke(presentationObject);
        }

        private void DataGrid_DoubleClick(object sender, EventArgs e)
        {
            Point pnt = dataGrid.PointToClient(Cursor.Position);
            DataGridView.HitTestInfo hti = dataGrid.HitTest(pnt.X, pnt.Y);
            if (hti.Type != DataGridViewHitTestType.Cell && hti.Type != DataGridViewHitTestType.RowHeader)
                return;

            PresentationObject presentationObject = SelectedObject;
            SubscribeParentChange(presentationObject);
            if (presentationObject != null && presentationObject.IsActionEnabled(Constants.EntityActions.ShowPassport, ViewType.Journal) &&
               isMenuEnabled &&
               presentationObject.ShowPassport(this))
            {
                UpdateRow(presentationObject);
            }

            FireGridDblClicked();
        }

        private void DataGrid_ColumnHeaderMouseClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            try
            {
                currentColumn = CheckCurrentColumnData(dataGrid.Columns[e.ColumnIndex]);
                txQuickSearch.ReadOnly = (currentColumn == null);

                if (currentColumn != null)
                {
                    if (ColumnSelected != null)
                    {
                        string columnName = currentColumn.DataPropertyName;
                        DataView dv = (DataView)dataGrid.DataSource;
                        DataColumn dataColumn = dv.Table.Columns[columnName];
                        if (dataColumn != null)
                        {
                            ColumnSelected(dataColumn.DataType);
                        }
                    }
                    SelectObject();
                }

                HighlightRows();
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
        }

        private void TxQuickSearch_TextChanged(object sender, EventArgs e)
        {
            try
            {
                int recordsCount = QuickSearch();

                if (txQuickSearch.Text.Length > 0)
                {
                    txQuickSearch.BackColor = recordsCount == 0 ? Color.LightPink : Color.LightYellow;
                }
                else
                {
                    txQuickSearch.BackColor = SystemColors.Window;
                }
                RecordCountChanged?.Invoke(this, recordsCount);
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
        }

        private int QuickSearch()
        {
            if (currentColumn == null || currentColumn is DataGridViewCheckBoxColumn)
                return 0;

            string searchText = txQuickSearch.Text.ToLower();
            if (string.IsNullOrEmpty(searchText))
            {
                // Если строка поиска пуста, показываем все данные
                DataSource.RowFilter = null;
            }
            else
            {
                // Фильтруем данные по введенной подстроке
                if (DataSource.Table.Columns[currentColumn.DataPropertyName].DataType == typeof(string))
                    DataSource.RowFilter = $"{currentColumn.DataPropertyName} LIKE '%{EscapeLikeValue(searchText)}%'";
                else
                {
                    txQuickSearch.Text = string.Empty;
                    UserMessage.ShowInformation(Properties.Resources.SearchForTextColumnsOnlyWarning);
                }
            }

            RefreshDependantGrid();
            return DataSource.Count;

        }

        private string EscapeLikeValue(string value)
        {
            return value.Replace("[", "[[]")
                        //.Replace("]", "[]]")
                        .Replace("%", "[%]")
                        .Replace("*", "[*]")
                        .Replace("_", "[_]")
                        .Replace("'", "''");
        }

        public bool Contains(PresentationObject presentationObject)
        {
            if (dataGrid.DataSource == null || presentationObject == null || !IsAllowedEntity(presentationObject.Entity)) return false;
            return (GridTable.Rows.Find(presentationObject.IDs) != null);
        }

        private void SelectObject()
        {
            if (selectedObject == null) return;
            if (dataGrid.DataSource == null) return;

            string query = selectedObject.PKWhereClause;
            DataView dataView = (DataView)dataGrid.DataSource;

            DataRow[] rows = dataView.Table.Select(query, dataView.Sort);
            if (rows.Length > 0)
            {
                DataRow[] tempRows;
                if (dataView.Sort == string.Empty)
                {
                    // Используем Table.Rows.Count, а не dataView.Count:
                    // dataView.Count — видимые строки, Table.Rows.Count — все строки таблицы,
                    // именно столько элементов скопирует CopyTo.
                    tempRows = new DataRow[dataView.Table.Rows.Count];
                    dataView.Table.Rows.CopyTo(tempRows, 0);
                }
                else
                    tempRows = dataView.Table.Select(dataView.RowFilter, dataView.Sort);

                int rowIndex = Array.IndexOf(tempRows, rows[0]);
                if (rowIndex >= 0)
                    bm.Position = rowIndex;
            }
        }

        private void DataGrid_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (_lockMultiSelect)
                return;

            if (e.RowIndex < 0 || e.ColumnIndex < 0)
                return;

            if (!IsMultiselectColumn(e.ColumnIndex))
                return;

            bool isChecked = ParseHelper.GetBooleanFromObject(
                dataGrid.Rows[e.RowIndex].Cells[e.ColumnIndex].EditedFormattedValue, false);

            _lockMultiSelect = true;
            try
            {
                dataGrid.Rows[e.RowIndex].Selected = isChecked;
            }
            finally
            {
                _lockMultiSelect = false;
            }
        }

        private void DataGrid_CurrentCellDirtyStateChanged(object sender, EventArgs e)
        {
            dataGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        }

        private void DataGrid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            try
            {
                if (IsMultiselectColumn(e.ColumnIndex))
                {
                    MultiSelectColumnValueChanged(e);
                }
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
        }

        private void MultiSelectColumnValueChanged(DataGridViewCellEventArgs e)
        {
            if (_lockMultiSelect)
                return;
            PresentationObject po = CreateObject(DataSource.Table.DefaultView[e.RowIndex]);

            //PresentationObject po = CreateObject(bm.Current as DataRowView);
            CheckedStatusChanged(po, GetCell(e.RowIndex, e.ColumnIndex).Value);
            FireObjectChecked(po, ParseHelper.GetBooleanFromObject(GetCell(e.RowIndex, e.ColumnIndex).Value, false));
        }

        private void CheckedStatusChanged(PresentationObject po, object value)
        {
            if (ParseHelper.GetBooleanFromObject(value, false))
            {
                if (removedFromChecked.Contains(po))
                    removedFromChecked.Remove(po);
                else
                    added2Checked.Add(po);
            }
            else
            {
                if (added2Checked.Contains(po))
                    added2Checked.Remove(po);
                else
                    removedFromChecked.Add(po);
            }
        }

        private DataGridViewCell GetCell(int rowIndex, int columnIndex)
        {
            return dataGrid.Rows[rowIndex].Cells[columnIndex];
        }

        private bool IsMultiselectColumn(int columnIndex)
        {
            return dataGrid.Columns[columnIndex].DataPropertyName == COL_IsSelected;
        }

        private void DependantGrid_ObjectDeleted(PresentationObject presentationObject)
        {
            PresentationObject po = SelectedObject;
            if (po != null)
            {
                po.Refresh();
                UpdateRow(po);
            }
        }

        public void DeleteCurrentObject()
        {
            PresentationObject presentationObject = SelectedObject;
            if (presentationObject == null)
                return;
            if (!presentationObject.IsActionEnabled(Constants.EntityActions.Delete, ViewType.Journal))
                return;

            presentationObject.ObjectDeleted -= OnObjectDeleted;
            presentationObject.ObjectDeleted += OnObjectDeleted;

            presentationObject.DoAction(Constants.EntityActions.Delete, ParentForm, interfaceObject);
        }

        public void DeleteSelectedObjects()
        {
            if (dataGrid.SelectedRows.Count <= 1)
            {
                DeleteCurrentObject();
                return;
            }

            var selectedRows = new DataGridViewRow[dataGrid.SelectedRows.Count];
            dataGrid.SelectedRows.CopyTo(selectedRows, 0);

            // Сохраняем выбранные объекты ДО первого удаления, чтобы не зависеть от DataBoundItem после изменения DataView.
            List<Tuple<PresentationObject, string>> selectedItems = new List<Tuple<PresentationObject, string>>();
            foreach (DataGridViewRow row in selectedRows)
            {
                if (row == null || row.IsNewRow)
                    continue;

                DataRowView drv = row.DataBoundItem as DataRowView;
                if (drv == null)
                    continue;

                PresentationObject po = CreateObject(drv);
                if (po == null)
                    continue;

                string objectName = ResolveObjectName(po, row);
                selectedItems.Add(Tuple.Create(po, objectName));
            }

            if (selectedItems.Count == 0)
                return;

            PresentationObject firstPo = selectedItems[0].Item1;
            if (!firstPo.IsActionEnabled(Constants.EntityActions.Delete, ViewType.Journal))
                return;

            string msg = string.Format("Вы действительно хотите удалить выбранные объекты? ({0} шт.)", selectedItems.Count);
            if (UserMessage.ShowQuestion(msg) != DialogResult.Yes)
                return;

            List<PresentationObject> deletedObjects = new List<PresentationObject>();
            DataTable deleteErrors = CreateDeleteErrorsTable();
            int errorRowNumber = 1;

            try
            {
                Cursor = Cursors.WaitCursor;

                foreach (Tuple<PresentationObject, string> item in selectedItems)
                {
                    PresentationObject po = item.Item1;
                    string objectName = string.IsNullOrEmpty(item.Item2) ? "<без названия>" : item.Item2;

                    try
                    {
                        if (!po.IsActionEnabled(Constants.EntityActions.Delete, ViewType.Journal))
                        {
                            AddDeleteError(deleteErrors, errorRowNumber++, objectName,
                                string.Format("Удаление недоступно для объекта '{0}'.", objectName));
                            continue;
                        }

                        if (po.Delete(true))
                        {
                            DeleteRow(po, false);
                            deletedObjects.Add(po);
                        }
                        else
                        {
                            AddDeleteError(deleteErrors, errorRowNumber++, objectName,
                                string.Format("Не удалось удалить объект '{0}'.", objectName));
                        }
                    }
                    catch (Exception ex)
                    {
                        string errorText = ErrorManager.GetErrorMessage(ex);
                        AddDeleteError(deleteErrors, errorRowNumber++, objectName, errorText);
                    }
                }
            }
            finally
            {
                Cursor = Cursors.Default;
            }

            if (UsesEntityFlagMassDelete)
                RunSingleDeleteTail(deletedObjects);

            FireObjectsDeleted(deletedObjects);

            if (deleteErrors.Rows.Count == 0)
            {
                UserMessage.ShowInformation(string.Format("Успешно удалено объектов: {0}.", deletedObjects.Count));
                return;
            }

            ShowDeleteErrors(deleteErrors);
        }

        /// <summary>
        /// Показывает накопленные ошибки массовой операции в простом журнале. Вынесено из
        /// DeleteSelectedObjects для переиспользования внешними сценариями (например, удаление
        /// выпусков по выбранным окнам тарифной сетки или массовое добавление по Insert) - имя
        /// осталось от первого сценария (удаления), caption позволяет назвать журнал правильно
        /// для любой другой массовой операции. nameCaption / errorCaption — подписи колонок, когда
        /// «Название» / «Ошибка» не про то (у переноса времени выхода — «Рекламное окно» / «Причина»).
        /// </summary>
        public static void ShowDeleteErrors(DataTable deleteErrors, string caption = "Ошибки массового удаления",
            string nameCaption = "Название", string errorCaption = "Ошибка")
        {
            if (deleteErrors == null || deleteErrors.Rows.Count == 0)
                return;

            Entity errorEntity = EntityManager.CreateVirtualEntity(
                MASS_DELETE_ERROR_ENTITY_ID,
                caption,
                "MassDeleteErrors",
                MASS_DELETE_ERROR_ENTITY_PK,
                new Entity.Attribute(MASS_DELETE_ERROR_NAME, nameCaption, "nvarchar"),
                new Entity.Attribute(MASS_DELETE_ERROR_TEXT, errorCaption, "nvarchar"));

            Globals.ShowSimpleJournal(errorEntity, caption, deleteErrors, true);
        }

        public static DataTable CreateDeleteErrorsTable()
        {
            DataTable table = new DataTable();
            table.Columns.Add(MASS_DELETE_ERROR_ENTITY_PK, typeof(int));
            table.Columns.Add(MASS_DELETE_ERROR_NAME, typeof(string));
            table.Columns.Add(MASS_DELETE_ERROR_TEXT, typeof(string));
            return table;
        }

        public static void AddDeleteError(DataTable table, int id, string objectName, string errorText)
        {
            DataRow row = table.NewRow();
            row[MASS_DELETE_ERROR_ENTITY_PK] = id;
            row[MASS_DELETE_ERROR_NAME] = string.IsNullOrEmpty(objectName) ? "<без названия>" : objectName;
            row[MASS_DELETE_ERROR_TEXT] = errorText;
            table.Rows.Add(row);
        }

        private static string ResolveObjectName(PresentationObject po, DataGridViewRow row)
        {
            if (po != null && !string.IsNullOrEmpty(po.Name))
                return po.Name;

            if (row?.DataBoundItem is DataRowView dataRowView)
            {
                foreach (string candidate in ObjectNameCandidates)
                {
                    if (!dataRowView.Row.Table.Columns.Contains(candidate))
                        continue;

                    object value = dataRowView.Row[candidate];
                    if (value != DBNull.Value && value != null)
                        return value.ToString();
                }

                foreach (DataColumn column in dataRowView.Row.Table.Columns
                             .Cast<DataColumn>()
                             .Where(c => c.DataType == typeof(string))
                             .OrderBy(c => c.ColumnName))
                {
                    if (column.ColumnName == MASS_DELETE_ERROR_ENTITY_PK) continue;
                    object value = dataRowView.Row[column];
                    if (value != DBNull.Value && value != null)
                        return value.ToString();
                }
            }

            return string.Empty;
        }

        private void DataGrid_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Delete)
                return;

            e.Handled = true;
            e.SuppressKeyPress = true;

            try
            {
                if (dataGrid.SelectedRows.Count > 1)
                    DeleteSelectedObjects();
                else
                    DeleteCurrentObject();
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
        }

        public void EditCurrentObject()
        {
            PresentationObject presentationObject = SelectedObject;
            if (presentationObject != null)
            {
                if (presentationObject.IsActionEnabled(Constants.EntityActions.Edit, ViewType.Journal))
                {
                    presentationObject.DoAction(Constants.EntityActions.Edit, Globals.MdiParent, InterfaceObjects.PropertyPage);
                    //UpdateRow(presentationObject);
                }
                else
                {
                    SubscribeParentChange(presentationObject);
                    if (presentationObject.ShowPassport(ParentForm))
                        UpdateRow(presentationObject);
                }
            }
        }

        /// <summary>
        /// Карточка, открытая двойным щелчком или кнопкой «Изменить», может попросить перечитать
        /// родителя (OnParentChanged(po, isParent)) — как и при открытии из меню (MenuItemClick):
        /// например, тариф после смены объединения, чтобы подсветка обновилась и у соседнего тарифа.
        /// </summary>
        private void SubscribeParentChange(PresentationObject presentationObject)
        {
            if (presentationObject == null) return;
            presentationObject.ParentChanged2 -= OnObjectParentChange2;
            presentationObject.ParentChanged2 += OnObjectParentChange2;
        }

        private bool _lockMultiSelect = false;
        internal Action<PresentationObject> RebuildCurrentNode { get; set; }
        internal Action<PresentationObject, Func<PresentationObject, bool>> RebuildTree { get; set; }

        private void dataGrid_RowPrePaint(object sender, DataGridViewRowPrePaintEventArgs e)
        {
            try
            {
                // Проверяем, что строка не заголовочная и существует
                if (e.RowIndex < 0 || e.RowIndex >= dataGrid.Rows.Count)
                    return;

                var row = dataGrid.Rows[e.RowIndex];

                // Проверяем, что строка не новая (не для добавления)
                if (row.IsNewRow)
                    return;

                // Получаем данные
                if (row.DataBoundItem is DataRowView dataRowView)
                {
                    DataRow dataRow = dataRowView.Row;

                    // Пример: подсветка просроченных записей
                    if (dataRow.Table.Columns.Contains(ROW_STYLE) && dataRow[ROW_STYLE] != DBNull.Value)
                    {
                        for (int i = 0; i < dataGrid.Columns.Count; i++)
                        {
                            if (dataRow[ROW_STYLE].ToString() == "bold")
                                dataGrid.Rows[e.RowIndex].Cells[i].Style.Font = new Font(dataGrid.Font, FontStyle.Bold);
                        }
                    }

                    // 'united' — фоном; строку, переставшую быть такой (UpdateRow), возвращаем к обычной.
                    if (dataRow.Table.Columns.Contains(ROW_STYLE))
                    {
                        // Явный цвет ячейки (быстрый поиск, HighlightRows) по-прежнему сильнее фона строки.
                        Color back = dataRow[ROW_STYLE] is string style && style == "united" ? UnitedBackColor
                            : row.DefaultCellStyle.BackColor == UnitedBackColor ? Color.Empty
                            : row.DefaultCellStyle.BackColor;
                        if (row.DefaultCellStyle.BackColor != back)
                            row.DefaultCellStyle.BackColor = back;
                    }
                }
            }
            catch (Exception ex)
            {
                // Обработка ошибок
                Debug.WriteLine($"Error in RowPrePaint: {ex.Message}");
            }
        }

        private void MultiSelectCheckAll(bool checkFlag)
        {
            _suppressAdjustColumnsWidth = true;
            try
            {
                dataGrid.SuspendLayout();
                //_lockMultiSelect = true;
                foreach (DataGridViewRow row in dataGrid.Rows)
                {
                    if (row.Cells[0] is DataGridViewCheckBoxCell)
                    {
                        bool isRowChecked = row.Cells[0].Value != null && ((bool)row.Cells[0].Value);

                        if ((checkFlag && !isRowChecked) || (!checkFlag && isRowChecked))
                        {
                            row.Cells[0].Value = checkFlag;
                            //PresentationObject po = CreateObject(row.DataBoundItem as DataRowView);
                            //CheckedStatusChanged(po, checkFlag);
                            if (row.DataBoundItem is DataRowView drv)
                            {
                                drv[COL_IsSelected] = checkFlag;
                            }

                            dataGrid.RefreshEdit();
                        }
                    }
                }
                _lockMultiSelect = false;
                dataGrid.ResumeLayout(false);
            }
            finally
            {
                _suppressAdjustColumnsWidth = false;
            }
        }

        // Явное значение формы (MultiSelect = ...) сильнее флага сущности. null — форма ничего не
        // задавала, тогда множественное выделение включает iEntity.isMassDeleteAllowed.
        private bool? _multiSelectOverride;

        [DefaultValue(false)]
        public bool MultiSelect
        {
            get { return dataGrid.MultiSelect; }
            set
            {
                _multiSelectOverride = value;
                ApplyMultiSelect();
            }
        }

        private void ApplyMultiSelect()
        {
            dataGrid.MultiSelect = _multiSelectOverride ?? IsMassDeleteByEntityFlag;
        }

        /// <summary>
        /// Массовое удаление включено флагом сущности, а не формой. В этом режиме удаление N строк
        /// эквивалентно N тихим одиночным удалениям, поэтому после него выполняется хвост одиночного
        /// пути (см. RunSingleDeleteTail). Форма, включившая MultiSelect сама, отвечает за
        /// пост-обработку через ObjectsDeleted и хвоста не получает.
        /// </summary>
        private bool IsMassDeleteByEntityFlag
        {
            get { return entity != null && entity.IsMassDeleteAllowed; }
        }

        private bool UsesEntityFlagMassDelete
        {
            get { return _multiSelectOverride == null && IsMassDeleteByEntityFlag; }
        }

        /// <summary>
        /// То, что одиночное удаление делает через OnObjectDeleted (кроме DeleteRow, которое в цикле
        /// массового удаления уже выполнено): событие ObjectDeleted для каждого объекта (счётчики
        /// форм, удаление узлов дерева), затем один раз обновление зависимого грида и текущего узла дерева.
        /// </summary>
        private void RunSingleDeleteTail(IList<PresentationObject> deletedObjects)
        {
            if (deletedObjects.Count == 0)
                return;
            try
            {
                foreach (PresentationObject po in deletedObjects)
                    ObjectDeleted?.Invoke(po);

                RefreshDependantGrid();
                RebuildCurrentNode?.Invoke(deletedObjects[deletedObjects.Count - 1]);
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
        }
    }

    public enum ColorHighlight
    {
        Red = 0,
        Green = 1,
        Blue = 2
    }

    public class DataGridViewExBooleanCell : DataGridViewImageCell
    {
        public DataGridViewExBooleanCell()
            : base()
        {
        }

        protected override Size GetPreferredSize(Graphics graphics, DataGridViewCellStyle cellStyle, int rowIndex, Size constraintSize)
        {
            return Properties.Resources.Tick.Size;
        }

        protected override object GetFormattedValue(object value, int rowIndex, ref DataGridViewCellStyle cellStyle, TypeConverter valueTypeConverter, TypeConverter formattedValueTypeConverter, DataGridViewDataErrorContexts context)
        {
            if (value == null)
                return value;

            return ParseHelper.GetBooleanFromObject(value, false) ? Properties.Resources.Tick : null;
        }
    }

    /// <summary>
    /// Клетка колонки-светофора (<see cref="SignalColumn"/>): вместо текста — цветной кружок по названию цвета в
    /// значении; пусто или неизвестное название — ничего. Фон, выделение строки и рамки рисует база.
    /// </summary>
    public class DataGridViewSignalCell : DataGridViewTextBoxCell
    {
        private const int DiameterAt96Dpi = 12;

        protected override Size GetPreferredSize(Graphics graphics, DataGridViewCellStyle cellStyle, int rowIndex, Size constraintSize)
        {
            int side = Scale(DiameterAt96Dpi + 8);
            return new Size(side, side);
        }

        protected override void Paint(Graphics graphics, Rectangle clipBounds, Rectangle cellBounds, int rowIndex,
            DataGridViewElementStates cellState, object value, object formattedValue, string errorText,
            DataGridViewCellStyle cellStyle, DataGridViewAdvancedBorderStyle advancedBorderStyle,
            DataGridViewPaintParts paintParts)
        {
            // Без текста: слово «orange» в ячейке не нужно.
            base.Paint(graphics, clipBounds, cellBounds, rowIndex, cellState, value, null, errorText, cellStyle,
                advancedBorderStyle, paintParts & ~DataGridViewPaintParts.ContentForeground);

            string hex = SignalColumn.Hex(value);
            if (hex == null || (paintParts & DataGridViewPaintParts.ContentForeground) == 0) return;

            int diameter = Scale(DiameterAt96Dpi);
            var circle = new Rectangle(cellBounds.X + (cellBounds.Width - diameter) / 2,
                cellBounds.Y + (cellBounds.Height - diameter) / 2, diameter, diameter);

            var oldMode = graphics.SmoothingMode;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(ColorTranslator.FromHtml(hex)))
                graphics.FillEllipse(brush, circle);
            graphics.SmoothingMode = oldMode;
        }

        private int Scale(int pixelsAt96Dpi)
        {
            return DataGridView == null ? pixelsAt96Dpi : DataGridView.LogicalToDeviceUnits(pixelsAt96Dpi);
        }
    }

    public delegate void ColumnSelectedDelegate(Type columnType);
}

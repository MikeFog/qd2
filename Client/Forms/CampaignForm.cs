using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using FogSoft.WinForm;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.Classes.Export;
using FogSoft.WinForm.Controls;
using FogSoft.WinForm.DataAccess;
using FogSoft.WinForm.Forms;
using Merlin.Classes;
using Merlin.Controls;

namespace Merlin.Forms
{
	internal partial class CampaignForm : Form, IMediaControlContainer
	{
		private readonly Campaign _campaign;
		private readonly MediaControl mediaControl;
		protected TariffGrid _tariffGrid;
		private bool changeFlag;
		private bool _selectionActionsEnabled;
		protected ToolStripDropDownButton tbbChangePosition;
		private IssueTemplate _template;
		private List<PresentationObject> _lastTemplateAddedIssues;
		private RollerIssue _draggingIssue;
		private TariffWindowWithRollerIssues _dragCandidateWindow;
		protected Point _dragStartPoint;
		private SmartGrid packDetails;
        protected Firm _firm;

        internal CampaignForm()
		{
			mediaControl = new MediaControl(this);
			InitializeComponent();
			toolStripButtonGrantor.Enabled = !(SecurityManager.LoggedUser != null && SecurityManager.LoggedUser.IsAdmin || IsSponsorCampaign);
			tbbPlay.Image = Globals.GetImage(Constants.ActionsImages.Play);
			tsbStop.Image = Globals.GetImage(Constants.ActionsImages.Stop);
			tbbExcel.Image = Globals.GetImage(Constants.ActionsImages.ExportExcel);
			tbbRefresh.Image = Globals.GetImage(Constants.ActionsImages.Refresh);
			toolStripButtonGrantor.Image = Globals.GetImage(Constants.ActionsImages.User);
			tbbStart.Image = Globals.GetImage(Constants.ActionsImages.Properties);
			tbSetActionPrice.Image = Globals.GetIcon("Money.png");
			tbbHelp.Image = Globals.GetIcon("about.png");
			tbbReplaceRoller.Image = Globals.GetIcon("substitution.png");
			Icon = Globals.MdiParent.Icon;
			toolStripButtonGrantor.Visible = false;
			AddChangePositionButton();
        }

		/// <summary>
		/// «Изменить позиционирование» выделенных окон — список «Сделать первым» … «Убрать порядок» (подписи одиночных
		/// команд выпуска, Issue.PositionCommands) сразу за «Заменить ролики»; Ctrl+P открывает этот же список. Создаётся
		/// кодом, как кнопки веера (EditIssuesForm.AddRollerMismatchButtons); видимость — ProcessToolbar.
		/// </summary>
		private void AddChangePositionButton()
		{
			tbbChangePosition = new ToolStripDropDownButton("Изменить позиционирование")
			{
				// Значком, как соседи по кластеру веера (тулбар значками — пожелание Миши 19.09.2026); название — в подсказке.
				DisplayStyle = ToolStripItemDisplayStyle.Image,
				Image = Globals.GetIcon("position.png"),
				ToolTipText = "Изменить позиционирование выпусков в выделенных окнах (Ctrl+P)",
				Visible = false
			};
			foreach (KeyValuePair<RollerPositions, string> command in Issue.PositionCommands())
				tbbChangePosition.DropDownItems.Add(new ToolStripMenuItem(command.Value) { Tag = command.Key });
			tbbChangePosition.DropDownItemClicked += (s, e) =>
			{
				try
				{
					// Список закрывается после щелчка — вопросы и чек-лист не должны всплывать поверх него.
					tbbChangePosition.HideDropDown();
					ChangePositionInSelectedWindows((RollerPositions)e.ClickedItem.Tag, e.ClickedItem.Text);
				}
				catch (Exception ex)
				{
					ErrorManager.PublishError(ex);
				}
			};
			tsCampaign.Items.Insert(tsCampaign.Items.IndexOf(tbbReplaceRoller) + 1, tbbChangePosition);
		}

		internal CampaignForm(Campaign campaign, TariffGrid tariffGrid)	: this()
		{
			_campaign = campaign;
			_campaign.Refresh();
			_firm = campaign.Action.Firm;
            _tariffGrid = tariffGrid;
            //SetTariffGrid(tariffGrid);

			tbbModules.Image = IsPackModuleCampaign ? Globals.GetImage(Constants.ActionsImages.PackModule) 
					: Globals.GetImage(Constants.ActionsImages.Module);
		}

        private void CampaignForm_Load(object sender, EventArgs e)
        {
            try
            {
                Application.DoEvents();
                Cursor = Cursors.WaitCursor;

                ProcessToolbar();
                HideRedundantToolbarSeparators();
                SetFormCaption();
                SetTariffGrid();
                if (!(_tariffGrid is IRollerGrid))
                    HideGridWithCurrentIssues();
			
                InitModulesList();
                if(IsSponsorPrograEditing)
                    InitSponsorProgramList();

                if (RollerIssuesGrid != null)
                {
                    RollerIssuesGrid.IsPopUpMenuAllowed = false;
                    RollerIssuesGrid.ExcludeSpecialTariffs = true;
                    RollerIssuesGrid.ShowUnconfirmed = tbbShowUnconfirmed.Checked;
                }

                if (IsSimplelCampaign)
                {
                    EnableWindowSelectionActions();
                    EnableIssueDragDrop();
                    // Массовая замена роликов — только при видимых номерах роликов (как в веере).
                    tbbReplaceRoller.Enabled = btnShowRollerNumbers.Checked;
                    btnShowRollerNumbers.CheckedChanged += (s, args) => tbbReplaceRoller.Enabled = btnShowRollerNumbers.Checked;
                }
                else if (IsModuleCampaign)
                    EnableWeekNavigationKeys();

                _campaign?.DisplayCampaignData(lstStat);
                tbSetActionPrice.Enabled = CampaignAction != null && CampaignAction.TariffPrice != 0;

                grdRollers.ObjectDeleted += GrdRollers_ObjectDeleted;
                grdCurrentCampaignIssues.ObjectsDeleted += grdCurrentCampaignIssues_ObjectsDeleted;

                grdCurrentCampaignIssues.MultiSelect = true;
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

        protected virtual Firm Firm
		{
			get { return _firm; }
		}

		/// <summary>
		/// Акция текущего грида. У обычной кампании (<see cref="_campaign"/>) берётся из неё;
		/// у веерного размещения (<see cref="EditIssuesForm"/>) своей кампании нет - форма
		/// работает сразу со всей акцией, поэтому там переопределяется.
		/// </summary>
		protected virtual ActionOnMassmedia CampaignAction
		{
			get { return _campaign == null ? null : _campaign.Action; }
		}

		private bool IsSimplelCampaign
		{
			[DebuggerStepThrough]
			get 
			{
                // Это либо простая кампания либо спонсорская, но редактируем ролики
                return _campaign != null && (_campaign.CampaignType == Campaign.CampaignTypes.Simple 
					|| (_campaign.CampaignType == Campaign.CampaignTypes.Sponsor && _tariffGrid is RollerIssuesGrid3)) ; 
			}
		}

		/// <summary>Линейная кампания — без бонусных роликов спонсорской, которые идут в той же форме (IsSimplelCampaign).</summary>
		private bool IsLinearCampaign
		{
			get { return _campaign != null && _campaign.CampaignType == Campaign.CampaignTypes.Simple; }
		}

		private bool IsSponsorCampaign
		{
			[DebuggerStepThrough]
			get { return _campaign != null && _campaign.CampaignType == Campaign.CampaignTypes.Sponsor; }
		}

		private bool IsSponsorPrograEditing
        {
            [DebuggerStepThrough]
            get { return _tariffGrid is ProgramIssuesGrid2; }
        }

        private bool IsPackModuleCampaign
		{
			[DebuggerStepThrough]
			get { return _campaign != null && _campaign.CampaignType == Campaign.CampaignTypes.PackModule; }
		}

		private bool IsModuleCampaign
		{
			[DebuggerStepThrough]
			get { return _campaign != null && _campaign.CampaignType == Campaign.CampaignTypes.Module; }
		}

		private bool IsRangeCampaign 
		{ 
			get { return _tariffGrid is TariffWithRangeGrid; } 
		}

		internal bool ChangeFlag
		{
			get { return changeFlag; }
		}

		private TariffGridWithCampaignIssues RollerIssuesGrid
		{
			[DebuggerStepThrough]
			get { return _tariffGrid as TariffGridWithCampaignIssues; }
		}

		private ProgramIssuesGrid2 SponsorIssuesGrid
		{
			get { return _tariffGrid as ProgramIssuesGrid2; }
		}

		#region IMediaControlContainer Members

		public bool IsPlaying
		{
			set { tsbStop.Enabled = value; }
		}

		#endregion

		private void tbbStart_CheckedChanged(object sender, EventArgs e)
		{
			// if editing program issies and action is confirmed - select advert type
			if (tbbStart.Checked)
			{
				tbbTemplate.Checked = false;
				if (SponsorIssuesGrid != null && _campaign.Action.IsConfirmed)
				{
					Entity entity = EntityManager.GetEntity((int)Entities.AdvertTypeChild);
					SelectionForm form = new SelectionForm(entity, entity.GetContent().DefaultView, "Выбор предмета рекламы");
					if (form.ShowDialog(this) == DialogResult.OK)
					{
						SponsorIssuesGrid.AdvertType = form.SelectedObject;
					}
					else
					{
						UserMessage.ShowExclamation(Properties.Resources.AdvertTypeMastBeSelected);
						tbbStart.Checked = false;
						return;
					}
				}
			}
			else
			{
				if (SponsorIssuesGrid != null)
					SponsorIssuesGrid.AdvertType = null;
            }

            SetEditMode();
        }

		private void SetEditMode()
		{
			_tariffGrid.EditMode = tbbTemplate.Checked ? EditMode.Template : (tbbStart.Checked) ? EditMode.Edit : EditMode.View;
			if (_selectionActionsEnabled)
				_tariffGrid.InternalGrid.MultiSelect = (_tariffGrid.EditMode == EditMode.View);
		}

		/// <summary>
		/// Имя файла справки в Client\Help\ (например "veer.html") — экран называет свой файл
		/// (в конструкторе, до ProcessToolbar), а кнопка "Справка" и её показ/скрытие уже общие,
		/// см. ShowHelp. Не задано — кнопки нет, справки для этого экрана ещё не написано.
		/// </summary>
		protected string HelpFileName { get; set; }

		protected virtual void ProcessToolbar()
		{
			tbbHelp.Visible = !string.IsNullOrEmpty(HelpFileName);
            tbMarkPrimeWindows.Visible = btnShowDisabled.Visible = btnShowMarked.Visible = IsSimplelCampaign;
            btnShowRollerNumbers.Visible = IsSimplelCampaign || IsRangeCampaign;
            tbbReplaceRoller.Visible = IsSimplelCampaign;
            // У бонусных роликов спонсорской (та же форма) смены позиции по окнам нет: позиция меняет расход бонуса.
            tbbChangePosition.Visible = IsLinearCampaign;
            tsbMuteRoller.Enabled = IsSimplelCampaign;
			tsbMuteRoller.Visible = tbbPosition.Visible = tbbPlay.Visible = tsbStop.Visible = toolStripSeparator3.Visible = !(_tariffGrid is ProgramIssuesGrid2);
            tbbAdvertType.Visible = !(_tariffGrid is ProgramIssuesGrid2) && !(_tariffGrid is PackModuleGrid);
            tbbModules.Visible = IsModuleCampaign || IsPackModuleCampaign;
			if (IsPackModuleCampaign)
				tbbModules.Text = "Выбор пакета";

            tbbTemplate.Visible = tbbTemplate2.Visible = tbbTemplate3.Visible = tbbTemplateUndo.Visible = 
				!(IsModuleCampaign || IsPackModuleCampaign || _tariffGrid is ProgramIssuesGrid2);
			// Менеджерский коэффициент — свойство одной кампании, у веера (много кампаний) его нет.
			tbSetManagerDiscount.Visible = !IsRangeCampaign;
		}

		/// <summary>
		/// Кнопки тулбара по-разному скрываются для линейки, веера, модулей и спонсорских —
		/// из-за этого разделители оказываются в начале, в конце или по нескольку подряд.
		/// Оставляем только те, что стоят между видимыми кнопками, по одному. Только скрывает,
		/// поэтому вызывается после того, как видимость кнопок окончательно выставлена (и
		/// повторно — если наследник потом дописал в тулбар свои кнопки). Available, а не
		/// Visible: до показа формы Visible у всех кнопок читается как false.
		/// </summary>
		protected void HideRedundantToolbarSeparators()
		{
			ToolStripItem lastSeparator = null;
			bool separatorAllowed = false;
			foreach (ToolStripItem item in tsCampaign.Items)
			{
				if (!item.Available)
					continue;

				if (item is ToolStripSeparator)
				{
					if (separatorAllowed)
					{
						lastSeparator = item;
						separatorAllowed = false;
					}
					else
						item.Available = false;
				}
				else
				{
					lastSeparator = null;
					separatorAllowed = true;
				}
			}

			// Разделитель в самом конце — справа от него ничего не видно.
			if (lastSeparator != null)
				lastSeparator.Available = false;
		}

		/// <summary>
		/// Полностью гасит панель инструментов формы. Нужно для веера акции без линейных
		/// кампаний: сетка пустая, любые действия тулбара бессмысленны и часть падает с ошибкой.
		/// </summary>
		protected void DisableToolbar()
		{
			SetToolbarEnabled(false);
		}

		/// <summary>
		/// Веер гасит тулбар не только на акции без линейных кампаний, но и когда пользователь
		/// снял все галочки в чек-листе кампаний, — и включает обратно при новом выборе.
		/// </summary>
		protected void SetToolbarEnabled(bool enabled)
		{
			tsCampaign.Enabled = enabled;
		}

		private void InitModulesList()
		{
			if(tbbModules.Visible)
			{
				ToolStripDropDown dropDown = new ToolStripDropDown();
				DateTime currentDate = _tariffGrid.CurrentDate;
				bool isFind = false;
				_campaign.ClearModuleList();
				foreach(DataRow row in GetModuleList(currentDate < DateTime.Today ? currentDate : DateTime.Today))
				{
					PresentationObject module = CreateModule(row);
                    ToolStripButton item = new ToolStripButton(row["name"].ToString(), null, ModuleSelected, module.IDs[0].ToString())
                    {
                        Tag = module
                    };
                    if (_campaign.HasModuleIssue(module))
						item.Font = new Font(item.Font, FontStyle.Bold);
					dropDown.Items.Add(item);

					if (((IRollerGrid)_tariffGrid).Module != null && ((IsModuleCampaign && ((IRollerGrid)_tariffGrid).Module["moduleID"].ToString() == row["moduleID"].ToString()) 
						|| (IsPackModuleCampaign && ((IRollerGrid)_tariffGrid).Module["packModuleID"].ToString() == row["packModuleID"].ToString())))
						isFind = true;
				}
				tbbModules.DropDown = dropDown;
				if (!isFind)
				{
					InitModule(null, tbbModules.Text, false);
				}
			}
		}

		private DataRowCollection GetModuleList(DateTime date)
		{
			if(IsModuleCampaign)
				return ((CampaignOnSingleMassmedia)_campaign).Massmedia.GetModules(date).Rows;
			if(IsPackModuleCampaign)
				return PackModule.LoadModules(date).Rows;
			return null;
		}

		private PresentationObject CreateModule(DataRow row)
		{
			if(IsPackModuleCampaign) return new PackModule(row);
			return new Module(row);
		}

		private void ModuleSelected(object sender, EventArgs e)
		{
			try
			{
				Cursor.Current = Cursors.WaitCursor;
                Application.DoEvents();

                ToolStripButton button = (ToolStripButton)sender;
				InitModule(button.Tag, button.Text, true);
			}
			catch(Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
			finally
			{
				Cursor.Current = Cursors.Default;
                Application.DoEvents();
            }
        }

		/// <summary>В кампании уже есть выпуски: Campaign.startDate ведёт ActionRecalculate (MIN даты выпуска).</summary>
		private bool CampaignHasIssues()
		{
			if (_campaign == null || _campaign.IsNew) return false;
			// ReloadData, не Refresh: Refresh поднимает ObjectChanged для родительской ActionForm (см. CampaignStatusChanged).
			_campaign.ReloadData();
			return _campaign.StartDate != DateTime.MinValue;
		}

		/// <summary>Дата первого выпуска модуля в этой кампании (CampaignModuleIssuesRetrieve сортирует по issueDate).</summary>
		private DateTime? GetFirstModuleIssueDate(Module module)
		{
			if (_campaign == null || _campaign.IsNew || !IsModuleCampaign) return null;
			Dictionary<string, object> ps = DataAccessor.CreateParametersDictionary();
			ps["campaignId"] = _campaign.CampaignId;
			ps["moduleId"] = module.ModuleId;
			DataTable issues = DataAccessor.LoadDataSet("CampaignModuleIssuesRetrieve", ps).Tables[0];
			if (issues.Rows.Count == 0) return null;
			return Convert.ToDateTime(issues.Rows[0]["issueDate"]).Date;
		}

		private void InitModule(object module, string title, bool fNeedRefresh)
		{
			_tariffGrid.Clear();
            IRollerGrid rollerGrid = (IRollerGrid)_tariffGrid;

			if (rollerGrid.RollerPosition != RollerPositions.Undefined)
				tbbPosition.DropDownItems[0].PerformClick();


            // Работа уже начата (есть выпуски) - остаёмся на неделе, где стоим; прыжок на старт
            // прайс-листа нужен только пока в кампании выпусков нет.
            // У самого модуля есть выпуски в этой кампании - открываем неделю его первого выпуска
            // (каждый модуль в кампании - отдельная работа); иначе остаёмся на текущей неделе.
            bool keepWeek = false;
            if (module is Module)
            {
                DateTime? firstIssue = GetFirstModuleIssueDate((Module)module);
                if (firstIssue.HasValue)
                {
                    _tariffGrid.CurrentDate = firstIssue.Value;
                    keepWeek = true;
                }
            }
            if (!keepWeek)
                keepWeek = module != null && CampaignHasIssues();

            if (!keepWeek && module is Module currentModule && currentModule.ClosestPricelistStartDate > DateTime.Today)
                _tariffGrid.CurrentDate = currentModule.ClosestPricelistStartDate;

            ((IRollerGrid)_tariffGrid).Module = (PresentationObject)module;
			if (fNeedRefresh)
				_tariffGrid.RefreshGrid();

			tbbModules.Text = title;
			if(_tariffGrid.Pricelist != null)
			{
                tbbPosition.Enabled = !_tariffGrid.Pricelist.CheckTariffWithMaxCapacity();
				tsbMuteRoller.Enabled = !_tariffGrid.Pricelist.HasRollerAssigned;
				if (!keepWeek && _tariffGrid.Pricelist.StartDate > DateTime.Today)
				{
					_tariffGrid.CurrentDate = _tariffGrid.Pricelist.StartDate;
                    Jump2CurrentDate();
				}
            }
        }

		protected virtual void SetFormCaption()
		{
            if (_campaign is CampaignOnSingleMassmedia smc)
                Text = string.Format("Просмотр информации на радиостанции {0}", smc.MassmediaNameWithGroup);
            else
                Text = "Пакетная модульная рекламная кампания";
        }

		private void SetTariffGrid()
		{
			_tariffGrid.Dock = DockStyle.Fill;
			_tariffGrid.Name = "tariffGrid";

			splitContainer5.Panel1.Controls.Add(_tariffGrid);
			splitContainer5.Panel2Collapsed = !IsPackModuleCampaign;

            if (IsSimplelCampaign && _tariffGrid is TariffWindowGrid grid2)
                grid2.ShowDisabledWindows = btnShowDisabled.Checked;

            SetEventHandlersFromGridEvents(_tariffGrid);

            if (_tariffGrid is TariffGridWithCampaignIssues grid)
            {
                grid.Campaign = _campaign;
				grid.ShowMessages = true;
                if (IsSimplelCampaign || IsSponsorCampaign)
                    grid.RefreshGrid();
            }

			if (IsPackModuleCampaign)
			{
				InitDetailsGrid();
			}
		}

		private void InitDetailsGrid()
		{
			packDetails = new SmartGrid
			{
				Dock = DockStyle.Fill,
				Name = "packDetails",
				CaptionVisible = true,
				Caption = "Детальная информация по радиостанции",
				MenuEnabled = false,
				QuickSearchVisible = false
			};
			packDetails.InternalGrid.ReadOnly = true;
			splitContainer5.Panel2.Controls.Add(packDetails);
		}

		private void SetEventHandlersFromGridEvents(TariffGrid grid)
		{
			grid.CampaignStatusChanged += CampaignStatusChanged;
			grid.CellClicked += grid_CellClicked;
			grid.GridRefreshed += delegate
										{
											if (IsPackModuleCampaign || IsModuleCampaign)
												InitModulesList();
											if (!IsSponsorPrograEditing)
												InitRollersList();
                                            grdCurrentCampaignIssues.Clear();
											grdIssues.Clear();
											packDetails?.Clear();
											SetStatus(null);
											if (IsSimplelCampaign)
											{
												MarkPrimeWindows(null, null);
												MarkMarkedWindows(null, null);
											}
											tbSetActionPrice.Enabled = CampaignAction != null && CampaignAction.TariffPrice != 0;
										};
		}

		private void InitRollersList()
		{

			//Entity rollerEntity = (Entity)Roller.GetEntity().Clone();
			//rollerEntity.AttributeSelector = (int)Roller.AttributeSelectors.NameOnly;
			grdRollers.Entity = EntityManager.GetEntity((int)Entities.ActionRollers); // rollerEntity;
			SetRollerDataSource();
			EnableEditButtons();
		}

		private void InitSponsorProgramList()
        {
            grdRollers.Caption = "Программы";
            grdRollers.Entity = SponsorProgram.GetEntity();
            grdRollers.DataSource = ((CampaignOnSingleMassmedia)_campaign).Massmedia.GetSponsorPrograms(true).DefaultView;
        }

        private void EnableEditButtons()
		{
            tbbTemplate.Enabled = tbbTemplate2.Enabled = tbbTemplate3.Enabled = tbbPlay.Enabled = tbbStart.Enabled = grdRollers.InternalGrid.RowCount > 0;
        }

		private void SetRollerDataSource()
		{
			PresentationObject selected = grdRollers.SelectedObject;
			
			if ((IsPackModuleCampaign || IsModuleCampaign) && ((IRollerGrid)_tariffGrid).Module != null)
			{
				Dictionary<string, object> parameters = DataAccessor.CreateParametersDictionary();
				if (_tariffGrid.StartDate == DateTime.MinValue || _tariffGrid.FinishDate == DateTime.MinValue)
					return;
				parameters["startDate"] = _tariffGrid.StartDate;
				parameters["finishDate"] = _tariffGrid.FinishDate;
                parameters[Campaign.ParamNames.CampaignId] = _campaign.CampaignId;
                if (IsPackModuleCampaign)
					parameters[PackModule.ParamNames.PackModuleId] = ((IRollerGrid) _tariffGrid).Module.IDs[0];
				else if (IsModuleCampaign)
					parameters[Module.ParamNames.ModuleId] = ((IRollerGrid) _tariffGrid).Module.IDs[0];
				DataSet data = DataAccessor.LoadDataSet("RollersForModule", parameters);
				if (data.Tables.Count > 0 && data.Tables[0].Rows.Count > 0)
				{
					// ???? ????? ?????, ??? ?????? ??? ?????? ??? ?????? ???????? ????? "??? ????"
					grdRollers.Entity = EntityManager.GetEntity((int)Entities.CommonRollers);
                    grdRollers.DataSource = data.Tables[0].DefaultView;
					return;
				}
			}

            grdRollers.DataSource = Firm.GetRollers().DefaultView;
            if (grdRollers.Contains(selected))
			{
				grdRollers.SelectedObject = selected;
				grdRollers.Select();
			}
		}

		/// <summary>
		/// Кнопка «Установить цену акции» доступна, когда цена по тарифу не нулевая. Шаблон в веере
		/// перерисовывает сетку только если его даты пересекаются с показанным периодом, поэтому
		/// после него доступность пересчитываем явно (акция уже пересчитана в FrmGenerator).
		/// </summary>
		private void UpdateSetActionPriceEnabled()
		{
			tbSetActionPrice.Enabled = CampaignAction != null && CampaignAction.TariffPrice != 0;
		}

		private void CampaignStatusChanged()
		{
			using (OperationScope.Start("CampaignStatusChanged"))
			{
			try
			{
				//campaign.RecalculateAction();
				// ReloadData вместо Refresh: освежаем только локальную панель кампании.
				// Refresh() поднимает ObjectChanged, на который подписан грид/дерево
				// родительской (невидимой) ActionForm — они перерисовывались на каждый клик.
				_campaign.ReloadData();
				_campaign.DisplayCampaignData(lstStat);
				changeFlag = true;
				HighlightSelectedModule();
				RefreshDetails(_tariffGrid.CurrentTariffWindow);
			}
			catch(Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
			}
		}

		private void HighlightSelectedModule()
		{
			if(IsModuleCampaign || IsPackModuleCampaign)
			{
				ToolStripItem item = tbbModules.DropDown.Items[((IRollerGrid)_tariffGrid).Module.IDs[0].ToString()];
				if(_campaign.HasModuleIssue(((IRollerGrid)_tariffGrid).Module))
					item.Font = new Font(item.Font, FontStyle.Bold);
				else
					item.Font = new Font(item.Font, FontStyle.Regular);
			}
		}

		private void grid_CellClicked(ITariffWindow tariffWindow)
		{
			try
			{
				Application.DoEvents();
				Cursor.Current = Cursors.WaitCursor;

				if (tariffWindow != null && _tariffGrid.EditMode == EditMode.Template)
				{
					_template.SetTime(tariffWindow.WindowDate);
					_template.Parameters["Window"] = tariffWindow.WindowDate.TimeOfDay;
					if (Globals.ShowQuestion(_template.IsModeAdd ? "StartIssueGeneration" : "StartIssuesDeleteByTemplate", _template.Parameters) == DialogResult.Yes)
					{
						FrmGenerator form;
						if (_tariffGrid is ProgramIssuesGrid2)
						{
							form =
								new FrmGenerator(_template, _campaign, SponsorIssuesGrid.SponsorProgram,
												 tariffWindow.TariffId, tariffWindow.Price,
												 ((SponsorPricelist)SponsorIssuesGrid.Pricelist).Bonus);
						}
						else if (IsRangeCampaign)
						{
							TariffWithRangeGrid rangeGrid = (TariffWithRangeGrid)_tariffGrid;
							form = new FrmGenerator(
								_template,
								windowDate => rangeGrid.AddIssuesRange(windowDate, _template.IgnoreWindowsWithTheSameFirmIssue),
								rangeGrid.DeleteIssuesRange);
						}
						else
						{
							form =
								new FrmGenerator(_template, ((IRollerGrid)_tariffGrid).Roller, RollerIssuesGrid.RollerPosition,
								_campaign, RollerIssuesGrid.Pricelist, ((IRollerGrid)_tariffGrid).Module, Grantor == null ? null : (int?)Grantor.Id);
						}

						form.ShowDialog(this);
						_lastTemplateAddedIssues = form.AddedObjects.Count > 0 ? form.AddedObjects : null;
						tbbTemplateUndo.Enabled = _lastTemplateAddedIssues != null;

						if (_template.IsDateCovered(_tariffGrid.StartDate, _tariffGrid.FinishDate))
						{
							RefreshGrid();
						}
						if (!(_tariffGrid is TariffWithRangeGrid))
							CampaignStatusChanged();
						else
							UpdateSetActionPriceEnabled();
					}
				}

				ShowWindowIssues(tariffWindow);
			}
			catch(Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
			finally
			{
				Cursor = Cursors.Default;
			}
		}

		protected virtual void ShowWindowIssues(ITariffWindow tariffWindow)
		{
			grdIssues.Clear();
			grdCurrentCampaignIssues.Clear();

			if (tariffWindow != null && _tariffGrid.IsActiveCellSelected && _tariffGrid.IssueEntity != null)
			{
				Entity issueEntity = (Entity)_tariffGrid.IssueEntity.Clone();
				if(_tariffGrid is ProgramIssuesGrid2)
				{
					issueEntity.AttributeSelector = (int)ProgramIssue.AttributeSelectors.FirmNameOnly;
					grdIssues.Entity = issueEntity;
					grdIssues.DataSource =
						((TariffWindowWithProgramIssue)tariffWindow).LoadIssues(RollerIssuesGrid.ShowUnconfirmed, issueEntity).DefaultView;
				}
				else
				{
					Entity currentCampaignIssueEntity = (Entity)issueEntity.Clone();
					currentCampaignIssueEntity.AttributeSelector = Issue.AttributeSelectorShort;
					grdCurrentCampaignIssues.Entity = currentCampaignIssueEntity;
					DataTable dtIssues = tariffWindow.LoadIssues(RollerIssuesGrid.ShowUnconfirmed, currentCampaignIssueEntity);
					DataTable dtForCurrentCampaign = RollerIssuesGrid.ShowUnconfirmed
						? dtIssues
						: tariffWindow.LoadIssues(true, currentCampaignIssueEntity);
					if (dtForCurrentCampaign.Rows.Count > 0)
						grdCurrentCampaignIssues.DataSource = GetCurrentCampaignIssues(dtForCurrentCampaign);

					grdIssues.Entity = (Entity)EntityManager.GetEntity((int)Entities.Issue).Clone();
					grdIssues.Entity.AttributeSelector = Issue.AttributeSelectorFull;

					if (issueEntity.Id == (int)Entities.ModuleIssue)
						dtIssues = tariffWindow.LoadIssues(RollerIssuesGrid.ShowUnconfirmed, grdIssues.Entity);
					if (dtIssues.Rows.Count > 0)
						grdIssues.DataSource = dtIssues.DefaultView;
				}
			}
			SetStatus(tariffWindow);

			RefreshDetails(tariffWindow);
		}

		private void SetStatus(ITariffWindow tariffWindow)
		{
            toolStripStatusLabelSelected.Text =
                (tariffWindow != null && _tariffGrid.IsActiveCellSelected)
                    ? string.Format("Выбранное окно: '{0}'",
                                    tariffWindow.WindowDate.ToString(IsPackModuleCampaign ? "dd.MM.yyyy" : "dd.MM.yyyy HH:mm"))
                    : "Окно не выбрано";
        }

		private void RefreshDetails(ITariffWindow tariffWindow)
		{
			if (IsPackModuleCampaign && packDetails != null)
			{
				packDetails.Clear();
				if (tariffWindow != null)
				{
					packDetails.DataSource = ((TariffWindowPackModule) tariffWindow).GetDetails(RollerIssuesGrid.ShowUnconfirmed);
				}
			}
		}

		private DataView GetCurrentCampaignIssues(DataTable dtIssues)
		{
			DataTable dtCurrentIssues = dtIssues.Clone();
			foreach(DataRow row in dtIssues.Select(string.Format("campaignId = {0}", _campaign.CampaignId)))
				dtCurrentIssues.ImportRow(row);
			return dtCurrentIssues.DefaultView;
		}

		protected virtual void RefreshGrid()
		{
			try
			{
				Application.DoEvents();
				Cursor = Cursors.WaitCursor;

				_tariffGrid.RefreshGrid();
                //if(bDoClick) grid_CellClicked(tariffGrid.CurrentTariffWindow);
            }
			finally
			{
				Cursor = Cursors.Default;
			}
		}

		private void grdRollers_ObjectSelected(PresentationObject presentationObject)
		{
			try
			{
				IRollerGrid rollerGrid = _tariffGrid as IRollerGrid;
				if (rollerGrid != null)
				{
					rollerGrid.Roller = new Roller(((ActionRoller)presentationObject).RollerId);
				}
				else
				{
					SponsorIssuesGrid.SponsorProgram = (SponsorProgram)presentationObject;
					_tariffGrid.RefreshGrid();
				}
			}
			catch(Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
		}

		private void tbbPosition_DropDownItemClicked(object sender, ToolStripItemClickedEventArgs e)
		{
			try
			{
				Application.DoEvents();
				Cursor = Cursors.WaitCursor;

				tbbPosition.Text = e.ClickedItem.Text;
				IRollerGrid rollerGrid = (IRollerGrid)_tariffGrid;

				rollerGrid.RollerPosition =
						(RollerPositions)Enum.Parse(typeof(RollerPositions), e.ClickedItem.Tag.ToString());
			}
			finally
			{
				Cursor = Cursors.Default;
			}
		}

		private void tbbShowUnconfirmed_Click(object sender, EventArgs e)
		{
			try
			{
				_tariffGrid.ShowUnconfirmed = tbbShowUnconfirmed.Checked;
                if (_tariffGrid is IRollerGrid grid && (grid.Module == null && (IsPackModuleCampaign || IsModuleCampaign))) return;

                RefreshGrid();
			}
			catch(Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
			finally
			{
				Cursor = Cursors.Default;
			}
		}

		private void tbbRefresh_Click(object sender, EventArgs e)
		{
			try
			{
				tbbStart.Checked = false;
                RefreshGrid();
			}
			catch(Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
		}

		private void tbbReplaceRoller_Click(object sender, EventArgs e)
		{
			try
			{
				ReplaceRollerInSelectedWindows();
			}
			catch (Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
		}

		private void tbbHelp_Click(object sender, EventArgs e)
		{
			try
			{
				ShowHelp();
			}
			catch (Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
		}

		/// <summary>
		/// Открывает HelpFileName из Client\Help\ (обычный файл на диске рядом с exe, не
		/// EmbeddedResource — правится текстом без пересборки, см. HelpViewerForm). Кнопка
		/// видна только когда HelpFileName задан (ProcessToolbar), так что null сюда в
		/// норме не попадает — проверка на всякий случай.
		/// </summary>
		private void ShowHelp()
		{
			if (string.IsNullOrEmpty(HelpFileName))
				return;

			string path = System.IO.Path.Combine(Application.StartupPath, "Help", HelpFileName);
			HelpViewerForm.ShowHelp("Справка — " + Text, path);
		}

		private void grdCurrentCampaignIssues_ObjectDeleted(PresentationObject presentationObject)
		{
			try
			{
				ProcessCurrentCampaignIssuesDelete(new List<PresentationObject> { presentationObject });
			}
			catch(Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
		}

		private void grdCurrentCampaignIssues_ObjectsDeleted(IList<PresentationObject> presentationObjects)
		{
			try
			{
				ProcessCurrentCampaignIssuesDelete(presentationObjects);
			}
			catch (Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
		}

		protected virtual void ProcessCurrentCampaignIssuesDelete(IList<PresentationObject> presentationObjects)
		{
			if (_campaign == null) return;

			_campaign.RecalculateAction();
			// Сюда теперь приходит только одиночное удаление выпуска из списка
			// grdCurrentCampaignIssues: текущее окно валидно, точечная перерисовка корректна и
			// дешева. Если текущего окна нет / ячейка не выбрана — откат на полный рефреш (иначе
			// RefreshCurrentCell упадёт на null-окне). Массовое удаление по выделению рефрешит
			// само (DeleteIssuesInSelectedWindows) и сюда не заходит.
			bool canRefreshSingleCell = presentationObjects != null
				&& presentationObjects.Count == 1
				&& _tariffGrid.CurrentTariffWindow != null
				&& _tariffGrid.IsActiveCellSelected;
			if (canRefreshSingleCell)
			{
				if (_tariffGrid is RollerIssuesGrid3 grid && _tariffGrid.CurrentTariffWindow is TariffWindow currentWindow)
				{
					int rollerId = ParseHelper.GetInt32FromObject(presentationObjects[0][Roller.ParamNames.RollerId], 0);
					if (rollerId != 0)
						grid.RemoveIssueFromCache(currentWindow.WindowId, rollerId);
				}
				((IRollerGrid)_tariffGrid).RefreshCurrentCell(grdCurrentCampaignIssues.ItemsCount > 0, TariffGridRefreshMode.WithDelete);
			}
			else
				RefreshGrid();
			ShowWindowIssues(_tariffGrid.CurrentTariffWindow);
			CampaignStatusChanged();
		}

		/// <summary>
		/// Включает множественное выделение ячеек тарифной сетки (прямоугольник + Ctrl) и
		/// горячие клавиши по выделению: Del — удалить выпуски текущей кампании, Insert —
		/// разместить выбранный ролик, PgUp/PgDn — листать недели. Только для простых
		/// кампаний (RollerIssuesGrid3) и веера (EditIssuesForm). Выделять окна следует в
		/// режиме просмотра: в режиме редактирования клик по ячейке добавляет выпуск.
		/// </summary>
		protected void EnableWindowSelectionActions()
		{
			_selectionActionsEnabled = true;
			DataGridView grid = _tariffGrid.InternalGrid;
			grid.MultiSelect = true;
			grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
			grid.KeyDown -= TariffGrid_KeyDown;
			grid.KeyDown += TariffGrid_KeyDown;
		}

		/// <summary>
		/// Вешает на тарифную сетку только листание недель по PgUp/PgDn — без множественного
		/// выделения и массовых Insert/Del. Для кампаний, где операции по выделению
		/// неприменимы (модульная), но пролистывать недели клавиатурой удобно.
		/// </summary>
		protected void EnableWeekNavigationKeys()
		{
			DataGridView grid = _tariffGrid.InternalGrid;
			grid.KeyDown -= TariffGrid_KeyDown;
			grid.KeyDown += TariffGrid_KeyDown;
		}

		private void TariffGrid_KeyDown(object sender, KeyEventArgs e)
		{
			// PgUp/PgDn — листание недель, доступно везде, где навешан обработчик.
			// Del/Insert/Ctrl+R — только когда включены операции по выделению
			// (_selectionActionsEnabled): конкретная логика в DeleteIssuesInSelectedWindows /
			// AddIssuesInSelectedWindows / ReplaceRollerInSelectedWindows (virtual, override в
			// EditIssuesForm для веера). PgUp/PgDn гасим, иначе DataGridView вдобавок
			// прокрутит строки на страницу.
			switch (e.KeyCode)
			{
				case Keys.PageUp:
				case Keys.PageDown:
					break;
				case Keys.Delete:
				case Keys.Insert:
					if (!_selectionActionsEnabled)
						return;
					break;
				case Keys.R:
					// Ctrl+R — иначе перехватывали бы обычный ввод буквы "R".
					if (!_selectionActionsEnabled || !e.Control)
						return;
					break;
				case Keys.P:
					// Ctrl+P — список «Изменить позиционирование»; там, где кнопки нет (бонусные ролики), клавиша не работает.
					if (!_selectionActionsEnabled || !e.Control || !tbbChangePosition.Available || !tbbChangePosition.Enabled || !tsCampaign.Enabled)
						return;
					break;
				default:
					return;
			}

			e.Handled = true;
			e.SuppressKeyPress = true;

			try
			{
				switch (e.KeyCode)
				{
					case Keys.Delete: DeleteIssuesInSelectedWindows(); break;
					case Keys.Insert: AddIssuesInSelectedWindows(); break;
					case Keys.R: ReplaceRollerInSelectedWindows(); break;
					case Keys.P: tbbChangePosition.ShowDropDown(); break;
					case Keys.PageUp: _tariffGrid.GoToPreviousPeriod(); break;
					case Keys.PageDown: _tariffGrid.GoToNextPeriod(); break;
				}
			}
			catch (Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
		}

		/// <summary>
		/// Массовое добавление выбранного ролика в выделенные окна тарифной сетки (Insert) —
		/// симметрично Del. Каждое окно — своя транзакция (как одиночный клик), частичный
		/// успех возможен; ошибки собираем и показываем, один RefreshGrid + пересчёт после
		/// всего пакета. Базовая версия — простая линейная кампания (RollerIssuesGrid3),
		/// переопределение в EditIssuesForm — веер.
		/// </summary>
		protected virtual void AddIssuesInSelectedWindows()
		{
			if (_campaign == null || !(_tariffGrid is RollerIssuesGrid3 grid))
				return;

			if (((IRollerGrid)_tariffGrid).Roller == null)
			{
				UserMessage.ShowExclamation(MessageAccessor.GetMessage("RollerNotSelected"));
				return;
			}

			List<TariffWindowWithRollerIssues> windows = new List<TariffWindowWithRollerIssues>();
			foreach (ITariffWindow window in _tariffGrid.GetSelectedTariffWindows())
				if (window is TariffWindowWithRollerIssues rollerWindow)
					windows.Add(rollerWindow);

			if (windows.Count == 0)
				return;

			if (UserMessage.ShowQuestion(
					string.Format("Разместить ролик в выбранных окнах? ({0} шт.)", windows.Count)) != DialogResult.Yes)
				return;

			int addedCount = 0;
			DataTable addErrors = SmartGrid.CreateDeleteErrorsTable();
			int errorRowNumber = 1;
			try
			{
				Cursor = Cursors.WaitCursor;
				foreach (TariffWindowWithRollerIssues window in windows)
				{
					try
					{
						grid.AddIssueToWindow(window);
						addedCount++;
					}
					catch (Exception ex)
					{
						SmartGrid.AddDeleteError(addErrors, errorRowNumber++,
							window.WindowDate.ToString("dd.MM.yyyy HH:mm"), ErrorManager.GetErrorMessage(ex));
					}
				}
			}
			finally
			{
				Cursor = Cursors.Default;
			}

			if (addedCount > 0)
			{
				_campaign.RecalculateAction();
				RefreshGrid();
				ShowWindowIssues(_tariffGrid.CurrentTariffWindow);
				CampaignStatusChanged();
			}

			if (addErrors.Rows.Count > 0)
				SmartGrid.ShowDeleteErrors(addErrors, "Ошибки массового добавления");
			else
				UserMessage.ShowInformation(string.Format("Добавлено выпусков: {0}.", addedCount));
		}

		/// <summary>
		/// Массовое удаление выпусков текущей кампании в выбранных окнах тарифной сетки.
		/// IssueID берём из существующего пути LoadIssues по каждому окну (без правки SQL),
		/// фильтруем по текущей кампании, удаляем каждый выпуск через IssueIUD
		/// (PresentationObject.Delete -> DataAccessor.DoAction). Часть выпусков может не
		/// удалиться (прошлое/дедлайн у подтверждённых) — ошибки собираем и показываем.
		/// </summary>
		protected virtual void DeleteIssuesInSelectedWindows()
		{
			if (_campaign == null)
				return;

			System.Collections.Generic.IList<ITariffWindow> windows = _tariffGrid.GetSelectedTariffWindows();
			if (windows.Count == 0)
				return;

			Entity issueEntity = _tariffGrid.IssueEntity;
			if (issueEntity == null || issueEntity.Id != (int)Entities.Issue)
			{
				UserMessage.ShowInformation("Массовое удаление поддерживается только для простых кампаний без модулей.");
				return;
			}

			// 4. Собираем выпуски текущей кампании по выбранным окнам через существующий LoadIssues.
			List<DataRow> issueRows = LoadCurrentCampaignIssueRows(windows, issueEntity);
			if (issueRows.Count == 0)
			{
				UserMessage.ShowInformation("В выбранных окнах нет выпусков текущей кампании.");
				return;
			}

			// 3. Несколько разных роликов — пусть пользователь отметит, какие удалять (как в
			// веере). Выбор диалога и есть подтверждение; один ролик — обычный вопрос.
			List<int> rollerIds = issueRows.ConvertAll(GetRollerId);
			rollerIds = new List<int>(new HashSet<int>(rollerIds));
			if (rollerIds.Count > 1)
			{
				List<int> chosenIds = SelectRollers(rollerIds, "Какие ролики удалить в выбранных окнах?");
				if (chosenIds == null)
					return;
				issueRows.RemoveAll(row => !chosenIds.Contains(GetRollerId(row)));
			}
			else if (UserMessage.ShowQuestion(
					string.Format("Удалить выпуски текущей кампании в выбранных окнах? ({0} шт.)", issueRows.Count)) != DialogResult.Yes)
				return;

			List<PresentationObject> issues = issueRows.ConvertAll(row => issueEntity.CreateObject(row));

			// 5-6. Удаление в цикле с накоплением ошибок (паттерн SmartGrid.DeleteSelectedObjects).
			List<PresentationObject> deletedObjects = new List<PresentationObject>();
			DataTable deleteErrors = SmartGrid.CreateDeleteErrorsTable();
			int errorRowNumber = 1;
			try
			{
				Cursor = Cursors.WaitCursor;
				foreach (PresentationObject issue in issues)
				{
					string objectName = string.IsNullOrEmpty(issue.Name) ? "<без названия>" : issue.Name;
					try
					{
						if (issue.Delete(true))
							deletedObjects.Add(issue);
						else
							SmartGrid.AddDeleteError(deleteErrors, errorRowNumber++, objectName,
								string.Format("Не удалось удалить выпуск '{0}'.", objectName));
					}
					catch (Exception ex)
					{
						SmartGrid.AddDeleteError(deleteErrors, errorRowNumber++, objectName, ErrorManager.GetErrorMessage(ex));
					}
				}
			}
			finally
			{
				Cursor = Cursors.Default;
			}

			// 7. Если удалён хотя бы один выпуск — пересчёт и полный рефреш напрямую (мы на форме).
			// Событие/точечная перерисовка тут не годятся: массовое удаление по выделению не связано
			// с CurrentTariffWindow, и RefreshCurrentCell красил окно под курсором, а не удалённое.
			if (deletedObjects.Count > 0)
			{
				_campaign.RecalculateAction();
				RefreshGrid();
				ShowWindowIssues(_tariffGrid.CurrentTariffWindow);
				CampaignStatusChanged();
			}

			// 6. Показ ошибок либо сообщение об успехе.
			if (deleteErrors.Rows.Count > 0)
				SmartGrid.ShowDeleteErrors(deleteErrors);
			else
				UserMessage.ShowInformation(string.Format("Удалено выпусков: {0}.", deletedObjects.Count));
		}

		/// <summary>
		/// Выпуски текущей кампании в окнах (строки WindowIssuesRetrieve через LoadIssues) —
		/// общий источник массовых удаления и замены в простой кампании.
		/// </summary>
		private List<DataRow> LoadCurrentCampaignIssueRows(IEnumerable<ITariffWindow> windows, Entity issueEntity)
		{
			List<DataRow> rows = new List<DataRow>();
			foreach (ITariffWindow window in windows)
			{
				TariffWindowWithRollerIssues rollerWindow = window as TariffWindowWithRollerIssues;
				if (rollerWindow == null)
					continue;

				DataTable dtIssues = rollerWindow.LoadIssues(true, issueEntity);
				rows.AddRange(dtIssues.Select(string.Format("campaignId = {0}", _campaign.CampaignId)));
			}
			return rows;
		}

		private static int GetRollerId(DataRow row)
		{
			return ParseHelper.GetInt32FromObject(row[Roller.ParamNames.RollerId], 0);
		}

		/// <summary>
		/// Массовая замена ролика в выделенных окнах (Ctrl+R / кнопка "Заменить ролики") на
		/// ролик, выбранный в списке "Ролики" — простая кампания; веер — override в EditIssuesForm.
		/// Как в веере: только при включённых номерах роликов, при нескольких старых роликах —
		/// чек-лист вместо вопроса. Замена — та же RollerSubstitute, но по одному выпуску
		/// (@issueID + @originalWindowID, как замена в одном выпуске). С этапа 5 (Deploy/34) процедура
		/// сама строит ключ из окна выхода выпуска и его дня, @originalWindowID — только признак
		/// режима «один выпуск». Пересчёт — один раз в конце.
		/// </summary>
		protected virtual void ReplaceRollerInSelectedWindows()
		{
			if (_campaign == null || !IsSimplelCampaign)
				return;

			// Кнопка гасится по тому же условию — здесь то же для Ctrl+R.
			if (!btnShowRollerNumbers.Checked)
			{
				UserMessage.ShowExclamation(
					"Замена роликов доступна только при включённом показе номеров роликов " +
					"(кнопка \"Номера роликов\") — так видно, что вы меняете.");
				return;
			}

			Roller newRoller = ((IRollerGrid)_tariffGrid).Roller;
			if (newRoller == null)
			{
				UserMessage.ShowExclamation(MessageAccessor.GetMessage("RollerNotSelected"));
				return;
			}

			IList<ITariffWindow> windows = _tariffGrid.GetSelectedTariffWindows();
			if (windows.Count == 0)
				return;

			Entity issueEntity = _tariffGrid.IssueEntity;
			if (issueEntity == null || issueEntity.Id != (int)Entities.Issue)
			{
				UserMessage.ShowInformation("Массовая замена поддерживается только для простых кампаний без модулей.");
				return;
			}

			// Тот же самый ролик уже стоит — заменять нечего.
			List<DataRow> issueRows = LoadCurrentCampaignIssueRows(windows, issueEntity);
			issueRows.RemoveAll(row => GetRollerId(row) == newRoller.RollerId);
			if (issueRows.Count == 0)
			{
				UserMessage.ShowInformation("В выделенных окнах нечего заменять.");
				return;
			}

			List<int> oldRollerIds = new List<int>(new HashSet<int>(issueRows.ConvertAll(GetRollerId)));
			if (oldRollerIds.Count > 1)
			{
				List<int> chosenIds = SelectRollers(oldRollerIds,
					string.Format("Какие ролики заменить на «{0}» ({1})?", newRoller.Name, newRoller.DurationString));
				if (chosenIds == null)
					return;
				issueRows.RemoveAll(row => !chosenIds.Contains(GetRollerId(row)));
				oldRollerIds = chosenIds;
			}
			else if (UserMessage.ShowQuestion(string.Format(
					"Заменить ролики на «{0}» ({1}) в выделенных окнах? ({2} шт.)",
					newRoller.Name, newRoller.DurationString, issueRows.Count)) != DialogResult.Yes)
				return;

			Dictionary<int, Roller> oldRollers = new Dictionary<int, Roller>();
			foreach (int rollerId in oldRollerIds)
				oldRollers[rollerId] = new Roller(rollerId);

			DataTable unsubstituted = null;
			DataTable issueErrors = SmartGrid.CreateDeleteErrorsTable();
			int errorRowNumber = 1;
			int processedCount = 0;
			try
			{
				Cursor = Cursors.WaitCursor;
				foreach (DataRow row in issueRows)
				{
					Roller oldRoller = oldRollers[GetRollerId(row)];
					try
					{
						DataTable unsub = CampaignRoller.ApplyRollerSubstitutionForIssue(_campaign, oldRoller, newRoller,
							(int)row[Issue.ParamNames.IssueId], (int)row[TariffWindow.ParamNames.OriginalWindowId]);
						processedCount++;
						if (unsub != null && unsub.Rows.Count > 0)
						{
							if (unsubstituted == null)
								unsubstituted = unsub.Clone();
							foreach (DataRow unsubRow in unsub.Rows)
								unsubstituted.ImportRow(unsubRow);
						}
					}
					catch (Exception ex)
					{
						SmartGrid.AddDeleteError(issueErrors, errorRowNumber++,
							string.Format("{0} — {1}", ((DateTime)row[Issue.ParamNames.IssueDate]).ToString("dd.MM.yyyy HH:mm"), oldRoller.Name),
							ErrorManager.GetErrorMessage(ex));
					}
				}
			}
			finally
			{
				Cursor = Cursors.Default;
			}

			if (processedCount > 0)
			{
				// Ролик той же длины цену не меняет — пересчёт акции не нужен (как в CampaignRoller.Substitute).
				bool priceMayChange = false;
				foreach (Roller oldRoller in oldRollers.Values)
					priceMayChange |= oldRoller.Duration != newRoller.Duration;
				if (priceMayChange)
					_campaign.RecalculateAction();
				RefreshGrid();
				ShowWindowIssues(_tariffGrid.CurrentTariffWindow);
				CampaignStatusChanged();
			}

			// Незаменённые по бизнес-правилам (дедлайн/прошлое/...) — журнал одиночной замены.
			CampaignRoller.ShowUnsubstitutedRollers(unsubstituted);

			if (issueErrors.Rows.Count > 0)
				SmartGrid.ShowDeleteErrors(issueErrors, "Ошибки массовой замены роликов");
			else if (unsubstituted == null || unsubstituted.Rows.Count == 0)
				UserMessage.ShowInformation(string.Format("Заменено роликов: {0}.", processedCount));
		}

		/// <summary>
		/// «Изменить позиционирование» выделенных окон (Ctrl+P / кнопка) — простая линейная кампания; веер — override в
		/// EditIssuesForm. Выпуски кампании в окнах — как у Del и Ctrl+R, без тех, у кого позиция уже такая; несколько
		/// роликов — чек-лист вместо вопроса. Запись — IssueIUD UpdateItem на выпуск (Issue.WritePosition, та же, что у
		/// «Изменить позиционирование» в вебе), каждый выпуск — своя транзакция, отказы копятся. Наценки за позицию меняют
		/// цену выпуска — акция пересчитывается один раз в конце. Права — как у пункта «Изменить позиционирование» в дереве.
		/// </summary>
		/// <param name="command">Подпись выбранного пункта списка — для вопросов.</param>
		protected virtual void ChangePositionInSelectedWindows(RollerPositions position, string command)
		{
			if (!IsLinearCampaign)
				return;

			IList<ITariffWindow> windows = _tariffGrid.GetSelectedTariffWindows();
			if (windows.Count == 0)
				return;

			Entity issueEntity = _tariffGrid.IssueEntity;
			if (issueEntity == null || issueEntity.Id != (int)Entities.Issue)
			{
				UserMessage.ShowInformation("Массовое изменение позиционирования поддерживается только для простых кампаний без модулей.");
				return;
			}

			if (!_campaign.CanChangePositions)
			{
				UserMessage.ShowExclamation(Properties.Resources.OperationNotAllowed);
				return;
			}

			List<DataRow> issueRows = LoadCurrentCampaignIssueRows(windows, issueEntity);
			issueRows.RemoveAll(row => Issue.HasPosition(ParseHelper.GetInt32FromObject(row[Issue.ParamNames.PositionId], 0), position));
			if (issueRows.Count == 0)
			{
				UserMessage.ShowInformation("В выделенных окнах нечего менять.");
				return;
			}

			List<int> rollerIds = new List<int>(new HashSet<int>(issueRows.ConvertAll(GetRollerId)));
			if (rollerIds.Count > 1)
			{
				List<int> chosenIds = SelectRollers(rollerIds,
					string.Format("Каким роликам изменить позиционирование в выделенных окнах («{0}»)?", command));
				if (chosenIds == null)
					return;
				issueRows.RemoveAll(row => !chosenIds.Contains(GetRollerId(row)));
			}
			else if (UserMessage.ShowQuestion(string.Format(
					"Изменить позиционирование в выделенных окнах («{0}»)? ({1} шт.)", command, issueRows.Count)) != DialogResult.Yes)
				return;

			int actionId = _campaign.Action.ActionId;
			decimal oldPrice = _campaign.Action.TotalPrice;
			int changedCount = 0;
			DataTable issueErrors = SmartGrid.CreateDeleteErrorsTable();
			int errorRowNumber = 1;
			try
			{
				Cursor = Cursors.WaitCursor;
				foreach (DataRow row in issueRows)
				{
					string issueName = string.Format("{0:dd.MM.yyyy HH:mm} — {1}",
						row[Issue.ParamNames.IssueDate], row[Constants.Parameters.Name]);
					try
					{
						string refusal = Issue.WritePosition(actionId, Convert.ToInt32(row[Issue.ParamNames.IssueId]), position);
						if (refusal == null)
							changedCount++;
						else
							SmartGrid.AddDeleteError(issueErrors, errorRowNumber++, issueName, refusal);
					}
					catch (Exception ex)
					{
						SmartGrid.AddDeleteError(issueErrors, errorRowNumber++, issueName, ErrorManager.GetErrorMessage(ex));
					}
				}
			}
			finally
			{
				Cursor = Cursors.Default;
			}

			if (changedCount > 0)
			{
				_campaign.RecalculateAction();
				RefreshGrid();
				ShowWindowIssues(_tariffGrid.CurrentTariffWindow);
				CampaignStatusChanged();
			}

			ShowPositionResult(changedCount, oldPrice, _campaign.Action.TotalPrice, issueErrors);
		}

		/// <summary>
		/// Итог «Изменить позиционирование»: сколько выпусков изменено и что с ценой акции (то же сообщение, что после
		/// одиночной смены позиции, — «Цена рекламной акции изменилась с … на …»), затем таблица отказов, если они были.
		/// </summary>
		protected static void ShowPositionResult(int changedCount, decimal oldPrice, decimal newPrice, DataTable issueErrors)
		{
			if (changedCount > 0)
				UserMessage.ShowInformation(string.Format("Изменено выпусков: {0}.", changedCount)
					+ Environment.NewLine + CampaignPart.PriceChangeText(oldPrice, newPrice));
			if (issueErrors.Rows.Count > 0)
				SmartGrid.ShowDeleteErrors(issueErrors, "Ошибки изменения позиционирования");
		}

		/// <summary>
		/// Чек-лист роликов, найденных в выделенных окнах (массовые замена и удаление): SelectionForm по сущности
		/// Roller. Строки грузятся тем же журнальным Load сущности, что и Firm.GetRollers,
		/// но по конкретному @rollerID — так в таблице ровно те колонки, которые описаны
		/// атрибутами сущности, а фильтры журнала (неактивные, клоны общих роликов) не
		/// выкидывают ролики, реально стоящие в выпусках. Возвращает ID отмеченных или
		/// null, если пользователь отменил.
		/// </summary>
		protected List<int> SelectRollers(IList<int> rollerIds, string caption)
		{
			Entity rollerEntity = EntityManager.GetEntity((int)Entities.Roller);
			DataTable table = new DataTable();
			// Клон: AttributeSelector меняет общую кэшированную сущность, если ставить его на оригинал.
			Entity nameOnlyEntity = (Entity)rollerEntity.Clone();
			nameOnlyEntity.AttributeSelector = (int)Roller.AttributeSelectors.NameOnly;
			foreach (int rollerId in rollerIds)
			{
				Dictionary<string, object> parameters = new Dictionary<string, object>();
				DataAccessor.PrepareParameters(parameters, rollerEntity, InterfaceObjects.SimpleJournal, Constants.Actions.Load);
				parameters[Roller.ParamNames.RollerId] = rollerId;
				table.Merge(((DataSet)DataAccessor.DoAction(parameters)).Tables[Constants.TableNames.Data]);
			}

			// В ячейках сетки сейчас стоят номера из списка "Ролики" (замена без них
			// запрещена) — в чек-листе показываем именно их, а не собственную нумерацию 1..N,
			// и строим строки в том же порядке, что и список роликов.
			const string numberColumn = "rollerNumber";
			Dictionary<int, int> rollerNumbers = BuildRollerNumbersMap();
			table.Columns.Add(numberColumn, typeof(int));
			foreach (DataRow row in table.Rows)
			{
				if (rollerNumbers.TryGetValue(GetRollerId(row), out int number))
					row[numberColumn] = number;
			}
			DataView view = table.DefaultView;
			view.Sort = numberColumn;

			SelectionForm form = new SelectionForm(nameOnlyEntity, view, caption, true,
				f =>
				{
					if (f.AddedItems.Count > 0)
						return true;
					UserMessage.ShowExclamation("Отметьте хотя бы один ролик.");
					return false;
				},
				numberColumn);

			if (form.ShowDialog(this) != DialogResult.OK)
				return null;

			List<int> result = new List<int>();
			foreach (PresentationObject po in form.AddedItems)
				result.Add(Convert.ToInt32(po.IDs[0]));
			return result;
		}

		private void tbbTemplateUndo_Click(object sender, EventArgs e)
		{
			try
			{
				if (_lastTemplateAddedIssues == null || _lastTemplateAddedIssues.Count == 0)
					return;
				if (UserMessage.ShowQuestion(string.Format(
						"Отменить последнее добавление выпусков по шаблону? ({0} шт.)", _lastTemplateAddedIssues.Count)) != DialogResult.Yes)
					return;
				UndoLastTemplateAdd();
			}
			catch (Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
		}

		/// <summary>
		/// Отмена последнего добавления выпусков по шаблону. Список удаляемых объектов уже
		/// накоплен в момент добавления (FrmGenerator.AddedObjects) — здесь только удаление по
		/// одному с накоплением ошибок, тот же паттерн, что и DeleteIssuesInSelectedWindows.
		/// </summary>
		private void UndoLastTemplateAdd()
		{
			List<PresentationObject> issues = _lastTemplateAddedIssues;
			_lastTemplateAddedIssues = null;
			tbbTemplateUndo.Enabled = false;

			List<PresentationObject> deletedObjects = new List<PresentationObject>();
			DataTable deleteErrors = SmartGrid.CreateDeleteErrorsTable();
			int errorRowNumber = 1;
			try
			{
				Cursor = Cursors.WaitCursor;
				foreach (PresentationObject issue in issues)
				{
					string objectName = string.IsNullOrEmpty(issue.Name) ? "<без названия>" : issue.Name;
					try
					{
						if (issue.Delete(true))
							deletedObjects.Add(issue);
						else
							SmartGrid.AddDeleteError(deleteErrors, errorRowNumber++, objectName,
								string.Format("Не удалось удалить выпуск '{0}'.", objectName));
					}
					catch (Exception ex)
					{
						SmartGrid.AddDeleteError(deleteErrors, errorRowNumber++, objectName, ErrorManager.GetErrorMessage(ex));
					}
				}
			}
			finally
			{
				Cursor = Cursors.Default;
			}

			if (deletedObjects.Count > 0)
				OnTemplateUndoCompleted(deletedObjects);

			if (deleteErrors.Rows.Count > 0)
				SmartGrid.ShowDeleteErrors(deleteErrors);
			else
				UserMessage.ShowInformation(string.Format("Отменено выпусков: {0}.", deletedObjects.Count));
		}

		/// <summary>
		/// Пересчёт/рефреш после успешной отмены. Переопределяется в EditIssuesForm: веер
		/// держит отдельную in-memory таблицу AddedIssues и чистит её через событие
		/// ObjectsDeleted, а не напрямую (см. ProcessCurrentCampaignIssuesDelete).
		/// </summary>
		protected virtual void OnTemplateUndoCompleted(List<PresentationObject> deletedObjects)
		{
			_campaign.RecalculateAction();
			RefreshGrid();
			ShowWindowIssues(_tariffGrid.CurrentTariffWindow);
			CampaignStatusChanged();
		}

		/// <summary>
		/// Груз переноса: откуда (окно-источник) и что именно (список выпусков текущей
		/// кампании). Единый тип для обоих источников drag — списка внизу формы (1 выпуск)
		/// и ячейки основной сетки (все выпуски этой кампании в окне).
		/// </summary>
		private class IssueDragPayload
		{
			public readonly TariffWindowWithRollerIssues SourceWindow;
			public readonly List<RollerIssue> Issues;

			public IssueDragPayload(TariffWindowWithRollerIssues sourceWindow, List<RollerIssue> issues)
			{
				SourceWindow = sourceWindow;
				Issues = issues;
			}
		}

		private void EnableIssueDragDrop()
		{
			DataGridView sourceGrid = grdCurrentCampaignIssues.InternalGrid;
			sourceGrid.MouseDown += GrdIssues_MouseDown;
			sourceGrid.MouseMove += GrdIssues_MouseMove;

			DataGridView targetGrid = _tariffGrid.InternalGrid;
			targetGrid.AllowDrop = true;
			targetGrid.MouseDown += TariffGrid_MouseDown;
			targetGrid.MouseMove += TariffGrid_MouseMove;
			targetGrid.DragEnter += TariffGrid_DragEnter;
			targetGrid.DragOver += TariffGrid_DragOver;
			targetGrid.DragDrop += TariffGrid_DragDrop;
		}

		private void GrdIssues_MouseDown(object sender, MouseEventArgs e)
		{
			if (e.Button != MouseButtons.Left) return;
			_draggingIssue = null;
			DataGridView grid = (DataGridView)sender;
			DataGridView.HitTestInfo hit = grid.HitTest(e.X, e.Y);
			if (hit.RowIndex < 0) return;
			DataRowView drv = grid.Rows[hit.RowIndex].DataBoundItem as DataRowView;
			if (drv == null) return;
			_draggingIssue = new RollerIssue(drv.Row);
			_dragStartPoint = e.Location;
		}

		private void GrdIssues_MouseMove(object sender, MouseEventArgs e)
		{
			if (e.Button != MouseButtons.Left || _draggingIssue == null || !DragThresholdExceeded(e)) return;

			RollerIssue issue = _draggingIssue;
			_draggingIssue = null;
			TariffWindowWithRollerIssues sourceWindow = _tariffGrid.CurrentTariffWindow as TariffWindowWithRollerIssues;
			if (sourceWindow == null) return;

			IssueDragPayload payload = new IssueDragPayload(sourceWindow, new List<RollerIssue> { issue });
			grdCurrentCampaignIssues.InternalGrid.DoDragDrop(payload, DragDropEffects.Move);
		}

		/// <summary>
		/// Старт переноса прямо из ячейки основной сетки ("синие" ячейки — есть выпуски
		/// текущей кампании). Активно только в режиме просмотра: в режиме редактирования клик
		/// по ячейке добавляет выпуск, а в просмотре мышь на обычных ячейках нужна для
		/// прямоугольного выделения (массовое удаление по Del) — трогаем жест только когда
		/// стартовая ячейка "синяя", иначе выделение работает как раньше.
		/// </summary>
		private void TariffGrid_MouseDown(object sender, MouseEventArgs e)
		{
			_dragCandidateWindow = null;
			if (e.Button != MouseButtons.Left || _tariffGrid.EditMode != EditMode.View) return;

			DataGridView grid = (DataGridView)sender;
			DataGridView.HitTestInfo hit = grid.HitTest(e.X, e.Y);
			if (!_tariffGrid.CellHasCurrentCampaignIssues(hit.RowIndex, hit.ColumnIndex)) return;

			_dragCandidateWindow = _tariffGrid.GetTariffWindowAt(hit.RowIndex, hit.ColumnIndex) as TariffWindowWithRollerIssues;
			_dragStartPoint = e.Location;
		}

		private void TariffGrid_MouseMove(object sender, MouseEventArgs e)
		{
			if (e.Button != MouseButtons.Left || _dragCandidateWindow == null || !DragThresholdExceeded(e)) return;

			TariffWindowWithRollerIssues sourceWindow = _dragCandidateWindow;
			_dragCandidateWindow = null;

			List<RollerIssue> issues = LoadCurrentCampaignIssuesInWindow(sourceWindow);
			if (issues.Count == 0) return;

			IssueDragPayload payload = new IssueDragPayload(sourceWindow, issues);
			((DataGridView)sender).DoDragDrop(payload, DragDropEffects.Move);
		}

		protected bool DragThresholdExceeded(MouseEventArgs e)
		{
			Size dragSize = SystemInformation.DragSize;
			return Math.Abs(e.X - _dragStartPoint.X) > dragSize.Width ||
			       Math.Abs(e.Y - _dragStartPoint.Y) > dragSize.Height;
		}

		private List<RollerIssue> LoadCurrentCampaignIssuesInWindow(TariffWindowWithRollerIssues window)
		{
			List<RollerIssue> issues = new List<RollerIssue>();
			DataTable dtIssues = window.LoadIssues(true, RollerIssue.GetEntity());
			foreach (DataRow row in dtIssues.Select(string.Format("campaignId = {0}", _campaign.CampaignId)))
				issues.Add(new RollerIssue(row));
			return issues;
		}

		private void TariffGrid_DragEnter(object sender, DragEventArgs e)
		{
			e.Effect = e.Data.GetDataPresent(typeof(IssueDragPayload))
				? DragDropEffects.Move
				: DragDropEffects.None;
		}

		private void TariffGrid_DragOver(object sender, DragEventArgs e)
		{
			e.Effect = DragDropEffects.None;
			IssueDragPayload payload = e.Data.GetData(typeof(IssueDragPayload)) as IssueDragPayload;
			if (payload == null) return;

			DataGridView grid = (DataGridView)sender;
			Point pt = grid.PointToClient(new Point(e.X, e.Y));
			DataGridView.HitTestInfo hit = grid.HitTest(pt.X, pt.Y);
			TariffWindowWithRollerIssues target = _tariffGrid.GetTariffWindowAt(hit.RowIndex, hit.ColumnIndex) as TariffWindowWithRollerIssues;
			if (target != null && target.WindowId != payload.SourceWindow.WindowId)
				e.Effect = DragDropEffects.Move;
		}

		private void TariffGrid_DragDrop(object sender, DragEventArgs e)
		{
			IssueDragPayload payload = e.Data.GetData(typeof(IssueDragPayload)) as IssueDragPayload;
			if (payload == null) return;

			DataGridView grid = (DataGridView)sender;
			Point pt = grid.PointToClient(new Point(e.X, e.Y));
			DataGridView.HitTestInfo hit = grid.HitTest(pt.X, pt.Y);
			TariffWindowWithRollerIssues targetWindow =
				_tariffGrid.GetTariffWindowAt(hit.RowIndex, hit.ColumnIndex) as TariffWindowWithRollerIssues;
			if (targetWindow == null || targetWindow.WindowId == payload.SourceWindow.WindowId) return;

			string targetDateStr = targetWindow.WindowDate.ToString("dd.MM.yyyy HH:mm");
			string question = payload.Issues.Count == 1
				? string.Format("Перенести выпуск в окно '{0}'?", targetDateStr)
				: string.Format("Перенести выпуски ({0} шт.) в окно '{1}'?", payload.Issues.Count, targetDateStr);
			if (UserMessage.ShowQuestion(question) != DialogResult.Yes)
				return;

			try
			{
				Cursor = Cursors.WaitCursor;
				MoveIssuesToWindow(payload.Issues, targetWindow);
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

		private void MoveIssuesToWindow(List<RollerIssue> sourceIssues, TariffWindowWithRollerIssues targetWindow)
		{
			int? grantorId = Grantor == null ? (int?)null : Grantor.Id;
			DataAccessor.BeginTransaction();
			try
			{
				foreach (RollerIssue sourceIssue in sourceIssues)
				{
					if (!sourceIssue.Delete(true))
						throw new InvalidOperationException("Не удалось удалить выпуск из исходного окна.");
					_campaign.AddIssue(sourceIssue.Roller, targetWindow, sourceIssue.Position, grantorId);
				}
				_campaign.RecalculateAction(false);
				DataAccessor.CommitTransaction();
			}
			catch
			{
				DataAccessor.RollbackTransaction();
				throw;
			}

			RefreshGrid();
			ShowWindowIssues(_tariffGrid.CurrentTariffWindow);
			CampaignStatusChanged();
		}

		private void tbbPlay_Click(object sender, EventArgs e)
		{
			mediaControl.Play(grdRollers.SelectedObject);
		}

		private void tsbStop_Click(object sender, EventArgs e)
		{
			mediaControl.Stop();
		}

		private void tbbJump_Click(object sender, EventArgs e)
		{
			try
			{
				if(!_tariffGrid.SelectDate2Jump()) return;
                
				UseWaitCursor = true;
                Application.DoEvents();
                Jump2CurrentDate();
				
			}
			catch(Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
			finally
			{
				UseWaitCursor = false;
            }
		}

		private void Jump2CurrentDate()
		{
            IRollerGrid rollerGrid = _tariffGrid as IRollerGrid;
            if (rollerGrid != null && rollerGrid.Module == null && (IsPackModuleCampaign || IsModuleCampaign))
            {
                InitModulesList();
                InitRollersList();
                return;
            }

            _tariffGrid.RefreshGrid();
            //if (IsPackModuleCampaign || IsModuleCampaign) InitRollersList();
        }

        private void tbbTemplate_Click(object sender, EventArgs e)
		{
			try
			{
				if(tbbTemplate.Checked)
				{
					FrmTemplate form = new FrmTemplate(_template);
					if(form.ShowDialog(this) != DialogResult.OK)
						tbbTemplate.Checked = false;
					else
						_template = form.Template;
				}
				SetEditMode();
			}
			catch(Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
			finally
			{
				Cursor = Cursors.Default;
			}
		}

		private void tbbTemplate2_Click(object sender, EventArgs e)
		{
			try
			{
				tbbTemplate.Checked = false;
				SetEditMode();
				Roller roller = ((IRollerGrid)_tariffGrid).Roller;
				if(roller == null)
				{
                    UserMessage.ShowExclamation(MessageAccessor.GetMessage("RollerNotSelected"));
                    return;
				}

                FrmTemplate2 formTemplate = new FrmTemplate2(roller.Name, _template);

				if (formTemplate.ShowDialog(this) == DialogResult.OK)
				{
					_template = formTemplate.Template;

					if (IsRangeCampaign)
					{
						// Range TimePeriod: delegate-based FrmGenerator with per-week slot cache
						TariffWithRangeGrid rangeGrid = (TariffWithRangeGrid)_tariffGrid;
						var slotsCache = new Dictionary<DateTime, List<TariffWindowWithRange>>();

						FrmGenerator form = new FrmGenerator(
							_template,
							date => rangeGrid.AddIssuesRangeTimePeriod(
								date,
								_template.StartTime,
								_template.FinishTime,
								_template.Quantity,
								_template.QuantityPrime,
								_template.QuantityNonPrime,
								_template.IgnoreWindowsWithTheSameFirmIssue,
								slotsCache),
							rangeGrid.Action);

						form.ShowDialog(this);
						_lastTemplateAddedIssues = form.AddedObjects.Count > 0 ? form.AddedObjects : null;
						tbbTemplateUndo.Enabled = _lastTemplateAddedIssues != null;
						Application.DoEvents();
						Cursor = Cursors.WaitCursor;

						if (_template.IsDateCovered(_tariffGrid.StartDate, _tariffGrid.FinishDate))
							RefreshGrid();
						UpdateSetActionPriceEnabled();
						// CampaignStatusChanged() not called — consistent with Path 1 range
					}
					else
					{
						FrmGenerator form = new FrmGenerator(_template, roller, RollerIssuesGrid.RollerPosition,
						_campaign, null, ((IRollerGrid)_tariffGrid).Module, Grantor == null ? null : (int?)Grantor.Id);

						form.ShowDialog(this);
						_lastTemplateAddedIssues = form.AddedObjects.Count > 0 ? form.AddedObjects : null;
						tbbTemplateUndo.Enabled = _lastTemplateAddedIssues != null;
						Application.DoEvents();
						Cursor = Cursors.WaitCursor;

						if (_template.IsDateCovered(_tariffGrid.StartDate, _tariffGrid.FinishDate))
							RefreshGrid();

						CampaignStatusChanged();
					}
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

		private void tbbTemplate3_Click(object sender, EventArgs e)
		{
			try
			{
				tbbTemplate.Checked = false;
				SetEditMode();
				List<int> massmediaIds = GetTemplateMassmediaIds();
				RollerPositions position = ((IRollerGrid)_tariffGrid).RollerPosition;
				// Веерная кампания: _campaign == null (см. GetTemplateMassmediaIds) — акция берётся
				// из TariffWithRangeGrid, а не из кампании.
				ActionOnMassmedia action = IsRangeCampaign ? ((TariffWithRangeGrid)_tariffGrid).Action : _campaign.Action;
				FrmTemplate3 formTemplate = new FrmTemplate3(Firm, _template, massmediaIds, position, _campaign, action);

				if (formTemplate.ShowDialog(this) == DialogResult.OK)
				{
					_template = formTemplate.Template;

					var rollerQuantities = new List<(Roller Roller, int Quantity)>();
					foreach (var r in formTemplate.SelectedRollers)
						rollerQuantities.Add((new Roller(r.RollerId), r.Quantity));

					if (IsRangeCampaign)
					{
						TariffWithRangeGrid rangeGrid = (TariffWithRangeGrid)_tariffGrid;
						var slotsCache = new Dictionary<DateTime, List<TariffWindowWithRange>>();
						var rollerQueue = new RollerAllocationQueue(rollerQuantities);

						FrmGenerator rangeForm = new FrmGenerator(
							_template,
							date => rangeGrid.AddIssuesRangeTimePeriodMultiRoller(
								date,
								_template.StartTime,
								_template.FinishTime,
								_template.Quantity,
								_template.QuantityPrime,
								_template.QuantityNonPrime,
								_template.IgnoreWindowsWithTheSameFirmIssue,
								slotsCache,
								rollerQueue.TakeForToday),
							rangeGrid.Action);

						rangeForm.ShowDialog(this);
						_lastTemplateAddedIssues = rangeForm.AddedObjects.Count > 0 ? rangeForm.AddedObjects : null;
						tbbTemplateUndo.Enabled = _lastTemplateAddedIssues != null;
						Application.DoEvents();
						Cursor = Cursors.WaitCursor;

						if (rollerQueue.Count > 0)
							UserMessage.ShowExclamation(
								$"Недостаточно окон за весь период шаблона — не удалось разместить {rollerQueue.Count} выход(ов) из выбранных роликов.");

						if (_template.IsDateCovered(_tariffGrid.StartDate, _tariffGrid.FinishDate))
							RefreshGrid();
						UpdateSetActionPriceEnabled();
						// CampaignStatusChanged() не вызывается — как и для остальных range-путей
						return;
					}

					FrmGenerator form = new FrmGenerator(_template, rollerQuantities, position,
						_campaign, RollerIssuesGrid.Pricelist, ((IRollerGrid)_tariffGrid).Module, Grantor == null ? null : (int?)Grantor.Id);

					form.ShowDialog(this);
					_lastTemplateAddedIssues = form.AddedObjects.Count > 0 ? form.AddedObjects : null;
					tbbTemplateUndo.Enabled = _lastTemplateAddedIssues != null;
					Application.DoEvents();
					Cursor = Cursors.WaitCursor;

					if (_template.IsDateCovered(_tariffGrid.StartDate, _tariffGrid.FinishDate))
						RefreshGrid();

					CampaignStatusChanged();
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

		// Для веерной кампании — СМИ выбранных кампаний акции (чек-лист на EditIssuesForm;
		// null — все линейные кампании), для линейной — одно СМИ кампании.
		// DISTINCT обязателен: на одной радиостанции может идти несколько кампаний акции
		// (разный тип оплаты/агентство, см. UIX_Campaign), а шаблону нужны именно станции.
		private List<int> GetTemplateMassmediaIds()
		{
			var massmediaIds = new List<int>();
			if (IsRangeCampaign)
			{
				TariffWithRangeGrid rangeGrid = (TariffWithRangeGrid)_tariffGrid;
				IList<int> selected = rangeGrid.SelectedCampaignIds;
				DataTable campaigns = rangeGrid.Action.Campaigns();
				foreach (DataRow row in campaigns.Rows)
				{
					if (selected != null
					    && !selected.Contains(Convert.ToInt32(row[Campaign.ParamNames.CampaignId])))
						continue;

					int massmediaId = Convert.ToInt32(row[Campaign.ParamNames.MassmediaId]);
					if (!massmediaIds.Contains(massmediaId))
						massmediaIds.Add(massmediaId);
				}
			}
			else
			{
				massmediaIds.Add(Convert.ToInt32(_campaign[Campaign.ParamNames.MassmediaId]));
			}
			return massmediaIds;
		}

		private void tbbExcel_Click(object sender, EventArgs e)
		{
			try
			{
				Application.DoEvents();
				Cursor = Cursors.WaitCursor;

				ExportManager.ExportExcel(_tariffGrid.InternalGrid, null);
			}
			catch(Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
			finally
			{
				Cursor = Cursors.Default;
			}
		}

		private void CampaignForm_FormClosing(object sender, FormClosingEventArgs e)
		{
			mediaControl.Stop();
		}

		

        private void GrdRollers_ObjectDeleted(PresentationObject presentationObject)
        {
            EnableEditButtons();	
        }

        protected void HideGridWithCurrentIssues()
		{
			splitContainer4.Panel2Collapsed = true;			
		}

		private void toolStripButtonGrantor_Click(object sender, EventArgs e)
		{
			/*
			if (Grantor == null)
				Grantor = Utils.AskConfirmation(this, toolStripButtonGrantor.ToolTipText, "??????? ????? ? ?????? ?????????????????? ????????????.");
			else
				Grantor = null;
			toolStripButtonGrantor.Checked = (Grantor != null);		
			*/
		}

		private SecurityManager.User Grantor
		{
			get { return ((IRollerGrid) _tariffGrid).Grantor; }
			set { ((IRollerGrid) _tariffGrid).Grantor = value; }
		}

		private void grdCurrentCampaignIssues_ObjectChanged(PresentationObject presentationObject)
		{
			try
			{
				_campaign.RecalculateAction();
				((IRollerGrid)_tariffGrid).RefreshCurrentCell(true, TariffGridRefreshMode.None);
                CampaignStatusChanged();
				ShowWindowIssues(_tariffGrid.CurrentTariffWindow);
            }
			catch (Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
		}

		private void tsbMuteRoller_Click(object sender, EventArgs e)
		{
			CreateMuteRoller();
        }

		private void CreateMuteRoller()
		{
			try
			{
				RollerMuteSelect frm = new RollerMuteSelect();
				if (frm.ShowDialog(this) == DialogResult.OK)
				{
					if (frm.TimeDuration > 0)
					{
						Cursor.Current = Cursors.WaitCursor;
						PresentationObject newRoller = MuteRoller.GetRoller(frm.TimeDuration, Firm.FirmId, null);
						ActionRoller roller = new ActionRoller(newRoller);

                        grdRollers.AddRow(roller);
						grdRollers.SelectedObject = roller;
						EnableEditButtons();

                    }
				}
			}
			finally { Cursor.Current = Cursors.Default; }
        }

        private void tbbAdvertType_DropDownItemClicked(object sender, ToolStripItemClickedEventArgs e)
        {
            try
            {
                Application.DoEvents();
                Cursor = Cursors.WaitCursor;

                
                IRollerGrid rollerGrid = (IRollerGrid)_tariffGrid;

				AdvertTypePresences presence = (AdvertTypePresences)Enum.Parse(typeof(AdvertTypePresences), e.ClickedItem.Tag.ToString());
				if (presence != AdvertTypePresences.Undefined)
				{
					TreeViewSelector tvSelector = new TreeViewSelector(RelationManager.GetScenario(RelationScenarios.AdvertTypes), "Предметы рекламы");
					if (tvSelector.ShowDialog(Parent) == DialogResult.OK)
					{
						Application.DoEvents();
						Cursor = Cursors.WaitCursor;
						rollerGrid.SetAdvertTypePresence(presence, tvSelector.SelectedObject);
						tbbAdvertType.Text = (presence == AdvertTypePresences.Exist ? "Есть " : "Нет ") + tvSelector.SelectedObject.Name;
					}
				}
				else
				{
					rollerGrid.SetAdvertTypePresence(presence, null);
                    tbbAdvertType.Text = e.ClickedItem.Text;
                }
            }
            finally
            {
               Cursor = Cursors.Default;
            }
        }

        private void toolStripButton1_Click(object sender, EventArgs e)
        {
            try
            {
                if (ActionForm.SetManagerDiscount(_campaign))
                {
					_campaign.Refresh();
                    _campaign.DisplayCampaignData(lstStat);
                }
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
            finally
            {
                UseWaitCursor = false;
            }
        }

        private void tbSetActionPrice_Click(object sender, EventArgs e)
        {
            try
            {
                if (ActionForm.SetActionPrice(CampaignAction, this))
                    RefreshAfterActionPriceChange();
            }
            catch (Exception ex)
            {
                ErrorManager.PublishError(ex);
            }
            finally
            {
                UseWaitCursor = false;
            }
        }

        /// <summary>Обновление после смены цены акции. Переопределяется в EditIssuesForm - там нет своей кампании.</summary>
        protected virtual void RefreshAfterActionPriceChange()
        {
            _campaign.Refresh();
            _campaign.DisplayCampaignData(lstStat);
        }

        private void MarkPrimeWindows(object sender, EventArgs e)
        {
			if(_tariffGrid is RollerIssuesGrid3 grid)
			{
				grid.ShowPrimeWindows = tbMarkPrimeWindows.Checked;
                grid.RefreshWindowsColors();
            }
			else if(_tariffGrid is TariffWithRangeGrid grid2)
			{
                grid2.ShowPrimeWindows = tbMarkPrimeWindows.Checked;
                grid2.RefreshWindowsColors();
            }
        }

        private void MarkMarkedWindows(object sender, EventArgs e)
        {
            if (_tariffGrid is RollerIssuesGrid3 grid)
            {
                grid.ShowMarkedWindows = btnShowMarked.Checked;
				grid.RefreshWindowsColors();
            }
        }

        private void MarkRollerNumbers(object sender, EventArgs e)
        {
            Dictionary<int, int> map = btnShowRollerNumbers.Checked ? BuildRollerNumbersMap() : null;

            if (_tariffGrid is RollerIssuesGrid3 grid)
            {
                grid.ShowRollerNumbers = btnShowRollerNumbers.Checked;
                grid.RollerNumbers = map;
                grid.RefreshCellTexts();
            }
            else if (_tariffGrid is TariffWithRangeGrid rangeGrid)
            {
                rangeGrid.ShowRollerNumbers = btnShowRollerNumbers.Checked;
                rangeGrid.RollerNumbers = map;
                rangeGrid.RefreshCellTexts();
            }
        }

        // rollerID -> номер ролика, ровно тот, что показывает колонка "№" grdRollers
        // (SmartGrid.ShowRowNumbers) в её текущем порядке строк на этот момент.
        protected Dictionary<int, int> BuildRollerNumbersMap()
        {
            Dictionary<int, int> map = new Dictionary<int, int>();
            DataView view = grdRollers.DataSource;
            if (view == null) return map;

            for (int i = 0; i < view.Count; i++)
            {
                int rollerId = ParseHelper.GetInt32FromObject(view[i][Roller.ParamNames.RollerId], 0);
                if (rollerId != 0)
                    map[rollerId] = i + 1;
            }
            return map;
        }

        private void MarkDisabledWindows(object sender, EventArgs e)
        {
            if (_tariffGrid is TariffWindowGrid grid)
            {
                grid.ShowDisabledWindows = btnShowDisabled.Checked;
                RefreshGrid();
                //grid.RefreshWindowsColors();
            }
        }
    }
}

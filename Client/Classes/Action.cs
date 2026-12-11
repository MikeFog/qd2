using FogSoft.WinForm;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.DataAccess;
using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;

namespace Merlin.Classes
{
    // UI-часть — в Action.WinForms.cs: DoAction, PrintMediaPlan (делегирует в
    // MediaPlan.Show, отдельная отложенная область — §6), GetBill/CreateBill,
    // ChangeFirm/ChangeCreator, вся генерация документов (PrintContracts и
    // семейство — отдельная область, этап 4), SetAdvertTypeOrSubstituteRoller.
    // Конвенция — docs/tasks/web-migration-dialogs.md.
    public abstract partial class Action : ObjectContainer
    {
        public enum ActionMediaPlanType
        {
            Month,
            Simple,
            Massmedias,
            Period
        }

        #region Constants -------------------------------------

        // PrintAgencyDocument (delegate) переехал в Action.WinForms.cs.

        public struct ActionNames
        {
            public const string PrintBill = "PrintBill";
            public const string PrintBillByMounth = "PrintBillByMounth";
            public const string ExportBill = "ExportBill";
            public const string PrintBillMedia = "PrintBillMedia";
            public const string PrintContractMedia = "PrintContractMedia";
            public const string PrintContract = "PrintContract";
            public const string PrintSponsorContract = "PrintSponsorContract";
            public const string PrintMediaPlan = "PrintMediaPlan";
            public const string PrintMediaPlanMonth = "PrintMediaPlanMonth";
            public const string PrintMediaPlanByPeriod = "PrintMediaPlanByPeriod";
            public const string PrintSelectivelyMediaPlan = "PrintSelectivelyMediaPlan";
            public const string PrintSelectivelyMediaPlanMonth = "PrintSelectivelyMediaPlanMonth";
            public const string PrintSelectivelyMediaPlanByPeriod = "PrintSelectivelyMediaPlanPeriod";
            public const string ExportContract = "ExportContract";

            public const string PrintAgreement = "PrintAgreement";
            public const string ExportAgreement = "ExportAgreement";

            public const string ChangeFirm = "ChangeFirm";
            public const string ChangeCreator = "ChangeCreator";
            public const string ChangePaymentTypeMass = "ChangePaymentTypeMass";
            public const string ChangeAgencyMass = "ChangeAgencyMass";
            public const string PrintOnAirInquireMass = "PrintOnAirInquireMass";
            public const string ChangeOwner = "ChangeOwner";
            public const string ImportCampaign = "ImportCampaignMediaPlus";

            public const string MarkAsNotReady = "MarkAsNotReady";
            public const string MarkAsReady = "MarkAsReady";

            public const string Activate = "Activate";
            public const string ActivateTest = "ActivateTest";
            public const string Deactivate = "Deactivate";
            public const string Merge = "Merge";
            public const string Recalculate = "Recalculate";
            public const string ActionRollers = "ActionRollers";
            public const string Clone = "Clone";
            public const string SplitAction = "SplitAction";
            public const string SplitCampaigns = "SplitCampaigns";
            public const string Restore = "Restore";
            public const string SetAdvertType = "SetAdvertType";
            public const string PrintBillContract = "Bill-Contract";
        }

        public struct ParamNames
        {
            public const string ActionId = "actionID";
            public const string ManagerID = "managerID";
            public const string FirmId = "firmID";
            public const string FirmName = "firmName";
            public const string TariffPrice = "TariffPrice";
            public const string Discount = "Discount";
            public const string Ratio = "FinalRatio";
            public const string TotalPrice = "TotalPrice";
            public const string NewCreatorId = "NewCreatorID";
            public const string FinishDate = "finishDate";
            public const string StartDate = "startDate";
            public const string IsConfirmed = "isConfirmed";
            public const string StatusID = "orderStatusID";
            public const string StatusName = "orderStatusName";
            public const string DeleteDate = "deleteDate";
        }

        #endregion

        protected Firm _firm;
        private string _name;

        #region Constructors ----------------------------------

        protected Action(Entity entity)
            : base(entity)
        {
            parameters[ParamNames.ActionId] = "-1";
            parameters[SecurityManager.ParamNames.UserId] = SecurityManager.LoggedUser.Id.ToString();
            isNew = false;
        }

        protected Action(Entity entity, int actionId)
            : base(entity)
        {
            parameters[ParamNames.ActionId] = actionId.ToString();
            isNew = false;
        }

        protected Action(Entity entity, DataRow row)
            : base(entity, row)
        {
            //this.parameters[ParamNames.ActionID] = -1;
        }

        protected Action(Entity entity, PresentationObject firm)
            : base(entity)
        {
            parameters[ParamNames.FirmId] = firm.IDs[0].ToString();
            parameters[ParamNames.FirmName] = firm.Name;
            parameters[Constants.Parameters.Name] = firm.Name;
            parameters[ParamNames.ActionId] = "-1";
            parameters[SecurityManager.ParamNames.UserId] = SecurityManager.LoggedUser.Id.ToString();
        }

        #endregion

        #region Public ----------------------------------------
        // DoAction переехал в Action.WinForms.cs.

        public static string CreateNameWithStartDatePeriod(string actionName, DataRow row)
        {
            return string.Format("{0} {1}", actionName,
                GetStartDatePeriodString(row[Action.ParamNames.StartDate], row[Action.ParamNames.FinishDate]));
        }

        public static string CreateNameWithFirmAndStartDatePeriod(string actionName, DataRow row)
        {
            string firmName = row.Table.Columns.Contains(Merlin.Classes.Action.ParamNames.FirmName)
                ? ParseHelper.GetStringFromObject(row[Merlin.Classes.Action.ParamNames.FirmName], string.Empty)
                : string.Empty;

            return string.Format("{0} ({1}) {2}",
                    actionName,
                    firmName,
                    GetStartDatePeriodString(row[Action.ParamNames.StartDate], row[Action.ParamNames.FinishDate])
                    );
        }

        private static string GetStartDatePeriodString(object startDateObj, object finishDateObj)
        {
            if (startDateObj != null && startDateObj != DBNull.Value && DateTime.TryParse(startDateObj.ToString(), out DateTime startDate) &&
                finishDateObj != null && finishDateObj != DBNull.Value && DateTime.TryParse(finishDateObj.ToString(), out DateTime finishDate))
            {
                return string.Format("[{0:dd.MM.yy}-{1:dd.MM.yy}]", startDate, finishDate);
            }

            return string.Empty;
        }

        public override string Name
        {
            get { return _name ?? base.Name; }
        }

        public void SetName(string name)
        {
            _name = name;
            this[Constants.Parameters.Name] = name;
        }

        public DataTable Campaigns(bool forceLoad = false)
        {
            DataAccessor.PrepareParameters(parameters, ChildEntity, InterfaceObjects.SimpleJournal, Constants.Actions.Load);
            return ((DataSet)DataAccessor.DoAction(parameters, forceLoad)).Tables[0];
        }

        public int ActionId
        {
            get { return int.Parse(this[ParamNames.ActionId].ToString()); }
        }

        public string FirmName
        {
            get { return this[ParamNames.FirmName].ToString(); }
        }

        public decimal TariffPrice
        {
            get { return ParseHelper.GetDecimalFromObject(this[ParamNames.TariffPrice], 0); }
        }

        public decimal Discount
        {
            get { return ParseHelper.GetDecimalFromObject(this[ParamNames.Discount], 0); }
        }

        public decimal TotalPrice
        {
            get { return ParseHelper.GetDecimalFromObject(this[ParamNames.TotalPrice], 0); }
        }

        public Firm Firm
        {
            get
            {
                if (_firm == null)
                {
                    if (!parameters.ContainsKey(ParamNames.FirmId)) Refresh();
                    _firm = Firm.GetFirmById(int.Parse(this[ParamNames.FirmId].ToString()));
                }
                return _firm;
            }
        }

        public int FirmID
        {
            get
            {
                return ParseHelper.GetInt32FromObject(this[ParamNames.FirmId], 0);
            }
        }

        public DateTime FinishDate
        {
            get
            {
                if (!parameters.ContainsKey(ParamNames.FinishDate)) Refresh();
                object value = this[ParamNames.FinishDate];
                if (value == null || value == DBNull.Value)
                    return DateTime.MinValue;
                return DateTime.Parse(value.ToString());
            }
        }

        public DateTime StartDate
        {
            get
            {
                if (!parameters.ContainsKey(ParamNames.StartDate)) Refresh();
                object value = this[ParamNames.StartDate];
                if (value == null || value == DBNull.Value)
                    return DateTime.MinValue;
                return DateTime.Parse(value.ToString());
            }
        }

        public int CreatorId
        {
            get { return int.Parse(parameters[SecurityManager.ParamNames.UserId].ToString()); }
        }

        public DateTime? DeleteDate
        {
            get
            {
                if (parameters[ParamNames.DeleteDate] == DBNull.Value) return null;
                return DateTime.Parse(parameters[ParamNames.DeleteDate].ToString());
            }
        }

        public SecurityManager.User Creator
        {
            get { return SecurityManager.GetUser(CreatorId); }
        }

        // PrintContracts/PrintBillContracts/PrintSponsorContracts/PrintBills переехали в Action.WinForms.cs.

        // PrintMediaPlan и GetSelectedMonths переехали в Action.WinForms.cs.

        internal static IList<Campaign> GetCampaigns(DataTable dt)
        {
            return GetCampaigns(dt, null);
        }

        // campaignIds != null — берём только эти кампании (веер работает с выбранной
        // пользователем частью линейных кампаний акции). Фильтр стоит до
        // Campaign.GetCampaignById, чтобы не тянуть из БД невыбранные кампании.
        private static IList<Campaign> GetCampaigns(DataTable dt, ICollection<int> campaignIds)
        {
            IList<Campaign> campaigns = new List<Campaign>();
            //DataTable dt = ds.Tables[Constants.TableNames.Data];
            foreach (DataRow dr in dt.Rows)
            {
                int campaignId = int.Parse(dr[Campaign.ParamNames.CampaignId].ToString());
                if (campaignIds != null && !campaignIds.Contains(campaignId))
                    continue;
                // GetCampaignById отдаёт null для удалённой кампании.
                Campaign campaign = Campaign.GetCampaignById(campaignId);
                if (campaign != null)
                    campaigns.Add(campaign);
            }
            return campaigns;
        }

        private Dictionary<object, object> SelectMonthsToShow()
        {
            DataSet dsMonthes = GetMonthes();

            Dictionary<object, object> dMonthsToShow = new Dictionary<object, object>();

            foreach (DataRow row in dsMonthes.Tables[0].Rows)
            {
                int month = ParseHelper.ParseToInt32(row["MonthDate"].ToString(), -1);
                int year = ParseHelper.ParseToInt32(row["MonthYear"].ToString(), -1);
                if (month >= 0 && year >= 0)
                {
                    DateTime date = new DateTime(year, month, 1);
                    dMonthsToShow.Add(date, date.ToString("MMMM yyy"));
                }
            }
            return dMonthsToShow;
        }

        private DataSet GetMonthes()
        {
            Dictionary<string, object> procParameters = new Dictionary<string, object>(StringComparer.CurrentCultureIgnoreCase)
            {
                [ParamNames.ActionId] = ActionId,
                // Месяцы по фактическим окнам — как и сам медиаплан.
                ["isFact"] = true
            };
            return DataAccessor.LoadDataSet("GetMonthes", procParameters);
        }


        public DataSet GetMassmedias(Agency agency)
        {
            Dictionary<string, object> procParameters = DataAccessor.CreateParametersDictionary();
            procParameters.Add("actionID", ActionId);
            procParameters.Add("agencyID", agency.AgencyId);
            return DataAccessor.LoadDataSet("GetMassmedias", procParameters);
        }

        public bool IsConfirmed
        {
            get
            {
                if (!parameters.ContainsKey(ParamNames.IsConfirmed)) Refresh();
                return bool.Parse(parameters[ParamNames.IsConfirmed].ToString());
            }
        }

        #endregion

        // PrintAgencyDocuments переехал в Action.WinForms.cs; выбор фирмы и менеджера
        // для ChangeFirm/ChangeCreator — там же, применение — здесь (нужно и вебу).

        /// <summary>
        /// Можно ли сменить фирму-заказчика: администратору, бухгалтеру и у макета —
        /// всегда; у подтверждённой — только если акция началась не раньше текущего
        /// месяца и ещё не закончилась.
        /// </summary>
        public bool IsChangeFirmPossible
        {
            get
            {
                if (SecurityManager.LoggedUser.IsAdmin || SecurityManager.LoggedUser.IsBookKeeper || !IsConfirmed) return true;
                // если акция началась в предыдущем месяце или ранее, то нельзя
                if (new DateTime(StartDate.Year, StartDate.Month, 1) < new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)) return false;
                // если начало в этом месяце, то не должна уже закончиться
                if (FinishDate < DateTime.Today) return false;

                return true;
            }
        }

        public void ApplyFirmChange(int firmId)
        {
            this[ParamNames.FirmId] = firmId;
            Update();
            Refresh();
            OnObjectChanged(this);
        }

        public void ApplyCreatorChange(object managerId)
        {
            parameters[ParamNames.NewCreatorId] = managerId.ToString();
            Update();
            Refresh();
        }


        #region Protected -----------------------------------
        protected bool IsDeleted
        {
            get { return this[ParamNames.DeleteDate] != DBNull.Value; }
        }

        // PrintContract/PrintSponsorContract/PrintBillContract/PrintBill переехали в Action.WinForms.cs.

        // GetBill(Agency, Form) и CreateBill переехали в Action.WinForms.cs.

        protected PresentationObject GetBill(int agencyId, Entity entityBill)
        {
            Dictionary<string, object> procParameters = DataAccessor.PrepareParameters(entityBill);
            procParameters[ParamNames.ActionId] = ActionId;
            procParameters[Agency.ParamNames.AgencyId] = agencyId;

            DataSet ds = (DataSet)DataAccessor.DoAction(procParameters);
            if (ds.Tables[Constants.TableNames.Data].Rows.Count == 0)
                return null;
            return entity.CreateObject(ds.Tables[Constants.TableNames.Data].Rows[0]);
        }

        #endregion

        public string GetAgenciesString(string mmIds)
        {
            Dictionary<string, object> parametersMM = new Dictionary<string, object>
            {
                [ParamNames.ActionId] = ActionId,
                ["massmediaIDString"] = mmIds,
                ["agencies"] = DBNull.Value
            };
            DataAccessor.ExecuteNonQuery("GetAgenciesString", parametersMM);
            return parametersMM["agencies"].ToString();
        }

        // SetAdvertTypeOrSubstituteRoller переехал в Action.WinForms.cs (Globals.ShowSimpleJournal, Cursor).

        #region Added issues calculation

        /// <param name="campaignIds">
        /// Кампании, в контексте которых работает веер. null — все линейные кампании акции.
        /// Слоты «Добавленных выпусков» — пересечение по этим кампаниям, а не по всей акции.
        /// </param>
        public DataTable BuildAddedIssuesTable(ICollection<int> campaignIds = null)
        {
            DataTable addedIssues = CreateAddedIssuesTable();
            // Значение по умолчанию колонки, а не заполнение строк: строки в эту таблицу
            // дописывает ещё и TariffWithRangeGrid.AddIssuesRange, и им фильтр нужен тоже
            // (MasterIssue создаётся из строки — см. MasterIssue.Delete -> MasterIssueDelete).
            addedIssues.Columns[Campaign.ParamNames.CampaignIds].DefaultValue = BuildCampaignIdsCsv(campaignIds);
            if (ChildEntity == null)
                return addedIssues;

            DataTable campaignsTable = Campaigns();
            if (campaignsTable == null || campaignsTable.Rows.Count == 0)
                return addedIssues;

            IList<Campaign> campaigns = GetCampaigns(campaignsTable, campaignIds);
            List<Campaign> actualCampaigns = new List<Campaign>();
            foreach (Campaign campaign in campaigns)
            {
                // Веер работает только с линейными кампаниями. Выпуски модульных/спонсорских
                // кампаний акции лежат в тех же таблицах, но в веерных «Добавленных выпусках»
                // им не место — иначе на пустой сетке появляется список чужих выпусков.
                if (campaign != null && campaign.CampaignType == Campaign.CampaignTypes.Simple)
                    actualCampaigns.Add(campaign);
            }

            if (actualCampaigns.Count == 0)
                return addedIssues;

            Entity issueEntity = EntityManager.GetEntity((int)Entities.Issue);
            List<Dictionary<IssueSlotKey, List<DataRow>>> groupedIssues = new List<Dictionary<IssueSlotKey, List<DataRow>>>();

            foreach (Campaign campaign in actualCampaigns)
            {
                campaign.ChildEntity = issueEntity;
                DataTable campaignIssues = campaign.GetContent();
                Dictionary<IssueSlotKey, List<DataRow>> grouped = GroupIssuesBySlot(campaignIssues);

                if (grouped.Count == 0)
                    return addedIssues;

                groupedIssues.Add(grouped);
            }

            HashSet<IssueSlotKey> commonSlots = BuildCommonSlots(groupedIssues);
            if (commonSlots.Count == 0)
                return addedIssues;

            List<IssueSlotKey> sortedSlots = new List<IssueSlotKey>(commonSlots);
            sortedSlots.Sort(IssueSlotKeyComparer.Instance);

            // ?? BuildAddedIssuesTable: цикл по слотам ??????????????????????????????????
            foreach (IssueSlotKey slot in sortedSlots)
            {
                int count = GetSlotIssueCount(slot, groupedIssues);   // ? сколько issues в слоте
                for (int i = 0; i < count; i++)                        // ? итерируем по каждому
                {
                    DataRow representative = GetRepresentativeIssueRow(slot, groupedIssues, i);
                    if (representative != null)
                        TryAddIssueRow(addedIssues, representative, slot);
                }
            }

            return addedIssues;
        }

        /// <summary>
        /// Номер ролика в списке «Ролики» фирмы («№» в гриде). Колонку заполняет форма веера
        /// (EditIssuesForm.ShowCurrentIssues): номера считаются на лету по порядку строк того грида.
        /// </summary>
        internal const string RollerNumberColumn = "rollerNumber";

        /// <summary>
        /// Статистика веера: наибольшая доля прайма линейных кампаний акции и её станция — «42,0% (Европа Плюс)»
        /// (Actions1 по номеру акции; docs/tasks/package-discount-prime-limit.md). Нет значения — пусто.
        /// </summary>
        internal string PrimePercentMaxText()
        {
            object value = this["primePercentMax"];
            if (value == null || value == DBNull.Value)
                return string.Empty;
            return Campaign.PrimePercentText(value) + " (" + Convert.ToString(this["primePercentMaxMassmedia"]).Trim() + ")";
        }

        private static DataTable CreateAddedIssuesTable()
        {
            DataTable table = new DataTable("AddedIssues");
            table.Columns.Add("issueDate", typeof(DateTime));
            table.Columns.Add(Entity.ParamNames.NAME, typeof(string));
            table.Columns.Add(Roller.ParamNames.RollerId, typeof(string));
            table.Columns.Add(RollerNumberColumn, typeof(int));
            table.Columns.Add("durationString", typeof(string));
            table.Columns.Add(Issue.ParamNames.PositionName, typeof(string));
            table.Columns.Add(Issue.ParamNames.PositionId, typeof(string));
            table.Columns.Add("RowNum", typeof(Guid));
            table.Columns.Add(Issue.ParamNames.IssueId, typeof(int));
            table.Columns.Add(Action.ParamNames.ActionId, typeof(int));
            // Выбранные кампании веера: уезжает параметром в MasterIssueDelete через
            // parameters создаваемого из строки MasterIssue (PresentationObject.Init).
            table.Columns.Add(Campaign.ParamNames.CampaignIds, typeof(string));
            return table;
        }

        // null — веер работает со всеми линейными кампаниями акции (SQL-процедуры трактуют
        // NULL именно так). Пустой список — это не «все», а «ни одной»: отдаём заведомо
        // несуществующий campaignID, иначе снятие всех галочек молча вернуло бы всю акцию.
        internal static string BuildCampaignIdsCsv(ICollection<int> campaignIds)
        {
            if (campaignIds == null)
                return null;
            if (campaignIds.Count == 0)
                return "-1";
            return string.Join(",", campaignIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        }

        private static Dictionary<IssueSlotKey, List<DataRow>> GroupIssuesBySlot(DataTable issues)
        {
            Dictionary<IssueSlotKey, List<DataRow>> result = new Dictionary<IssueSlotKey, List<DataRow>>();
            if (issues == null || !issues.Columns.Contains(Issue.ParamNames.IssueDate))
                return result;

            foreach (DataRow row in issues.Rows)
            {
                if (!TryGetIssueDate(row, out DateTime issueDate))
                    continue;

                IssueSlotKey key = IssueSlotKey.From(issueDate,
                    ParseHelper.ParseToInt32(ResolveString(row, Roller.ParamNames.RollerId), 0),
                    ResolvePositionId(row));
                if (!result.TryGetValue(key, out List<DataRow> rows))
                {
                    rows = new List<DataRow>();
                    result[key] = rows;
                }

                rows.Add(row);
            }

            return result;
        }

        private static HashSet<IssueSlotKey> BuildCommonSlots(List<Dictionary<IssueSlotKey, List<DataRow>>> groupedIssues)
        {
            HashSet<IssueSlotKey> commonSlots = null;
            foreach (Dictionary<IssueSlotKey, List<DataRow>> campaignSlots in groupedIssues)
            {
                if (commonSlots == null)
                {
                    commonSlots = new HashSet<IssueSlotKey>(campaignSlots.Keys);
                }
                else
                {
                    commonSlots.IntersectWith(campaignSlots.Keys);
                }

                if (commonSlots.Count == 0)
                    break;
            }

            return commonSlots ?? new HashSet<IssueSlotKey>();
        }

        private static DataRow GetRepresentativeIssueRow(IssueSlotKey slot, List<Dictionary<IssueSlotKey, List<DataRow>>> groupedIssues, int index = 0)                                         // ? было: только [0]
        {
            foreach (Dictionary<IssueSlotKey, List<DataRow>> campaignSlots in groupedIssues)
            {
                List<DataRow> slotIssues;
                if (campaignSlots.TryGetValue(slot, out slotIssues)
                    && slotIssues != null
                    && slotIssues.Count > index)                   // ? проверяем index
                    return slotIssues[index];
            }
            return null;
        }

        /// <summary>
        /// Возвращает количество issues, которые нужно добавить для данного слота:
        /// минимум по всем кампаниям (пересечение по количеству).
        /// </summary>
        private static int GetSlotIssueCount(
            IssueSlotKey slot,
            List<Dictionary<IssueSlotKey, List<DataRow>>> groupedIssues)
        {
            int min = int.MaxValue;
            foreach (Dictionary<IssueSlotKey, List<DataRow>> campaignSlots in groupedIssues)
            {
                List<DataRow> slotIssues;
                if (campaignSlots.TryGetValue(slot, out slotIssues))
                    min = Math.Min(min, slotIssues.Count);
                else
                    return 0; // слота нет в какой-то кампании — ничего не добавляем
            }
            return min == int.MaxValue ? 0 : min;
        }

        private bool TryAddIssueRow(DataTable target, DataRow source, IssueSlotKey slot)
        {
            DateTime issueDate;
            if (!TryGetIssueDate(source, out issueDate))
                return false;

            return CreateAddedIssueRow(target, source, slot.ToDateTime());
        }

        private bool CreateAddedIssueRow(DataTable target, DataRow source, DateTime issueDate)
        {
            if (!ColumnExists(source, Issue.ParamNames.IssueId))
                return false;

            int issueId = ParseHelper.ParseToInt32(source[Issue.ParamNames.IssueId].ToString(), 0);

            DataRow newRow = target.NewRow();
            newRow["issueDate"] = issueDate;
            newRow[Entity.ParamNames.NAME] = ResolveString(source, Entity.ParamNames.NAME, RollerIssue.ParamNames.RollerName);
            newRow["rollerID"] = ResolveString(source, Roller.ParamNames.RollerId);
            newRow["durationString"] = ResolveDurationString(source);
            int positionId = ResolvePositionId(source);
            newRow[Issue.ParamNames.PositionName] = Issue.GetPositionDisplayName((RollerPositions)positionId);
            newRow["positionID"] = positionId.ToString(CultureInfo.InvariantCulture);
            newRow["RowNum"] = Guid.NewGuid();
            newRow[Issue.ParamNames.IssueId] = issueId;
            newRow[Action.ParamNames.ActionId] = ActionId;

            target.Rows.Add(newRow);
            return true;
        }

        private static bool TryGetIssueDate(DataRow row, out DateTime issueDate)
        {
            issueDate = DateTime.MinValue;
            if (!ColumnExists(row, Issue.ParamNames.IssueDate))
                return false;

            issueDate = ParseHelper.GetDateTimeFromObject(row[Issue.ParamNames.IssueDate], DateTime.MinValue);
            return issueDate != DateTime.MinValue;
        }

        private static string ResolveDurationString(DataRow row)
        {
            if (ColumnExists(row, Roller.ParamNames.DurationString))
            {
                object value = row[Roller.ParamNames.DurationString];
                if (value != DBNull.Value)
                    return value.ToString();
            }

            if (ColumnExists(row, Roller.ParamNames.Duration))
            {
                int seconds = ParseHelper.ParseToInt32(row[Roller.ParamNames.Duration].ToString(), 0);
                if (seconds > 0)
                {
                    TimeSpan span = TimeSpan.FromSeconds(seconds);
                    return span.Hours > 0 ? span.ToString(@"hh\:mm\:ss") : span.ToString(@"mm\:ss");
                }
            }

            return string.Empty;
        }

        private static int ResolvePositionId(DataRow row)
        {
            if (ColumnExists(row, Issue.ParamNames.PositionId))
                return ParseHelper.ParseToInt32(row[Issue.ParamNames.PositionId].ToString(), (int)RollerPositions.Undefined);

            if (ColumnExists(row, "position"))
                return ParseHelper.ParseToInt32(row["position"].ToString(), (int)RollerPositions.Undefined);

            return (int)RollerPositions.Undefined;
        }



        private static string ResolveString(DataRow row, params string[] columns)
        {
            if (row == null || row.Table == null)
                return string.Empty;

            foreach (string column in columns)
            {
                if (row.Table.Columns.Contains(column))
                {
                    object value = row[column];
                    if (value != DBNull.Value)
                        return value.ToString();
                }
            }

            return string.Empty;
        }

        private static bool ColumnExists(DataRow row, string columnName)
        {
            return row?.Table?.Columns.Contains(columnName) == true;
        }

        // Слот «Добавленных выпусков» — получас + ролик + позиция: общим для выбранных
        // кампаний считается только выпуск с тем же роликом и позицией. Без ролика в ключе
        // получас с разными роликами на разных станциях ложно становился синим, а в список
        // попадал ролик первой кампании (группировка как в RangeSlotIssues).
        private readonly struct IssueSlotKey : IEquatable<IssueSlotKey>
        {
            private readonly DateTime date;
            private readonly int slotIndex;
            public readonly int RollerId;
            public readonly int PositionId;

            private IssueSlotKey(DateTime date, int slotIndex, int rollerId, int positionId)
            {
                this.date = date;
                this.slotIndex = slotIndex;
                RollerId = rollerId;
                PositionId = positionId;
            }

            public static IssueSlotKey From(DateTime dateTime, int rollerId, int positionId)
            {
                int slot = ((dateTime.Hour * 60) + dateTime.Minute) / 30;
                return new IssueSlotKey(dateTime.Date, slot, rollerId, positionId);
            }

            public DateTime ToDateTime()
            {
                return date.AddMinutes(slotIndex * 30);
            }

            public bool Equals(IssueSlotKey other)
            {
                return date == other.date && slotIndex == other.slotIndex
                    && RollerId == other.RollerId && PositionId == other.PositionId;
            }

            public override bool Equals(object obj)
            {
                return obj is IssueSlotKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = (date.GetHashCode() * 397) ^ slotIndex;
                    hash = (hash * 397) ^ RollerId;
                    return (hash * 397) ^ PositionId;
                }
            }
        }

        private sealed class IssueSlotKeyComparer : IComparer<IssueSlotKey>
        {
            public static readonly IssueSlotKeyComparer Instance = new IssueSlotKeyComparer();

            private IssueSlotKeyComparer()
            {
            }

            public int Compare(IssueSlotKey x, IssueSlotKey y)
            {
                int result = x.ToDateTime().CompareTo(y.ToDateTime());
                if (result == 0)
                    result = x.RollerId.CompareTo(y.RollerId);
                return result != 0 ? result : x.PositionId.CompareTo(y.PositionId);
            }
        }
    }
        #endregion
}

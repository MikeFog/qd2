using FogSoft.WinForm;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.DataAccess;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;

namespace Merlin.Classes
{
    // Часть, работающая с диалогами, постепенно переезжает в ActionOnMassmedia.WinForms.cs.
	// Конвенция разреза — docs/tasks/web-migration-dialogs.md.
	public partial class ActionOnMassmedia : Action
	{
		internal class SplitRule
		{
			public enum SplitType
			{
				ByPeriod = 1,
				ByRollers = 2
			}

			public SplitRule(CampaignOnSingleMassmedia campaign)
			{
				this.campaign = campaign;
			}

			public readonly CampaignOnSingleMassmedia campaign;
			public SplitType splitType;
			public DateTime ?date;
			public List<PresentationObject> rollers;
		}

		public ActionOnMassmedia()
			: base(EntityManager.GetEntity((int) Entities.Action))
		{
			SetChildEntity();
		}

		public ActionOnMassmedia(int actionID)
			: base(EntityManager.GetEntity((int) Entities.Action), actionID)
		{
			SetChildEntity();
		}

		public ActionOnMassmedia(DataRow row)
			: base(EntityManager.GetEntity((int) Entities.Action), row)
		{
			SetChildEntity();
		}

		protected ActionOnMassmedia(Entity entity) : base(entity)
		{
			SetChildEntity();
        }

        public ActionOnMassmedia(PresentationObject firm)
			:
				base(EntityManager.GetEntity((int) Entities.Action), firm)
		{
			SetChildEntity();
			this[ParamNames.TotalPrice] = (decimal)0;
			this[ParamNames.IsConfirmed] = false;
            this[ParamNames.Ratio] = (decimal)1;
        }

		public int UserID
		{
			get
			{
				return ParseHelper.ParseToInt32(parameters[SecurityManager.ParamNames.UserId].ToString());
			}
		}

		private SecurityManager.User user;

		public SecurityManager.User User
		{
			get
			{
				if (user == null)
					user = SecurityManager.GetUser(UserID);
				return user;
			}
		}

		public override bool Refresh()
		{
			user = null;
			return base.Refresh();
		}

		// ShowPassport переехал в ActionOnMassmedia.WinForms.cs (открывает ActionForm).

		// DoAction переехал в ActionOnMassmedia.WinForms.cs.

        public override string DeleteConfirmationText 
		{
			get 
			{
                return string.Format(MessageAccessor.GetMessage(IsDeleted ? "DeleteActionPrompt" : "MoveAction2DeletedPrompt"), Name); 
			}
		}

		/// <summary>
		/// Разрешено ли делить/объединять акцию. <paramref name="messageKey"/> — ключ
		/// MessageAccessor с причиной отказа, null если разрешено.
		/// </summary>
		public bool CanSplitOrMerge(DateTime startDate, out string messageKey)
		{
			messageKey = null;
            if (SecurityManager.LoggedUser.IsAdmin || SecurityManager.LoggedUser.IsTrafficManager || !IsConfirmed) return true;
			if(startDate <= DateTime.Today)
			{
				messageKey = "SplitAllowedByAdmin";
				return false;
            }
			return true;
        }

		/// <summary>
		/// Кампании — кандидаты на перенос в новую акцию. null, если делить нечего;
		/// тогда <paramref name="messageKey"/> содержит ключ причины.
		/// </summary>
		public DataTable GetCampaignsForSplit(out string messageKey)
		{
			messageKey = null;
			DataTable dt = Campaigns();
			if (dt.Rows.Count < 2)
			{
				messageKey = "CanNotSplitAction";
				return null;
			}
			return dt;
		}

		/// <summary>
		/// Проверяет выбор пользователя для деления акции.
		/// </summary>
		/// <param name="selectedPaymentTypeIds">Типы оплаты выбранных кампаний, по одному на кампанию.</param>
		public bool IsSplitSelectionValid(ICollection<int> selectedPaymentTypeIds, out string messageKey)
		{
			messageKey = null;
			int selectedCount = selectedPaymentTypeIds.Count;
			if (ArePaymentKindsMixed(selectedPaymentTypeIds))
			{
				messageKey = PaymentKindMixedMessage;
				return false;
			}
			if (selectedCount == Campaigns().Rows.Count)
			{
				messageKey = "TooManyCampaignsSelected";
				return false;
			}
			if (selectedCount == 0)
			{
				messageKey = "NoCampaignSelected";
				return false;
			}
			return true;
		}

		/// <summary>
		/// Переносит выбранные кампании в новую акцию и пересчитывает обе.
		/// </summary>
		public void ApplySplitAction(IList<PresentationObject> campaignsToMove)
		{
			EnsurePaymentKindsNotMixed(campaignsToMove);
			ActionOnMassmedia newAction = CreateNewActionForSplit();
			foreach (var campaign in campaignsToMove)
			{
				campaign[ParamNames.ActionId] = newAction[ParamNames.ActionId];
				campaign.Update();
			}
			Recalculate();
			newAction.Recalculate();
		}

		private ActionOnMassmedia CreateNewActionForSplit()
		{
            ActionOnMassmedia newAction = new ActionOnMassmedia(Firm);
            newAction[ParamNames.IsConfirmed] = IsConfirmed;
            newAction[SecurityManager.ParamNames.UserId] = this[SecurityManager.ParamNames.UserId];
            newAction.Update();
			return newAction;
        }

		// SplitAction, IsSplitOrMergeEnabled и CheckCampaignsSelectionResultForActionSplit
		// переехали в ActionOnMassmedia.WinForms.cs (диалоги и показ сообщений).

        // SplitCampaign переехал в ActionOnMassmedia.WinForms.cs.

        /// <summary>Кампании — кандидаты на разделение по кампаниям (тип Simple).</summary>
        internal bool CanSplitCampaign(out string messageKey)
        {
            messageKey = null;
            if (SetCampaignsFilterByType(Campaign.CampaignTypes.Simple).DefaultView.Count == 0)
            {
                messageKey = "NoCampaignsForSplit";
                return false;
            }
            return true;
        }

        /// <summary>Делит акцию по правилам <paramref name="splitRules"/> на новую акцию.</summary>
        internal void ApplySplitCampaign(IEnumerable<SplitRule> splitRules)
        {
            var rules = new List<SplitRule>(splitRules);
            EnsurePaymentKindsNotMixed(rules.ConvertAll(rule => (PresentationObject)rule.campaign));
            ActionOnMassmedia newAction = CreateNewActionForSplit();

            foreach (SplitRule rule in rules)
            {
                Campaign newCampaign = Campaign.CreateInstance(
                    int.Parse(rule.campaign[Campaign.ParamNames.CampaignTypeId].ToString()),
                    int.Parse(rule.campaign[Campaign.ParamNames.PaymentTypeID].ToString()),
                    int.Parse(rule.campaign[Campaign.ParamNames.MassmediaId].ToString()),
                    int.Parse(rule.campaign[Campaign.ParamNames.AgencyID].ToString()));
                newCampaign[ParamNames.ActionId] = newAction[ParamNames.ActionId];
                newCampaign[Campaign.ParamNames.ManagerDiscount] = rule.campaign[Campaign.ParamNames.ManagerDiscount];
                newCampaign.Update();
                MoveIssues(newCampaign, rule);
            }
            Recalculate();
            newAction.Recalculate();
            OnParentChanged(this, 1);
        }

		private void MoveIssues(Campaign newCampaign, SplitRule rule)
		{
			Dictionary<string, object> procParameters =	new Dictionary<string, object>(StringComparer.CurrentCultureIgnoreCase)
			{
				["splitType"] = (int)rule.splitType,
                ["oldCampaignId"] = rule.campaign.CampaignId,
                ["newCampaignId"] = newCampaign.CampaignId
            };

            if (rule.splitType == SplitRule.SplitType.ByRollers)
            {
                foreach (var roller in rule.rollers)
                {
                    procParameters[Roller.ParamNames.RollerId] = int.Parse(roller[Roller.ParamNames.RollerId].ToString());
                    DataAccessor.ExecuteNonQuery("MoveIssues2NewCampaign", procParameters);
                }
            }
            else
            {
				procParameters["splitDate"] = rule.date;
                DataAccessor.ExecuteNonQuery("MoveIssues2NewCampaign", procParameters);
            }
        }

		internal DataTable SetCampaignsFilterByType(Campaign.CampaignTypes type)
		{
            DataTable filteredCampaigns = Campaigns();
            filteredCampaigns.DefaultView.RowFilter = string.Format("campaignTypeID = {0}", (int)type);

            return filteredCampaigns;
        }

        // ---- «Эфирные справки» (PrintOnAirInquireMass, Deploy/111): справки по всем кампаниям акции. Месяцы и «Включать
        // цену» спрашиваются один раз; справка каждой кампании — как одиночная «Эфирная справка» (шаблон и подпись по её
        // агентству и станции, у пакетной — по каждой станции пакета). Диалоги — ActionOnMassmedia.WinForms.cs и веб
        // (ObjectActions.Documents.cs).

        /// <summary>Кампания акции для эфирных справок и месяцы, в которых у неё есть выходы.</summary>
        public sealed class OnAirInquireCampaign
        {
            internal OnAirInquireCampaign(Campaign campaign, IList<DateTime> months)
            {
                Campaign = campaign;
                Months = months;
            }

            /// <summary>Кампания своего вида (линейная, модульная, спонсорская, пакетная); класс Campaign внутренний.</summary>
            public PresentationObject Campaign { get; }

            /// <summary>Вид кампании, как в колонке «Тип» (iCampaignType).</summary>
            public string KindName => ((Campaign)Campaign).CampaignTypeName;

            /// <summary>Месяцы с выходами (sl_Months), первые числа, по порядку.</summary>
            public IList<DateTime> Months { get; }
        }

        /// <summary>
        /// Кампании акции, у которых есть одиночная «Эфирная справка» и она доступна (то же, что решает меню кампании:
        /// действие у её сущности, IsActionHidden, IsActionEnabled), с месяцами выходов. Кампании без выходов не входят.
        /// Порядок — как в списке кампаний акции.
        /// </summary>
        public IList<OnAirInquireCampaign> OnAirInquireCampaigns()
        {
            List<OnAirInquireCampaign> result = new List<OnAirInquireCampaign>();
            foreach (Campaign campaign in GetCampaigns(Campaigns(true)))
            {
                if (!campaign.Entity.TryGetActionRight(Campaign.ActionNames.PrintOnAirInquire, out _)
                    || campaign.IsActionHidden(Campaign.ActionNames.PrintOnAirInquire, ViewType.Tree)
                    || !campaign.IsActionEnabled(Campaign.ActionNames.PrintOnAirInquire, ViewType.Tree))
                    continue;
                IList<DateTime> months = campaign.OnAirInquireMonths();
                if (months.Count > 0)
                    result.Add(new OnAirInquireCampaign(campaign, months));
            }
            return result;
        }

        /// <summary>Месяцы для выбора — объединение месяцев кампаний, по порядку.</summary>
        public static IList<DateTime> OnAirInquireMonths(IEnumerable<OnAirInquireCampaign> campaigns)
        {
            SortedSet<DateTime> months = new SortedSet<DateTime>();
            foreach (OnAirInquireCampaign campaign in campaigns)
                months.UnionWith(campaign.Months);
            return new List<DateTime>(months);
        }

        // Clone переехал в ActionOnMassmedia.WinForms.cs.
        // ChangePaymentTypeMass (диалог) — тоже там; здесь только применение.

        /// <summary>Действующие типы оплаты — список выбора массовой смены.</summary>
        public static DataTable LoadActivePaymentTypes()
        {
            Dictionary<string, object> procParameters = DataAccessor.CreateParametersDictionary();
            procParameters["ShowActive"] = true;
            return DataAccessor.LoadDataSet("PaymentTypesLoad", procParameters).Tables[0];
        }

        /// <summary>Колонки чек-листа кампаний массовой смены типа оплаты (mass-change-payment-type-seed.sql).</summary>
        public const int PaymentTypeMassListSelector = 3;

        /// <summary>Колонки чек-листа кампаний массовой смены агентства (Deploy/109).</summary>
        public const int AgencyMassListSelector = 5;

        /// <summary>
        /// Кампании акции для чек-листа массовой смены: сущность 91 с селектором
        /// <paramref name="attributeSelector"/>. Клон — чтобы не менять селектор у
        /// общей закэшированной сущности.
        /// </summary>
        public static Entity CampaignListEntity(int attributeSelector = PaymentTypeMassListSelector)
        {
            Entity entity = (Entity)EntityManager.GetEntity((int)Entities.GeneralCampaign).Clone();
            entity.AttributeSelector = attributeSelector;
            return entity;
        }

        /// <summary>
        /// Массово меняет тип оплаты у выбранных кампаний акции. Отказы попадают в
        /// <paramref name="tableErrors"/> (пустая, если ошибок не было). Пересчёт не нужен —
        /// тип оплаты на цену не влияет.
        /// В пределах вида оплаты (признак «Не включать в счет на предоплату») — best-effort,
        /// каждая кампания своей транзакцией (CampaignIUD). Смена вида — только для всех
        /// кампаний акции разом и всё-или-ничего: по одной CampaignIUD отказал бы на первой
        /// же кампании (остальные ещё старого вида — PaymentKindMixedInAction).
        /// </summary>
        public void ApplyPaymentTypeChangeMass(int paymentTypeId, IEnumerable<PresentationObject> campaigns, out DataTable tableErrors)
        {
            tableErrors = ErrorManager.CreateErrorsTable();

            var toChange = new List<(Campaign campaign, string label)>();
            foreach (PresentationObject checkedCampaign in campaigns)
            {
                int campaignId = int.Parse(checkedCampaign.IDs[0].ToString());
                string label = string.IsNullOrEmpty(checkedCampaign.Name)
                    ? checkedCampaign[Campaign.ParamNames.MassmediaName].ToString()
                    : checkedCampaign.Name;

                try
                {
                    Campaign campaign = Campaign.GetCampaignById(campaignId);
                    if (campaign == null) continue;
                    if (campaign.PaymentTypeId == paymentTypeId) continue;
                    toChange.Add((campaign, label));
                }
                catch (Exception ex)
                {
                    ErrorManager.AddErrorRow(tableErrors, DateTime.Now,
                        string.Format("{0}: {1}", label, ErrorManager.GetErrorMessage(ex)));
                }
            }

            HashSet<int> excluded = PaymentTypesExcludedFromBill();
            bool newKind = excluded.Contains(paymentTypeId);
            if (!toChange.Exists(item => excluded.Contains(item.campaign.PaymentTypeId) != newKind))
            {
                foreach (var (campaign, label) in toChange)
                    ApplyPaymentTypeChange(campaign, label, paymentTypeId, tableErrors);
                return;
            }

            var changingIds = new HashSet<int>();
            foreach (var item in toChange)
                changingIds.Add(item.campaign.CampaignId);
            foreach (DataRow row in Campaigns().Rows)
            {
                if (!changingIds.Contains(Convert.ToInt32(row[Campaign.ParamNames.CampaignId]))
                    && excluded.Contains(Convert.ToInt32(row[Campaign.ParamNames.PaymentTypeID])) != newKind)
                {
                    ErrorManager.AddErrorRow(tableErrors, DateTime.Now, MessageAccessor.GetMessage("PaymentKindChangeNeedsAllCampaigns"));
                    return;
                }
            }

            foreach (var (campaign, label) in toChange)
                if (!campaign.IsChangePossible)
                    ErrorManager.AddErrorRow(tableErrors, DateTime.Now,
                        string.Format("{0}: {1}", label, Tr.T(Properties.Resources.ChangePaymentTypeIsForbidden)));

            if (tableErrors.Rows.Count == 0)
            {
                DataAccessor.BeginTransaction();
                try
                {
                    foreach (var (campaign, label) in toChange)
                    {
                        campaign[Campaign.ParamNames.CheckPaymentKind] = false;
                        ApplyPaymentTypeChange(campaign, label, paymentTypeId, tableErrors);
                    }

                    if (tableErrors.Rows.Count == 0)
                        DataAccessor.CommitTransaction();
                    else
                        DataAccessor.RollbackTransaction();
                }
                catch
                {
                    DataAccessor.RollbackTransaction();
                    throw;
                }
            }

            if (tableErrors.Rows.Count > 0)
                ErrorManager.AddErrorRow(tableErrors, DateTime.Now, MessageAccessor.GetMessage("PaymentKindChangeRolledBack"));
        }

        private static void ApplyPaymentTypeChange(Campaign campaign, string label, int paymentTypeId, DataTable tableErrors)
        {
            try
            {
                if (!campaign.IsChangePossible)
                {
                    ErrorManager.AddErrorRow(tableErrors, DateTime.Now,
                        string.Format("{0}: {1}", label, Tr.T(Properties.Resources.ChangePaymentTypeIsForbidden)));
                    return;
                }

                campaign.ApplyPaymentTypeChange(paymentTypeId);
            }
            catch (Exception ex)
            {
                ErrorManager.AddErrorRow(tableErrors, DateTime.Now,
                    string.Format("{0}: {1}", label, ErrorManager.GetErrorMessage(ex)));
            }
        }

        // ---- Массовая смена агентства (ChangeAgencyMass, Deploy/109). Правила — одиночной
        // смены у кампании: Campaign.IsChangePossible, Campaign.AgencyCandidates, отказ
        // CannotChangeAgency_PaymentExists в CampaignIUD. Диалог — в ActionOnMassmedia.WinForms.cs.

        /// <summary>
        /// Массово меняет агентство у выбранных кампаний акции: по одной кампании, каждая своей
        /// транзакцией (CampaignIUD), best-effort. Кампании, у которых агентство уже это,
        /// пропускаются молча; отказы попадают в <paramref name="tableErrors"/> (пустая, если
        /// ошибок не было).
        /// </summary>
        /// <returns>Сколько кампаний изменено.</returns>
        public int ApplyAgencyChangeMass(int agencyId, IEnumerable<PresentationObject> campaigns, out DataTable tableErrors)
        {
            tableErrors = ErrorManager.CreateErrorsTable();
            int changed = 0;

            foreach (PresentationObject checkedCampaign in campaigns)
            {
                int campaignId = int.Parse(checkedCampaign.IDs[0].ToString());
                string label = string.IsNullOrEmpty(checkedCampaign.Name)
                    ? checkedCampaign[Campaign.ParamNames.MassmediaName].ToString()
                    : checkedCampaign.Name;

                try
                {
                    Campaign campaign = Campaign.GetCampaignById(campaignId);
                    if (campaign == null) continue;
                    if (Convert.ToString(campaign[Campaign.ParamNames.AgencyID]) == agencyId.ToString()) continue;

                    if (!campaign.IsChangePossible)
                    {
                        ErrorManager.AddErrorRow(tableErrors, DateTime.Now,
                            string.Format("{0}: {1}", label, Tr.T(Properties.Resources.ChangeAgencyIsForbidden)));
                        continue;
                    }

                    campaign.ApplyAgencyChange(agencyId);
                    changed++;
                }
                catch (Exception ex)
                {
                    ErrorManager.AddErrorRow(tableErrors, DateTime.Now,
                        string.Format("{0}: {1}", label, ErrorManager.GetErrorMessage(ex)));
                }
            }

            return changed;
        }

        /// <summary>
        /// Агентства на выбор при массовой смене агентства. Администратору и бухгалтеру — все
        /// (как SelectionForm одиночной смены), остальным — общие для всех отмеченных кампаний
        /// по правилу Campaign.AgencyCandidates (агентства станции кампании, у пакетной —
        /// агентства пользователя); ничего не отмечено — пусто. Кандидаты кампании читаются
        /// один раз за жизнь объекта — одно окно выбора.
        /// </summary>
        public sealed class AgencyMassCandidates
        {
            private readonly bool _anyAgency =
                SecurityManager.LoggedUser.IsAdmin || SecurityManager.LoggedUser.IsBookKeeper;
            private readonly DataTable _all = EntityManager.GetEntity((int)Entities.Agency).GetContent();
            private readonly Dictionary<int, HashSet<int>> _byCampaign = new Dictionary<int, HashSet<int>>();

            /// <summary>Строки агентств (agencyID, name) для отмеченных кампаний.</summary>
            public DataTable For(IEnumerable<PresentationObject> campaigns)
            {
                HashSet<int> common = null;
                if (!_anyAgency)
                {
                    foreach (PresentationObject campaign in campaigns)
                    {
                        HashSet<int> ids = CandidatesOf(int.Parse(campaign.IDs[0].ToString()));
                        if (common == null) common = new HashSet<int>(ids);
                        else common.IntersectWith(ids);
                    }
                    if (common == null) common = new HashSet<int>();
                }

                DataTable result = _all.Clone();
                foreach (DataRow row in _all.Rows)
                    if (common == null || common.Contains(Convert.ToInt32(row[Agency.ParamNames.AgencyId])))
                        result.ImportRow(row);
                return result;
            }

            private HashSet<int> CandidatesOf(int campaignId)
            {
                if (_byCampaign.TryGetValue(campaignId, out HashSet<int> ids))
                    return ids;

                ids = new HashSet<int>();
                Campaign campaign = Campaign.GetCampaignById(campaignId);
                DataView candidates = campaign?.AgencyCandidates;
                if (candidates != null)
                    foreach (DataRowView row in candidates)
                        ids.Add(Convert.ToInt32(row[Agency.ParamNames.AgencyId]));
                _byCampaign[campaignId] = ids;
                return ids;
            }
        }

        // ---- Вид оплаты: в акции все кампании либо с «Не включать в счет на предоплату»
        // (PaymentType.isHidden), либо все без (с 29.10.2026; сервер — PaymentKindMixedInAction
        // в CampaignIUD/MergeActions). Здесь — проверки до создания новой акции (клон,
        // разделение), чтобы отказ не оставлял недоделанную акцию.

        public const string PaymentKindMixedMessage = "PaymentKindMixedInAction";

        /// <summary>Типы оплаты с признаком «Не включать в счет на предоплату».</summary>
        private static HashSet<int> PaymentTypesExcludedFromBill()
        {
            var result = new HashSet<int>();
            DataTable types = DataAccessor.LoadDataSet("PaymentTypesLoad", DataAccessor.CreateParametersDictionary()).Tables[0];
            foreach (DataRow row in types.Rows)
                if (Convert.ToBoolean(row["isHidden"]))
                    result.Add(Convert.ToInt32(row["paymentTypeID"]));
            return result;
        }

        /// <summary>Среди типов оплаты есть и с признаком «Не включать в счет на предоплату», и без.</summary>
        public static bool ArePaymentKindsMixed(IEnumerable<int> paymentTypeIds)
        {
            HashSet<int> excluded = PaymentTypesExcludedFromBill();
            bool hasExcluded = false, hasIncluded = false;
            foreach (int id in paymentTypeIds)
            {
                if (excluded.Contains(id)) hasExcluded = true;
                else hasIncluded = true;
            }
            return hasExcluded && hasIncluded;
        }

        internal static bool ArePaymentKindsMixed(IEnumerable<PresentationObject> campaigns)
        {
            var ids = new List<int>();
            foreach (PresentationObject campaign in campaigns)
                ids.Add(Convert.ToInt32(campaign[Campaign.ParamNames.PaymentTypeID]));
            return ArePaymentKindsMixed(ids);
        }

        private static void EnsurePaymentKindsNotMixed(IEnumerable<PresentationObject> campaigns)
        {
            if (ArePaymentKindsMixed(campaigns))
                throw new InvalidOperationException(MessageAccessor.GetMessage(PaymentKindMixedMessage));
        }

        /// <summary>
        /// Типы оплаты для новых модульных кампаний готовой акции (комбо-модуль: десктопный
        /// SelectComboModuleStep, веб — «Показать модули»). Остаются только типы того вида, который
        /// CampaignIUD примет: у смешанной старой акции и акции без кампаний — все.
        /// </summary>
        /// <param name="paymentTypes">Действующие типы оплаты.</param>
        /// <param name="idColumn">Колонка номера типа в <paramref name="paymentTypes"/>.</param>
        /// <param name="campaigns">Кампании акции (Campaigns).</param>
        /// <param name="suggested">
        /// Тип, который подставить: единственный у модульных кампаний, а если их нет — у остальных.
        /// null — типы разные, кампаний нет или тип больше не действует: выбирает пользователь.
        /// </param>
        public static DataTable PaymentTypesForModules(DataTable paymentTypes, string idColumn, DataTable campaigns, out int? suggested)
        {
            HashSet<int> all = new HashSet<int>(), modular = new HashSet<int>();
            foreach (DataRow campaign in campaigns.Rows)
            {
                int id = Convert.ToInt32(campaign[Campaign.ParamNames.PaymentTypeID]);
                all.Add(id);
                if (Convert.ToInt32(campaign[Campaign.ParamNames.CampaignTypeId]) == (int)Campaign.CampaignTypes.Module)
                    modular.Add(id);
            }

            HashSet<int> excluded = PaymentTypesExcludedFromBill();
            bool hasExcluded = all.Any(excluded.Contains);
            bool anyKind = all.Count == 0 || hasExcluded && !all.All(excluded.Contains);

            HashSet<int> used = modular.Count > 0 ? modular : all;
            suggested = null;
            DataTable result = paymentTypes.Clone();
            foreach (DataRow row in paymentTypes.Rows)
            {
                int id = Convert.ToInt32(row[idColumn]);
                if (!anyKind && excluded.Contains(id) != hasExcluded)
                    continue;
                result.ImportRow(row);
                if (used.Count == 1 && used.Contains(id))
                    suggested = id;
            }
            return result;
        }

        // ---- Карточка акции: кампании и цена (ActionForm в десктопе, страница акции в вебе) ----

        /// <summary>
        /// Добавляет кампании в акцию по одной: отказ по одной станции (например, такая
        /// кампания уже есть в акции — UIX_Campaign) не мешает остальным (решение по Д-4,
        /// docs/action-forms.md §10). Новая акция сначала записывается. Пересчёта нет:
        /// у кампании без выпусков нет цены.
        /// </summary>
        /// <param name="added">Записанные кампании, в порядке <paramref name="campaigns"/>.</param>
        /// <returns>Не добавленные — «станция - причина»; пустой список — добавлены все.</returns>
        internal List<string> AddCampaigns(IEnumerable<Campaign> campaigns, out List<Campaign> added)
        {
            if (IsNew) Update();

            added = new List<Campaign>();
            List<string> failed = new List<string>();
            foreach (Campaign campaign in campaigns)
            {
                string name = campaign[Campaign.ParamNames.MassmediaName] as string ?? Tr.T("Пакетная кампания");
                try
                {
                    campaign.Action = this;
                    campaign.Update();
                }
                catch (Exception ex)
                {
                    if (!(ex is System.Data.SqlClient.SqlException))   // SQL-отказы уже в логе (DataAccessor)
                        ErrorManager.LogError("Добавление кампании: " + name, ex); // i18n-ok: лог
                    failed.Add(name + " - " + (ErrorManager.GetErrorMessage(ex) ?? ex.Message));
                    continue;
                }
                added.Add(campaign);
            }
            return failed;
        }

        /// <summary>
        /// Цена акции при одном менеджерском коэффициенте <paramref name="ratio"/> у всех
        /// кампаний: сумма кампаний со всеми скидками, кроме менеджерской, умноженная на него.
        /// </summary>
        internal static decimal PriceWithManagerRatio(DataTable campaigns, decimal ratio)
        {
            decimal price = 0;
            foreach (DataRow row in campaigns.Rows)
            {
                Campaign campaign = new Campaign(row);
                price += campaign.Discount * campaign.PackDiscount * campaign.TariffPrice * ratio;
            }
            return price;
        }

        /// <summary>
        /// Менеджерская скидка хранится на кампании, у акции её нет — усреднённая: итоговая
        /// цена акции / сумма кампаний со всеми скидками, кроме менеджерской, 4 знака.
        /// </summary>
        internal decimal AverageManagerRatio(DataTable campaigns)
        {
            decimal priceWithoutManagerDiscount = PriceWithManagerRatio(campaigns, 1);
            return priceWithoutManagerDiscount == 0
                ? 0
                : Math.Round(TotalPrice / priceWithoutManagerDiscount, 4, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// «Цена рекламной акции»: итоговая цена распределяется по кампаниям с ненулевой ценой
        /// по тарифам, затем пересчёт акции — одной транзакцией. Последняя кампания забирает
        /// остаток, чтобы сумма сходилась до копейки.
        /// </summary>
        /// <param name="byRatio">true — у всех кампаний один менеджерский коэффициент
        /// <paramref name="ratio"/>; false — <paramref name="finalPrice"/> делится пропорционально
        /// нынешним итогам кампаний.</param>
        /// <param name="todayDate">Дата, на которую ставится скидка (бухгалтер и администратор
        /// выбирают её сами, остальным — сегодня).</param>
        internal void ApplyFinalPrice(decimal finalPrice, bool byRatio, decimal ratio, DateTime todayDate, int? managerDiscountReasonId)
        {
            if (!byRatio && TotalPrice == 0)
                throw new InvalidOperationException(Tr.T("Итоговая цена акции равна нулю: распределить новую цену пропорционально нечему. Задайте цену через коэффициент."));

            DataTable dataTable = Campaigns();
            // exclude campaigns with zero tariff price, as they won't be affected by discount and caused SQL error
            DataRow[] rows = dataTable.Select("TariffPrice <> 0");
            dataTable = rows.Length > 0
                ? rows.CopyToDataTable()
                : dataTable.Clone();

            DataAccessor.BeginTransaction();
            try
            {
                decimal distributedSoFar = 0m;
                int rowCount = dataTable.Rows.Count;

                for (int i = 0; i < rowCount; i++)
                {
                    Campaign campaign = new Campaign(dataTable.Rows[i]);
                    if (campaign.TariffPrice == 0) continue;

                    decimal newP;
                    if (i == rowCount - 1)
                    {
                        // ПОСЛЕДНЯЯ СТРОКА: забирает всё, что осталось от целевой суммы
                        newP = finalPrice - distributedSoFar;
                    }
                    else
                    {
                        // ОБЫЧНАЯ СТРОКА: считаем долю и жестко округляем до копеек
                        decimal rawP = byRatio
                            ? ratio * campaign.Discount * campaign.PackDiscount * campaign.TariffPrice
                            : finalPrice * campaign.FullPrice / TotalPrice;

                        newP = Math.Round(rawP, 2, MidpointRounding.AwayFromZero);
                        distributedSoFar += newP;
                    }

                    campaign.SetFinalPrice(newP, todayDate, SecurityManager.LoggedUser.Id, managerDiscountReasonId);
                }
                Recalculate(refreshFlag: true, todayDate: todayDate);
                DataAccessor.CommitTransaction();
            }
            catch
            {
                DataAccessor.RollbackTransaction();
                throw;
            }
        }

        /// <summary>Что делать с агентством кампании при клонировании.</summary>
        public enum CloneAgencyState
        {
            /// <summary>Агентство по-прежнему у станции — остаётся.</summary>
            Keep,
            /// <summary>Агентства уже нет у станции, действующее одно — подставляется оно.</summary>
            Replace,
            /// <summary>Агентства уже нет у станции, действующих несколько — выбирает пользователь.</summary>
            Choose,
            /// <summary>У станции нет действующих агентств — кампанию клонировать нельзя.</summary>
            Missing
        }

        /// <summary>
        /// Проверка агентства одной клонируемой кампании. Клон берёт агентство из исходной кампании, а станция
        /// за это время могла сменить агентство, и счета по новой акции ушли бы не тому агентству: действующие
        /// агентства станции (MassmediaAgencies) сверяются до клонирования, а не после.
        /// </summary>
        public sealed class CloneAgencyPlan
        {
            /// <param name="get">Читает параметр исходной кампании по имени (строка журнала или объект).</param>
            public CloneAgencyPlan(Func<string, object> get)
            {
                CampaignId = Convert.ToInt32(get(Campaign.ParamNames.CampaignId));
                CampaignTypeId = Convert.ToInt32(get(Campaign.ParamNames.CampaignTypeId));
                PaymentTypeId = Convert.ToInt32(get(Campaign.ParamNames.PaymentTypeID));
                OldAgencyId = Convert.ToInt32(get(Campaign.ParamNames.AgencyID));
                // у пакетной кампании станции нет
                if (CampaignTypeId != (int)Campaign.CampaignTypes.PackModule)
                    MassmediaId = Convert.ToInt32(get(Campaign.ParamNames.MassmediaId));
            }

            public int CampaignId { get; }
            public int CampaignTypeId { get; }
            public int PaymentTypeId { get; }
            public int? MassmediaId { get; }
            public int OldAgencyId { get; }

            public CloneAgencyState State { get; internal set; }
            /// <summary>Агентство новой кампании; null, пока при <see cref="CloneAgencyState.Choose"/> не выбрано.</summary>
            public int? NewAgencyId { get; internal set; }
            /// <summary>Действующие агентства: ключ — agencyID, значение — название.</summary>
            public IReadOnlyList<KeyValuePair<int, string>> Candidates { get; internal set; }

            /// <summary>
            /// Выбор пользователя там, где у станции несколько действующих агентств: когда прежнее не подходит
            /// (<see cref="CloneAgencyState.Choose"/>) или подходит, но пользователь хочет другое
            /// (<see cref="CloneAgencyState.Keep"/>). Не из <see cref="Candidates"/> — отказ.
            /// </summary>
            public bool TryChoose(int agencyId)
            {
                if ((State != CloneAgencyState.Choose && State != CloneAgencyState.Keep) || AgencyName(agencyId) == null)
                    return false;
                NewAgencyId = agencyId;
                return true;
            }

            public string AgencyName(int agencyId)
            {
                foreach (var c in Candidates)
                    if (c.Key == agencyId)
                        return c.Value;
                return null;
            }
        }

        /// <summary>
        /// Определяет для каждой кампании, что будет с её агентством. Действующие агентства станции читаются
        /// один раз на станцию; у пакетной кампании станции нет — берутся агентства пользователя, как при её создании.
        /// </summary>
        public static void PlanCloneAgencies(IEnumerable<CloneAgencyPlan> plans)
        {
            var byStation = new Dictionary<int, List<KeyValuePair<int, string>>>();
            List<KeyValuePair<int, string>> userAgencies = null;

            foreach (CloneAgencyPlan plan in plans)
            {
                List<KeyValuePair<int, string>> candidates;
                if (plan.MassmediaId == null)
                {
                    if (userAgencies == null)
                        userAgencies = AgencyOptions(SecurityManager.LoggedUser.Agencies);
                    candidates = userAgencies;
                }
                else if (!byStation.TryGetValue(plan.MassmediaId.Value, out candidates))
                {
                    candidates = AgencyOptions(StationAgencies(plan.MassmediaId.Value));
                    byStation[plan.MassmediaId.Value] = candidates;
                }

                plan.Candidates = candidates;
                plan.NewAgencyId = null;
                if (candidates.Exists(c => c.Key == plan.OldAgencyId))
                {
                    plan.State = CloneAgencyState.Keep;
                    plan.NewAgencyId = plan.OldAgencyId;
                }
                else if (candidates.Count == 1)
                {
                    plan.State = CloneAgencyState.Replace;
                    plan.NewAgencyId = candidates[0].Key;
                }
                else
                    plan.State = candidates.Count > 1 ? CloneAgencyState.Choose : CloneAgencyState.Missing;
            }
        }

        // Действующие агентства станции (MassmediaAgencies); то же, что ActionWorkspace.StationAgencies, которого в Client нет.
        private static DataTable StationAgencies(int massmediaId)
        {
            Dictionary<string, object> station = DataAccessor.CreateParametersDictionary();
            station[Massmedia.ParamNames.MassmediaId] = massmediaId;
            return ((Massmedia)EntityManager.GetEntity((int)Entities.MassMedia).CreateObject(station)).Agencies;
        }

        private static List<KeyValuePair<int, string>> AgencyOptions(DataTable agencies)
        {
            var result = new List<KeyValuePair<int, string>>();
            foreach (DataRow row in agencies.Rows)
                result.Add(new KeyValuePair<int, string>(Convert.ToInt32(row["agencyID"]), row["name"].ToString()));
            return result;
        }

        /// <summary>
        /// Первая пара кампаний, которые после замены агентств совпали по ключу кампании
        /// (станция, вид, тип оплаты, агентство — UIX_Campaign): было два агентства на одной станции, действующее осталось одно.
        /// Только среди плановых кампаний с уже определённым агентством. null — совпадений нет.
        /// </summary>
        public static (CloneAgencyPlan first, CloneAgencyPlan second)? FindCloneAgencyCollision(IEnumerable<CloneAgencyPlan> plans)
        {
            var seen = new Dictionary<(int?, int, int, int), CloneAgencyPlan>();
            foreach (CloneAgencyPlan plan in plans)
            {
                if (plan.NewAgencyId == null)
                    continue;
                var key = (plan.MassmediaId, plan.CampaignTypeId, plan.PaymentTypeId, plan.NewAgencyId.Value);
                if (seen.TryGetValue(key, out CloneAgencyPlan other))
                    return (other, plan);
                seen[key] = plan;
            }
            return null;
        }

        /// <summary>
        /// Сдвиг клона в днях: самая ранняя из <paramref name="campaigns"/> начнётся <paramref name="newStartDate"/>,
        /// остальные сдвигаются на столько же — взаимное расположение кампаний сохраняется (решение заказчика 29.10.2026:
        /// одна дата — начало новой акции, а не своя дата у каждой кампании). Кампании без выпусков (начала нет) не в счёт.
        /// </summary>
        public static int CloneShiftDays(DateTime newStartDate, IEnumerable<PresentationObject> campaigns)
        {
            DateTime? first = null;
            foreach (PresentationObject campaign in campaigns)
            {
                // У кампании без выпусков даты начала нет (NULL); DateTime.Parse("") ронял бы клон.
                string startDateText = campaign[Campaign.ParamNames.StartDate]?.ToString();
                if (string.IsNullOrEmpty(startDateText))
                    continue;
                DateTime start = DateTime.Parse(startDateText).Date;
                if (first == null || start < first)
                    first = start;
            }
            return first == null ? 0 : (newStartDate.Date - first.Value).Days;
        }

        /// <summary>
        /// Клонирует акцию с выбранными кампаниями так, что новая акция начинается
        /// <paramref name="newStartDate"/> (<see cref="CloneShiftDays"/>). Возвращает новую акцию;
        /// <paramref name="tableErrors"/> — таблица ошибок по отдельным кампаниям
        /// (пустая, если ошибок не было).
        /// </summary>
        /// <param name="chosenAgencies">
        /// Выбор пользователя там, где действующих агентств станции несколько (в том числе вместо прежнего, которое ещё подходит):
        /// campaignID исходной кампании → agencyID.
        /// Где агентство нельзя определить (нет действующих, выбор не сделан, пара совпала по ключу) —
        /// InvalidOperationException до создания акции: форма выбора кампаний такого не пропускает.
        /// </param>
        public ActionOnMassmedia ApplyClone(DateTime newStartDate, IEnumerable<int> campaignIds, out DataTable tableErrors,
            IReadOnlyDictionary<int, int> chosenAgencies = null)
        {
            var campaigns = new List<PresentationObject>();
            foreach (int campaignId in campaignIds)
                campaigns.Add(Campaign.GetCampaignById(campaignId));
            return ApplyClone(newStartDate, campaigns, out tableErrors, chosenAgencies);
        }

        /// <inheritdoc cref="ApplyClone(DateTime, IEnumerable{int}, out DataTable, IReadOnlyDictionary{int, int})"/>
        public ActionOnMassmedia ApplyClone(DateTime newStartDate, IEnumerable<PresentationObject> campaigns, out DataTable tableErrors,
            IReadOnlyDictionary<int, int> chosenAgencies = null)
        {
            var items = new List<PresentationObject>(campaigns);
            EnsurePaymentKindsNotMixed(items);
            int shiftInDays = CloneShiftDays(newStartDate, items);
            var plans = new Dictionary<int, CloneAgencyPlan>();
            foreach (PresentationObject campaign in items)
            {
                var plan = new CloneAgencyPlan(name => campaign[name]);
                plans[plan.CampaignId] = plan;
            }
            PlanCloneAgencies(plans.Values);
            foreach (CloneAgencyPlan plan in plans.Values)
            {
                if (chosenAgencies != null && chosenAgencies.TryGetValue(plan.CampaignId, out int chosen))
                    plan.TryChoose(chosen);
                if (plan.NewAgencyId == null)
                    throw new InvalidOperationException(
                        $"Клон кампании {plan.CampaignId}: агентство {plan.OldAgencyId} больше не действует у станции, новое не определено ({plan.State}).");
            }
            var collision = FindCloneAgencyCollision(plans.Values);
            if (collision != null)
                throw new InvalidOperationException(
                    $"Клон кампаний {collision.Value.first.CampaignId} и {collision.Value.second.CampaignId}: после замены агентств они совпали по станции, виду, типу оплаты и агентству.");

            ActionOnMassmedia newAction = new ActionOnMassmedia(Firm);
            newAction.Update();

            tableErrors = ErrorManager.CreateErrorsTable();

            foreach (PresentationObject campaign in items)
            {
                int campaignTypeId = int.Parse(campaign[Campaign.ParamNames.CampaignTypeId].ToString());
                CloneAgencyPlan agencyPlan = plans[Convert.ToInt32(campaign[Campaign.ParamNames.CampaignId])];

                Campaign newCampaign = Campaign.CreateInstance(
                    campaignTypeId,
                    int.Parse(campaign[Campaign.ParamNames.PaymentTypeID].ToString()),
                    campaignTypeId == (int)Campaign.CampaignTypes.PackModule ?
                        null : (int?)int.Parse(campaign[Campaign.ParamNames.MassmediaId].ToString()),
                    agencyPlan.NewAgencyId.Value);
                newCampaign[ParamNames.ActionId] = newAction[ParamNames.ActionId];
                newCampaign.Update();

                Campaign selectedCampaign = (Campaign)campaign;

                if (selectedCampaign.CampaignType == Campaign.CampaignTypes.Simple)
                    CloneRollerIssues(selectedCampaign, newCampaign, shiftInDays, tableErrors);
                else if (selectedCampaign.CampaignType == Campaign.CampaignTypes.Module)
                    CloneModuleIssues(selectedCampaign, newCampaign, shiftInDays, tableErrors);
                else if (selectedCampaign.CampaignType == Campaign.CampaignTypes.Sponsor)
                {
                    CloneProgramIssues(selectedCampaign, newCampaign, shiftInDays, tableErrors);
                    // Бонус роликов сверяется с Campaign.timeBonus/issuesDuration, которые ведёт только ActionRecalculate
                    // (Д-27): пересчёт после программ и после каждого ролика (Д-31, как у веба — В-33).
                    newAction.Recalculate(false);
                    CloneRollerIssues(selectedCampaign, newCampaign, shiftInDays, tableErrors, newAction);
                }
                else if (selectedCampaign.CampaignType == Campaign.CampaignTypes.PackModule)
                {
                    ClonePackModuleIssues(selectedCampaign, (CampaignPackModule)newCampaign, shiftInDays, tableErrors);
                }
            }
            ((ActionOnMassmedia)newAction).Recalculate();
            OnParentChanged(this, 1);
            return newAction;
        }

        private void ClonePackModuleIssues(Campaign campaign, CampaignPackModule newCampaign, int shiftInDays, DataTable tableErrors)
        {
            campaign.ChildEntity = EntityManager.GetEntity((int)Entities.PackModuleIssue);
            foreach (DataRow item in campaign.GetContent().Rows)
            {
                PackModuleIssue issue = new PackModuleIssue(item);
                DateTime newDate = issue.IssueDate.AddDays(shiftInDays);
                // есть ли прайс-лист для этого программы в новом дне ?
                PackModule module = issue.PackModule;
                Pricelist pricelist = module.GetPriceList(newDate);
                if (pricelist == null)
                    ErrorManager.AddErrorRow(tableErrors, newDate, Tr.Format(Properties.Resources.PackModulePricelistNotFound, module.Name));
                else
                {
                    try
                    {
						newCampaign.AddPackModuleIssue((PackModulePricelist)pricelist, issue.Roller, issue.Position, newDate, null);
                    }
                    catch (Exception ex)
                    {
                        ErrorManager.AddErrorRow(tableErrors, newDate, MessageAccessor.GetMessage(ex.Message));
                    }
                }
            }
        }

        private void CloneProgramIssues(Campaign campaign, Campaign newCampaign, int shiftInDays, DataTable tableErrors)
        {
			ProgramPartOfSponsorCampaign part = new ProgramPartOfSponsorCampaign(campaign.CampaignId);
            foreach (DataRow item in part.GetProgramIssues().Rows)
            {
                ProgramIssue issue = new ProgramIssue(item);
                DateTime newDate = issue.IssueDate.AddDays(shiftInDays);
				// есть ли прайс-лист для этой программы в новом дне ? По дню, а не по моменту выпуска: SponsorPricelistByDate
				// сверяет дату с датами срока без времени и без прайс-листа на дату отдаёт ближайший будущий.
				SponsorPricelist pricelist = issue.SponsorProgram.GetPricelist(newDate.Date);
                if (pricelist == null || newDate.Date < pricelist.StartDate.Date || newDate.Date > pricelist.FinishDate.Date)
				{
                    ErrorManager.AddErrorRow(tableErrors, newDate, Tr.Format(Properties.Resources.SponsorPricelistNotFound, issue.SponsorProgram.Name));
                    continue; 
				}
                    
				SponsorTariff tariff = pricelist.GetTariffBydate(newDate);
                if (tariff == null)
                {
                    ErrorManager.AddErrorRow(tableErrors, newDate, Tr.Format(Properties.Resources.SponsorTariffNotFound, issue.SponsorProgram.Name));
                    continue;
                }

                try
                {
					newCampaign.AddProgramIssue(issue.SponsorProgram, tariff.TariffId, newDate, tariff.Price, pricelist.Bonus, false);
                }
                catch (Exception ex)
                {
                    // Текст отказа по ключу iMessage, иначе — текст ошибки (MessageAccessor.GetMessage без ключа дал бы пустую строку).
                    ErrorManager.AddErrorRow(tableErrors, newDate, ErrorManager.GetErrorMessage(ex));
                }
            }
        }

        private void CloneModuleIssues(ObjectContainer campaign, Campaign newCampaign, int shiftInDays, DataTable tableErrors)
		{
            campaign.ChildEntity = EntityManager.GetEntity((int)Entities.ModuleIssue);
            foreach(DataRow item in campaign.GetContent().Rows)
			{
				ModuleIssue issue = new ModuleIssue(item);
                DateTime newDate = issue.IssueDate.AddDays(shiftInDays);
				// есть ли прайс-лист для этого модуля в новом дне ?
				Module module = issue.Module;
				ModulePricelist pricelist =  module.GetPriceList(newDate);
				if (pricelist == null)
					ErrorManager.AddErrorRow(tableErrors, newDate, Tr.Format(Properties.Resources.ModulePricelistNotFound, module.Name));
				else
				{
					try
					{
						newCampaign.AddModuleIssue(module, issue.Roller, pricelist, newDate, issue.Position, null);
					}
                    catch (Exception ex)
                    {
                        ErrorManager.AddErrorRow(tableErrors, newDate, MessageAccessor.GetMessage(ex.Message));
                    }
                }
            }
        }

        /// <summary>
        /// Выпуски роликов кампании — в новую со сдвигом. <paramref name="recalculateAfterEach"/> — акция, которую
        /// пересчитать после каждого поставленного выпуска (бонусные ролики спонсорской).
        /// </summary>
        private void CloneRollerIssues(ObjectContainer campaign, Campaign newCampaign, int shiftInDays, DataTable tableErrors,
            ActionOnMassmedia recalculateAfterEach = null)
        {
			Massmedia mm = (new CampaignOnSingleMassmedia(newCampaign.CampaignId)).Massmedia;
			campaign.ChildEntity = EntityManager.GetEntity((int)Entities.Issue);
			// GetContent(Filter) — то же, что базовый GetContent(), но у спонсорской кампании GetContent() перекрыт и
			// отдаёт строки частей «Программы» / «Ролики», а не выпуски (Д-31).
			foreach (DataRow item in campaign.GetContent(campaign.Filter).Rows)
			{
                RollerIssue issue = new RollerIssue(item);
				DateTime newDate = issue.IssueDateOriginal.AddDays(shiftInDays);

                TariffWindow window = mm.GetTariffWindow(newDate);
				if (window != null)
                {
					try
					{
						newCampaign.AddIssue(issue.Roller, window, issue.Position, null);
						recalculateAfterEach?.Recalculate(false);
					}
					catch (Exception ex)
					{
						ErrorManager.AddErrorRow(tableErrors, newDate, MessageAccessor.GetMessage(ex.Message));
					}
                }
				else
				{
					ErrorManager.AddErrorRow(tableErrors, newDate, Tr.T("Рекламное окно не найдено"));
				}
			}
        }

        // ShowRollers переехал в ActionOnMassmedia.WinForms.cs.

		public static bool CheckLoggedUserRight(string actionName, ActionOnMassmedia action)
		{
			if (SecurityManager.LoggedUser.Id != action.UserID
				&& !SecurityManager.LoggedUser.IsRightToEditForeignActions()
				&& (!SecurityManager.LoggedUser.IsRightToEditGroupActions() || action.User == null || !SecurityManager.LoggedUser.IsInGroup(action.User.Groups))
				&& (new List<string> { ActionNames.Activate, ActionNames.ActivateTest, ActionNames.Deactivate,
					ActionNames.Merge, ActionNames.Recalculate, Constants.EntityActions.Edit,
					Constants.EntityActions.Delete, Action.ActionNames.ChangeFirm,
					Action.ActionNames.ChangeCreator, Issue.ActionNames.SetFirst, Issue.ActionNames.SetSecond,
					Issue.ActionNames.SetLast, Issue.ActionNames.SetUnknow, Constants.EntityActions.Transfer,
					Constants.Actions.Substitute, Campaign.ActionNames.ChangePaymentType,
					Campaign.ActionNames.ChangeAgency, Action.ActionNames.ChangePaymentTypeMass,
					Action.ActionNames.ChangeAgencyMass,
					// Массовые снятие выпусков и смена позиций — как одиночные (решение 20.10.2026; до того в чужой акции проходили).
					Campaign.ActionNames.DeleteIssues, Constants.Actions.ChangePositions}).Contains(actionName))
				return false;
			return true;
		}

		public override bool IsActionHidden(string actionName, ViewType type)
		{
			if (!CheckLoggedUserRight(actionName, this))
				return true;
            if (actionName == ActionNames.Activate || string.Compare(actionName, ActionNames.ActivateTest) == 0)
                return base.IsActionHidden(actionName, type) || IsConfirmed;
            if (actionName == ActionNames.Deactivate)
                return base.IsActionHidden(actionName, type) || !IsConfirmed;

            return base.IsActionHidden(actionName, type);
		}

		public override bool IsActionEnabled(string actionName, ViewType type)
		{
			if (!CheckLoggedUserRight(actionName, this))
				return false;
			// Как одиночная «Эфирная справка» кампании: только у активированной акции.
			if (actionName == ActionNames.PrintOnAirInquireMass && !IsConfirmed)
				return false;

			return base.IsActionEnabled(actionName, type);
		}

		/// <summary>Вернуть удалённую акцию из журнала удалённых (ActionRestore).</summary>
		public void ApplyRestore()
		{
			Dictionary<string, object> procParameters = DataAccessor.CreateParametersDictionary();
			procParameters.Add(ParamNames.ActionId, ActionId);
			DataAccessor.ExecuteNonQuery("ActionRestore", procParameters);
			OnObjectDeleted(this);
		}

		// Merge (диалог) переехал в ActionOnMassmedia.WinForms.cs. Активация разрезана
		// (2026-09-29): запись и разбор результата — RunActivation здесь, окна
		// настроек и показ результата — в UI (десктоп и веб).

		/// <summary>Кандидаты на объединение с этой акцией. null, если объединять не с чем.</summary>
		public DataTable GetActionsForMerge()
		{
			Entity entityAction = EntityManager.GetEntity((int) Entities.Action);
			Dictionary<string, object> parametersActions =
				DataAccessor.PrepareParameters(entityAction, InterfaceObjects.SimpleJournal, Constants.Actions.Load);
			parametersActions[Firm.ParamNames.FirmId] = Firm.FirmId;
			parametersActions[SecurityManager.ParamNames.UserId] = parameters[SecurityManager.ParamNames.UserId];
			parametersActions["withoutActionId"] = ActionId;
			parametersActions["isShowActivate"] = IsConfirmed;
			parametersActions["isShowNotActivate"] = !IsConfirmed;
			DataSet ds = DataAccessor.DoAction(parametersActions) as DataSet;
			return ds?.Tables[Constants.TableNames.Data];
		}

		/// <summary>Объединяет эту акцию с <paramref name="action2"/>.</summary>
		public void ApplyMerge(ActionOnMassmedia action2)
		{
			Dictionary<string, object> parametersMerge = DataAccessor.CreateParametersDictionary();
			parametersMerge["firstActionID"] = ActionId;
			parametersMerge["secondActionID"] = action2.ActionId;
			parametersMerge["liveActionID"] = 0;
			DataAccessor.ExecuteNonQuery("MergeActions", parametersMerge);
			OnParentChanged(this, 1);
			/*
			int liveActionID = (int) parametersMerge["liveActionID"];
			if (liveActionID > 0)
			{
				ActionOnMassmedia action = GetActionById(liveActionID);
				action.Recalculate();
				OnParentChanged(this, 1);
			}
			*/
		}

		public void Recalculate(bool refreshFlag = true, DateTime? todayDate = null)
		{
			using (OperationScope.Start("ActionRecalculate"))
			{
			Dictionary<string, object> procParameters = DataAccessor.CreateParametersDictionary();
			procParameters[ParamNames.ActionId] = ActionId;

			if (todayDate.HasValue)
				procParameters["todayDate"] = todayDate.Value;

			// OUTPUT parameter
			procParameters[ParamNames.TotalPrice] = DBNull.Value;
			var oldTiotalPrice = TotalPrice;

            DataAccessor.ExecuteNonQuery("ActionRecalculate", procParameters);
			
			// подтянем OUTPUT в объект (на случай, если refreshFlag = false)
			if (procParameters.ContainsKey(ParamNames.TotalPrice) &&
				procParameters[ParamNames.TotalPrice] != DBNull.Value)
			{
				this[ParamNames.TotalPrice] = procParameters[ParamNames.TotalPrice];
			}

			if (refreshFlag)
				Refresh();

			// цена изменилась в любую сторону: подешевела — привязки оплат урезаются,
			// подорожала — доливаются из свободного остатка уже привязанных платежей (Deploy/94)
			if (oldTiotalPrice != TotalPrice && IsConfirmed)
				CorrectPaymentAction();
		}
		}

		private void CorrectPaymentAction()
		{
            var p = DataAccessor.CreateParametersDictionary();

            p[ParamNames.ActionId] = ActionId;
            DataAccessor.ExecuteNonQuery("PaymentAction_CorrectByActionTotalPrice", p, 30, true);
        }

        private void SetChildEntity()
		{
			ChildEntity = EntityManager.GetEntity((int) Entities.CampaignOnMassmedia);
		}

		// DeactivateAction переехал в ActionOnMassmedia.WinForms.cs.

		/// <summary>Можно ли деактивировать акцию. false — <paramref name="errorMessage"/> заполнен.</summary>
		public bool CanDeactivate(out string errorMessage)
		{
			if (!(SecurityManager.LoggedUser.IsAdmin || SecurityManager.LoggedUser.IsTrafficManager) && StartDate < DateTime.Today)
			{
				errorMessage = Tr.T(Properties.Resources.DeactivationNotAllowed);
				return false;
			}
			errorMessage = null;
			return true;
		}

		public void ApplyDeactivate()
		{
			DataAccessor.PrepareParameters(
				parameters, entity, InterfaceObjects.FakeModule, Constants.Actions.Deactivate);
			DataAccessor.DoAction(parameters);
			Refresh();
			OnObjectDeleted(this);
		}

        /// <summary>Параметры активации — окно «Параметры активации».</summary>
        public sealed class ActivationSettings
        {
            /// <summary>Пытаться переносить выпуски, которые не удалось активировать.</summary>
            public bool TryTransferFailedIssues { get; set; }
            public bool AllowDifferentWindowPrice { get; set; }
            public bool AvoidFirmRollerWindows { get; set; } = true;
            public int TransferAttemptCount { get; set; }

            /// <summary>Параметры без переноса — предпросмотр и «ОК» без галочки.</summary>
            public static ActivationSettings NoTransfer => new ActivationSettings();
        }

        /// <summary>Что вернула активация (или её предпросмотр).</summary>
        public sealed class ActivationResult
        {
            public DataTable Activated { get; internal set; }
            public DataTable Transferred { get; internal set; }
            public DataTable NotActivated { get; internal set; }
            /// <summary>Фатальная ошибка процедуры; null — её нет.</summary>
            public string FatalError { get; internal set; }
        }

        /// <summary>
        /// Ролики и выпуски программ без предмета рекламы. Без предмета не активируют: ролики
        /// сначала назначают в окне «ролики акции», выпуски программ — в окне «Предметы
        /// рекламы» каждой спонсорской кампании (ProgramPartsWithoutAdvertType); иначе
        /// ActionActivate удалил бы их как непрошедшие.
        /// </summary>
        public void CheckAdvertTypes(out bool rollersWithout, out bool programIssuesWithout)
        {
            Dictionary<string, object> procParameters = DataAccessor.CreateParametersDictionary();
            procParameters[ParamNames.ActionId] = ActionId;
            DataSet dataSet = DataAccessor.LoadDataSet("RollersWithoutAdvertype", procParameters);
            rollersWithout = dataSet.Tables[0].Rows.Count > 0;
            programIssuesWithout = dataSet.Tables[1].Rows.Count > 0;
        }

        /// <summary>
        /// Части «Программы для спонсоров» кампаний акции, где есть выпуски программ без
        /// предмета рекламы, — по одной на кампанию, для окна назначения перед активацией.
        /// </summary>
        public List<PresentationObject> ProgramPartsWithoutAdvertType()
        {
            Dictionary<string, object> procParameters = DataAccessor.CreateParametersDictionary();
            procParameters[ParamNames.ActionId] = ActionId;
            DataTable programIssues = DataAccessor.LoadDataSet("RollersWithoutAdvertype", procParameters).Tables[1];

            var campaignIds = new List<int>();
            foreach (DataRow row in programIssues.Rows)
            {
                int campaignId = (int)row[Campaign.ParamNames.CampaignId];
                if (!campaignIds.Contains(campaignId))
                    campaignIds.Add(campaignId);
            }
            return campaignIds.ConvertAll(id => (PresentationObject)new ProgramPartOfSponsorCampaign(id));
        }

        /// <summary>
        /// Активация (или предпросмотр при <paramref name="isTest"/>). После настоящей
        /// активации без фатальной ошибки акция перечитывается, пересчитывается и уходит
        /// из журнала макетов (OnObjectDeleted) — как было в десктопе.
        /// </summary>
        public ActivationResult RunActivation(bool isTest, ActivationSettings settings)
        {
            parameters["isTestActivate"] = isTest;
            parameters["tryTransferFailedIssues"] = settings.TryTransferFailedIssues;
            parameters["allowDifferentWindowPrice"] = settings.TryTransferFailedIssues && settings.AllowDifferentWindowPrice;
            parameters["avoidFirmRollerWindows"] = settings.TryTransferFailedIssues && settings.AvoidFirmRollerWindows;
            parameters["transferAttemptCount"] = settings.TryTransferFailedIssues ? settings.TransferAttemptCount : 0;

            DataAccessor.PrepareParameters(parameters, entity, InterfaceObjects.FakeModule, Constants.Actions.Activate);
            DataSet ds = (DataSet)DataAccessor.DoAction(parameters);

            var result = new ActivationResult
            {
                Activated = ds.Tables["activated"],
                Transferred = ds.Tables.Contains("transferred")
                    ? ds.Tables["transferred"]
                    : (ds.Tables.Count > 3 ? ds.Tables[3] : null),
                NotActivated = ds.Tables["notactivated"],
                FatalError = ds.Tables["fatal_errors"].Rows.Count > 0
                    ? ds.Tables["fatal_errors"].Rows[0]["errorMessage"].ToString()
                    : null,
            };

            if (!isTest && result.FatalError == null)
            {
                Refresh();
                Recalculate();
                OnObjectDeleted(this);
            }
            return result;
        }

        /// <summary>Колонки таблиц результата активации — общие для десктопа и веба.</summary>
        public static class ActivationColumns
        {
            public static Entity.Attribute[] Issues() => new[]
            {
                new Entity.Attribute("radiostationName", "Радиостанция", "nvarchar"),
                new Entity.Attribute("groupName", "Группа", "nvarchar"),
                new Entity.Attribute("name", "Ролик/Программа", "nvarchar"),
                new Entity.Attribute("advertTypeName", "Предмет рекламы", "nvarchar"),
                new Entity.Attribute("issueDate", "Дата", "datetime"),
                new Entity.Attribute("duration", "Пр-ть", "nvarchar"),
                new Entity.Attribute("issuePosition", "Порядок", "nvarchar"),
                new Entity.Attribute("statusDescription", "Статус", "nvarchar"),
            };

            public static Entity.Attribute[] Transferred() => new[]
            {
                new Entity.Attribute("radiostationName", "Радиостанция", "nvarchar"),
                new Entity.Attribute("groupName", "Группа", "nvarchar"),
                new Entity.Attribute("name", "Ролик/Программа", "nvarchar"),
                new Entity.Attribute("advertTypeName", "Предмет рекламы", "nvarchar"),
                new Entity.Attribute("oldIssueDate", "Дата (исходная)", "datetime"),
                new Entity.Attribute("issueDate", "Дата (новая)", "datetime"),
                new Entity.Attribute("duration", "Пр-ть", "nvarchar"),
                new Entity.Attribute("issuePosition", "Порядок", "nvarchar"),
                new Entity.Attribute("statusDescription", "Статус", "nvarchar"),
            };
        }

        public static ActionOnMassmedia GetActionById(int actionId)
		{
			ActionOnMassmedia action = new ActionOnMassmedia(actionId);
			action.Refresh();
			return action;
		}

        // DisplayData(ListBox) переехал в ActionOnMassmedia.WinForms.cs.

        public DataTable Issues
        {
			get
			{
				Dictionary<string, object> procParameters = new Dictionary<string, object>
				{
					[ParamNames.ActionId] = ActionId,
				};
				
				return DataAccessor.LoadDataSet("ActionIssues", procParameters).Tables[0];
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using FogSoft.WinForm;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.DataAccess;

namespace Merlin.Classes
{
	internal abstract partial class Issue : CampaignPart
	{
		internal struct ParamNames
		{
			public const string IssueId = "issueID";
			public const string TariffId = "tariffID";
			public const string TariffPrice = "tariffPrice";
			public const string IssueDate = "issueDate";
			public const string PositionId = "positionId";
            public const string PositionName = "issuePosition";
            public const string ModuleIssueId = "moduleIssueID";
            public const string PackModuleIssueID = "packModuleIssueID";
        }

		internal struct ActionNames
		{
			public const string SetFirst = "SetFirst";
			public const string SetSecond = "SetSecond";
			public const string SetLast = "SetLast";
			public const string SetUnknow = "SetUnknow";
		}

		protected Issue(Entity entity) : base(entity)
		{
		}

		protected Issue(Entity entity, DataRow row) : base(entity, row)
		{
		}

		protected int TariffId
		{
			get { return Int32.Parse(this[Tariff.ParamNames.TariffId].ToString()); }
		}

		internal decimal TariffPrice
		{
			set { this[ParamNames.TariffPrice] = value; }
		}

		// DoAction/UpdatePosition переехали в Issue.WinForms.cs (UpdatePosition
		// использует Application.DoEvents в catch-ветке).

		public RollerPositions Position
		{
			get { return (RollerPositions)Enum.Parse(typeof(RollerPositions), this[ParamNames.PositionId].ToString()); }
		}


		public void SetPosition(RollerPositions pos)
		{
            this[ParamNames.PositionId] = pos;
            // Старая IssueIUD (до Deploy/26) без @windowID брала исходное окно выпуска и писала его в
            // actualWindowID: выпуск, перенесённый трафик-менеджером, молча возвращался в исходное окно.
            // С Deploy/26 она сама берёт фактическое окно; явная передача окна нужна, пока на какой-то
            // базе стоит старая процедура. Позиция меняется там, где выпуск стоит сейчас. Окно читается из базы перед записью:
            // строка списка могла устареть (выпуск перенесли уже после её загрузки). Строки выпусков
            // роликов (WindowIssuesRetrieve, IssuesByDate) несут i.*, у выпусков модулей и пакетов
            // actualWindowID нет — им окно не нужно.
            if (parameters.ContainsKey(ActualWindowIdParam) && parameters.ContainsKey(ParamNames.IssueId))
            {
                DataRow fresh = LoadRow(Convert.ToInt32(this[ParamNames.IssueId]));
                object windowId = fresh != null ? fresh[ActualWindowIdParam] : parameters[ActualWindowIdParam];
                if (windowId != DBNull.Value)
                    this[TariffWindow.ParamNames.WindowId] = windowId;
            }
            Update();
        }

        internal const string ActualWindowIdParam = "actualWindowID";

        /// <summary>Строка выпуска из базы (IssuesByDate @issueId: i.*); null — выпуска нет.</summary>
        internal static DataRow LoadRow(int issueId)
        {
            Dictionary<string, object> procParameters = DataAccessor.CreateParametersDictionary();
            procParameters[ParamNames.IssueId] = issueId;
            DataSet ds = DataAccessor.LoadDataSet("IssuesByDate", procParameters);
            return ds.Tables.Count > 0 && ds.Tables[0].Rows.Count > 0 ? ds.Tables[0].Rows[0] : null;
        }

		public override bool IsActionHidden(string actionName, ViewType type)
		{
			if (!ActionOnMassmedia.CheckLoggedUserRight(actionName, Campaign.Action))
				return true;

			return base.IsActionHidden(actionName, type);
		}

		public override bool IsActionEnabled(string actionName, ViewType type)
		{
			if (!ActionOnMassmedia.CheckLoggedUserRight(actionName, Campaign.Action))
				return false;

			if (string.Compare(actionName, ActionNames.SetFirst) == 0)
				return base.IsActionEnabled(actionName, type) && (Position != RollerPositions.First && Position != RollerPositions.FirstTransferred);
			else if (string.Compare(actionName, ActionNames.SetSecond) == 0)
				return base.IsActionEnabled(actionName, type) && (Position != RollerPositions.Second && Position != RollerPositions.SecondTransferred);
			else if (string.Compare(actionName, ActionNames.SetLast) == 0)
				return base.IsActionEnabled(actionName, type) && (Position != RollerPositions.Last && Position != RollerPositions.LastTransferred);
			else if (string.Compare(actionName, ActionNames.SetUnknow) == 0)
				return base.IsActionEnabled(actionName, type) && (Position != RollerPositions.Undefined);
			return base.IsActionEnabled(actionName, type);
		}

		public abstract DateTime IssueDate { get; }

		public const int AttributeSelectorShort = 1;
		public const int AttributeSelectorFull = 2;

        public static List<KeyValuePair<int, string>> GetRollerPositionItems()
        {
            return new List<KeyValuePair<int, string>>
            {
                new KeyValuePair<int, string>((int)RollerPositions.Undefined, Tr.T("Не определен")),
                new KeyValuePair<int, string>((int)RollerPositions.First, Tr.T("Первый")),
                new KeyValuePair<int, string>((int)RollerPositions.Second, Tr.T("Второй")),
                new KeyValuePair<int, string>((int)RollerPositions.Last, Tr.T("Последний")),
            };
        }

        public static string GetPositionDisplayName(RollerPositions position)
        {
            switch (position)
            {
                case RollerPositions.First:
                case RollerPositions.FirstTransferred:
                    return Tr.T("Первый");
                case RollerPositions.Second:
                case RollerPositions.SecondTransferred:
                    return Tr.T("Второй");
                case RollerPositions.Last:
                case RollerPositions.LastTransferred:
                    return Tr.T("Последний");
                default:
                    return Tr.T("Не опеределен");
            }
        }

        /// <summary>
        /// «Изменить позиционирование» в выделенных окнах сетки (десктоп и веб): пункты и подписи — как у одиночных
        /// «Сделать первым» … «Убрать порядок» выпуска (iEntityAction SetFirst…SetUnknow).
        /// </summary>
        public static IReadOnlyList<KeyValuePair<RollerPositions, string>> PositionCommands() => new List<KeyValuePair<RollerPositions, string>>
        {
            new KeyValuePair<RollerPositions, string>(RollerPositions.First, Tr.T("Сделать первым")),
            new KeyValuePair<RollerPositions, string>(RollerPositions.Second, Tr.T("Сделать вторым")),
            new KeyValuePair<RollerPositions, string>(RollerPositions.Last, Tr.T("Сделать последним")),
            new KeyValuePair<RollerPositions, string>(RollerPositions.Undefined, Tr.T("Убрать порядок")),
        };

        /// <summary>
        /// Позиция выпуска уже <paramref name="position"/> — менять нечего. Позиция «до переноса» считается той же, как у
        /// одиночных «Сделать первым» … (IsActionEnabled выше гасит их по тому же правилу).
        /// </summary>
        public static bool HasPosition(int current, RollerPositions position)
        {
            switch (position)
            {
                case RollerPositions.First:
                    return current == (int)RollerPositions.First || current == (int)RollerPositions.FirstTransferred;
                case RollerPositions.Second:
                    return current == (int)RollerPositions.Second || current == (int)RollerPositions.SecondTransferred;
                case RollerPositions.Last:
                    return current == (int)RollerPositions.Last || current == (int)RollerPositions.LastTransferred;
                default:
                    return current == (int)position;
            }
        }

        private const string PositionErrorForTheSameAction = "PositionErrorForTheSameAction";

        /// <summary>
        /// Позиция выпуска ролика (IssueIUD UpdateItem) по свежей строке <see cref="LoadRow"/>; причина отказа или null. Отказы
        /// процедуры (прошлое, дедлайн, запрет позиции у типов 4/5…) приходят исключением. Две проверки, которых у UpdateItem
        /// нет: окно выхода без тарифа и та же позиция у другого выпуска этой акции в окне (условие AddItem). Общая для
        /// «Изменить позиционирование» веба (CampaignPositionChange) и смены позиции в выделенных окнах (десктоп и веб).
        /// UpdateItem уменьшает счётчики окна до своих проверок: в общей транзакции звать только шагом с точкой сохранения.
        /// </summary>
        internal static string WritePosition(int actionId, DataRow row, int position)
        {
            // IssueIUD берёт наценки через INNER JOIN Tariff окна выхода: у окна без тарифа цена выпуска стала бы 0.
            if (row[Tariff.ParamNames.TariffId] == DBNull.Value)
                return Tr.T("У окна выхода нет тарифа: позиция не меняется, иначе цена выпуска станет нулевой.");
            int issueId = Convert.ToInt32(row[ParamNames.IssueId]);
            int windowId = Convert.ToInt32(row[ActualWindowIdParam]);
            if (position != 0 && TariffWindowWithRollerIssues.LoadIssues(true, windowId).Rows.Cast<DataRow>().Any(r =>
                    Convert.ToInt32(r[ParamNames.IssueId]) != issueId
                    && Convert.ToInt32(r[Action.ParamNames.ActionId]) == actionId
                    && Convert.ToInt32(r[ParamNames.PositionId]) == position))
                return MessageAccessor.GetMessage(PositionErrorForTheSameAction) ?? PositionErrorForTheSameAction;

            ((Issue)EntityManager.GetEntity((int)Entities.Issue).CreateObject(row)).SetPosition((RollerPositions)position);
            return null;
        }

        /// <summary>То же по номеру выпуска: строка читается заново; выпуска нет — отказ.</summary>
        internal static string WritePosition(int actionId, int issueId, RollerPositions position)
        {
            DataRow row = LoadRow(issueId);
            return row == null ? Tr.T("Выпуска уже нет.") : WritePosition(actionId, row, (int)position);
        }
    }
}

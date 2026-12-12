using System;
using System.Collections.Generic;
using System.Data;
using FogSoft.WinForm;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.DataAccess;

namespace Merlin.Classes
{
	// UI-часть (DoAction, PrintOnAirInquire) — в CampaignOnSingleMassmedia.WinForms.cs.
	// PrintOnAirInquire перенесён целиком: генерация отчёта — отдельная область
	// (docs/tasks/web-migration.md, этап 4), не диалоговый паттерн этого документа.
	// Конвенция — docs/tasks/web-migration-dialogs.md.
	partial class CampaignOnSingleMassmedia : Campaign
	{
		public CampaignOnSingleMassmedia() : base()
		{
		}

		public CampaignOnSingleMassmedia(int campaignID) : base(campaignID)
		{
		}

		public CampaignOnSingleMassmedia(DataRow row) : base(row)
		{
        }

        public enum CampaignParts
		{
			ProgramPart = 1,
			RollerPart = 2
		}

		private Massmedia _massmedia;

		public override DataTable GetContent()
		{
            if(entity.Id == (int)Entities.SponsorCampaign)
            //if(ChildEntity.Id == (int)Entities.ProgramPart || ChildEntity.Id == (int)Entities.CampaignPart || ChildEntity.Id == (int)Entities.RollerPart)
				return GetSponsorCampaignParts();
			return base.GetContent();
		}

		public Massmedia Massmedia
		{
			get
			{
				if(!parameters.ContainsKey(ParamNames.MassmediaId))
					Refresh(InterfaceObjects.SimpleJournal);
				if(_massmedia == null)
					_massmedia = Massmedia.GetMassmediaByID(int.Parse(this[ParamNames.MassmediaId].ToString()));
				return _massmedia;
			}
		}

		private int MassmediaId
		{
			get { return int.Parse(this[ParamNames.MassmediaId].ToString()); }
		}

		public string MassmediaName
		{
			get { return this[ParamNames.MassmediaName].ToString(); }
		}

		public string MassmediaNameWithGroup
		{
			get { return string.Format("{0} ({1})", MassmediaName, this[ParamNames.GroupName]); }
		}

		// DoAction и PrintOnAirInquire переехали в CampaignOnSingleMassmedia.WinForms.cs.

		private DataTable GetSponsorCampaignParts()
		{
			ChildEntity = EntityManager.GetEntity((int)Entities.CampaignPart);
			DataTable dt = new DataTable(Constants.TableNames.Data);
			dt.Columns.Add(Constants.Parameters.Id, Type.GetType("System.Int32"));
			dt.Columns.Add(Constants.Parameters.Name, Type.GetType("System.String"));
			dt.Columns.Add(ParamNames.CampaignId, Type.GetType("System.Int32"));
			dt.Columns.Add(Massmedia.ParamNames.MassmediaId, Type.GetType("System.Int32"));
            dt.Columns.Add(Classes.Action.ParamNames.DeleteDate, Type.GetType("System.DateTime"));
            dt.Columns.Add(Constants.ParamNames.EntityId, Type.GetType("System.Int32"));

            object[] rowVals = new object[dt.Columns.Count];
			rowVals[0] = CampaignParts.ProgramPart;
			rowVals[1] = Tr.T("Программы для спонсоров");
			rowVals[2] = this[ParamNames.CampaignId];
			rowVals[3] = MassmediaId;
            rowVals[4] = Action.DeleteDate;
            rowVals[5] = (int)Entities.ProgramPart;
            dt.Rows.Add(rowVals);

			rowVals[0] = CampaignParts.RollerPart;
			rowVals[1] = Tr.T("Рекламные ролики");
			rowVals[2] = this[ParamNames.CampaignId];
			rowVals[3] = MassmediaId;
            rowVals[4] = Action.DeleteDate;
            rowVals[5] = (int)Entities.RollerPart;
            dt.Rows.Add(rowVals);

			return dt;
		}

        public override bool IsActionEnabled(string actionName, ViewType type)
        {
            // Эфирная справка — только у подтверждённой акции и только при праве группы/пользователя (Deploy/111).
            if (actionName == ActionNames.PrintOnAirInquire && !Action.IsConfirmed)
                return false;
            return base.IsActionEnabled(actionName, type);
        }


        public DataTable Days(PresentationObject roller)
        {
            Dictionary<string, object> procParameters = DataAccessor.CreateParametersDictionary();
            procParameters.Add(ParamNames.CampaignId, CampaignId);
            procParameters.Add(ParamNames.CampaignTypeId, (int)CampaignType);
            procParameters.Add(Roller.ParamNames.RollerId, roller.IDs[0]);

            return DataAccessor.LoadDataSet("RollerSubstitutionPassport", procParameters).Tables[2].Copy();
        }

        public List<PresentationObject> GetIssuesForDate(DateTime date)
        {
            Dictionary<string, object> procParameters = DataAccessor.CreateParametersDictionary();
            procParameters.Add(ParamNames.CampaignId, CampaignId);
            procParameters.Add(Issue.ParamNames.IssueDate, date.Date);
            procParameters.Add(Massmedia.ParamNames.MassmediaId, MassmediaId);

            List<PresentationObject> issues = new List<PresentationObject>();
            foreach (DataRow row in DataAccessor.LoadDataSet("IssuesByDate", procParameters).Tables[0].Rows)
            {
                if ((DateTime)row[Issue.ParamNames.IssueDate] == date)
                    issues.Add(new RollerIssue(row));
            }

            return issues;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Data;
using System.Windows.Forms;
using FogSoft.WinForm;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.DataAccess;
using FogSoft.WinForm.Forms;
using Merlin.Forms;
using Merlin.Reports;

namespace Merlin.Classes
{
	// UI-часть CampaignOnSingleMassmedia. Дословный перенос, логика не менялась.
	// Конвенция — docs/tasks/web-migration-dialogs.md.
	partial class CampaignOnSingleMassmedia
	{
		public override void DoAction(string actionName, IWin32Window owner, InterfaceObjects interfaceObject)
		{
			if (actionName == ActionNames.PrintOnAirInquire)
				PrintOnAirInquire((Form)owner);
			else if (actionName == Constants.Actions.ChangePositions)
				ChangePositions((Form)owner);
			else
				base.DoAction(actionName, owner, interfaceObject);
		}

		public override void PrintOnAirInquire(Form owner)
		{
			try
			{
				Refresh();
				Application.DoEvents();
				owner.Cursor = Cursors.WaitCursor;

				Dictionary<string, object> procParameters = new Dictionary<string, object>(StringComparer.CurrentCultureIgnoreCase);
				procParameters[ParamNames.CampaignId] = CampaignId;
				DataSet ds = DataAccessor.LoadDataSet("sl_Months", procParameters);

				Dictionary<object, object> dMonthsToShow = new Dictionary<object, object>();
				Dictionary<object, object> dMonths = new Dictionary<object, object>();

				foreach (DataRow row in ds.Tables[0].Rows)
				{
					int month = ParseHelper.ParseToInt32(row["MonthDate"].ToString(), -1);
					int year = ParseHelper.ParseToInt32(row["MonthYear"].ToString(), -1);
					if (month >= 0 && year >= 0)
					{
						DateTime date = new DateTime(year, month, 1);
						dMonthsToShow.Add(date, date.ToString("MMMM yyy"));
						dMonths.Add(date, date);
					}
				}

				if (dMonthsToShow.Count == 0)
				{
					UserMessage.ShowInformation("Невозможно распечатать эфирную справку, потому что период не закрыт трафик-менеджером.");
					return;
				}

				FrmMonths f = new FrmMonths(dMonthsToShow);
				if (f.ShowDialog(owner) == DialogResult.Cancel) return;

				var batch = new OnAirInquireBatch();
				foreach (object dm in f.CheckedItems.Keys)
					AddOnAirInquireReports((DateTime)dMonths[dm], f.IsOptionChecked, batch);
				batch.Show();
			}
			finally
			{
				owner.Cursor = Cursors.Default;
			}
		}

		internal override void AddOnAirInquireReports(DateTime month, bool showPrice, OnAirInquireBatch batch)
		{
			DataSet rs = GetOnAirInquireReport(MassmediaId, CampaignId, month, month.AddMonths(1).AddDays(-1));
			OnAirInquireReport report = new OnAirInquireReport(this, Agency, rs, showPrice, Massmedia, month);
			// Месяц в имени: иначе справки за разные месяцы при сохранении затирают друг друга.
			string fileName = string.Format("{0} для {1} {2} к акции {3} для {4}",
				"Эфирная справка",
				Massmedia.Name,
				month.ToString("MMMM yyyy"),
				ActionId,
				Action.FirmName);
			batch.Add(report, this, fileName, ".rtf");
		}
	}
}

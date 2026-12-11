using System;
using System.Collections.Generic;
using System.Data;
using System.Windows.Forms;
using FogSoft.WinForm;
using FogSoft.WinForm.Classes;
using Merlin.Classes;

namespace Merlin.Forms
{
	// Массовая смена рекламного агентства для акции: отмечаем галочками кампании акции и
	// выбираем агентство из подходящих всем отмеченным (ActionOnMassmedia.AgencyMassCandidates:
	// админу и бухгалтеру — все, остальным — общие для станций отмеченных кампаний). Применение —
	// ActionOnMassmedia.ApplyAgencyChangeMass (по одной кампании через CampaignIUD, best-effort
	// + журнал ошибок).
	internal partial class ChangeAgencyMassForm : Form
	{
		private readonly ActionOnMassmedia _action;
		private ActionOnMassmedia.AgencyMassCandidates _candidates;

		public ChangeAgencyMassForm()
		{
			InitializeComponent();
		}

		public ChangeAgencyMassForm(ActionOnMassmedia action) : this()
		{
			_action = action;
		}

		public int SelectedAgencyId { get; private set; }

		public IList<PresentationObject> SelectedCampaigns { get; private set; }

		protected override void OnLoad(EventArgs e)
		{
			try
			{
				base.OnLoad(e);

				_candidates = new ActionOnMassmedia.AgencyMassCandidates();
				lookUpAgency.ColumnWithID = Agency.ParamNames.AgencyId;

				grdCampaigns.Entity = ActionOnMassmedia.CampaignListEntity(ActionOnMassmedia.AgencyMassListSelector);
				grdCampaigns.DataSource = _action.Campaigns().DefaultView;

				RefreshAgencies();
			}
			catch (Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
		}

		private void lookUpAgency_SelectedItemChanged(object sender, EventArgs e)
		{
			UpdateOkEnabled();
		}

		private void grdCampaigns_ObjectChecked(PresentationObject presentationObject, bool state)
		{
			try
			{
				RefreshAgencies();
			}
			catch (Exception ex)
			{
				ErrorManager.PublishError(ex);
			}
		}

		/// <summary>
		/// Список агентств — под отмеченные кампании. Выбранное агентство остаётся, если оно
		/// есть в новом списке; иначе выбор снимается (первое агентство само не выбирается).
		/// </summary>
		private void RefreshAgencies()
		{
			object selected = lookUpAgency.SelectedValue;
			DataTable agencies;
			Cursor.Current = Cursors.WaitCursor;   // кандидаты новой кампании читаются из базы
			try
			{
				agencies = _candidates.For(grdCampaigns.Added2Checked);
			}
			finally
			{
				Cursor.Current = Cursors.Default;
			}

			lookUpAgency.DataSource = agencies.DefaultView;
			bool keep = false;
			if (selected != null && selected != DBNull.Value)
				foreach (DataRow row in agencies.Rows)
					if (row[Agency.ParamNames.AgencyId].Equals(selected))
						keep = true;
			if (keep)
				lookUpAgency.SelectedValue = selected;
			else
				lookUpAgency.SelectedIndex = -1;

			labelNoCommonAgency.Visible = grdCampaigns.Added2Checked.Count > 0 && agencies.Rows.Count == 0;
			UpdateOkEnabled();
		}

		private void UpdateOkEnabled()
		{
			object agency = lookUpAgency.SelectedValue;
			btnOk.Enabled = agency != null && agency != DBNull.Value && grdCampaigns.Added2Checked.Count > 0;
		}

		private void btnOk_Click(object sender, EventArgs e)
		{
			try
			{
				SelectedAgencyId = Convert.ToInt32(lookUpAgency.SelectedValue);
				SelectedCampaigns = new List<PresentationObject>(grdCampaigns.Added2Checked);
			}
			catch (Exception ex)
			{
				DialogResult = DialogResult.None;
				ErrorManager.PublishError(ex);
			}
		}
	}
}

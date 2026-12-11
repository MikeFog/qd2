using System;
using System.Collections.Generic;
using System.Data;
using System.Windows.Forms;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.Controls;
using Merlin.Classes;
using Action = Merlin.Classes.Action;

namespace Merlin.Forms
{
	public partial class PaymentCandidatesForm : Form
	{
		private readonly Dictionary<PresentationObject, decimal> dicWithDistributedMoney;
		private readonly Payment payment;
		private decimal freeMoney;

		public PaymentCandidatesForm()
		{
			InitializeComponent();
		}

		public PaymentCandidatesForm(Payment payment, Entity entity, DataTable dataSource, string caption)
			: this()
		{
			this.payment = payment;
			Text = caption;
			lblSumma.Text = payment.Summa.ToString("c");
			lblRest.Text = (payment.Summa - payment.Consumed).ToString("c");
			freeMoney = payment.Summa - payment.Consumed;
			dicWithDistributedMoney = new Dictionary<PresentationObject, decimal>(dataSource.Rows.Count);

			grdCandidates.ShowMultiselectColumn = false;
			grdCandidates.Entity = entity;
			grdCandidates.DataSource = dataSource.DefaultView;
		}

		private void grdCandidates_ObjectChecked(PresentationObject presentationObject, bool state)
		{
			decimal d = decimal.Parse(presentationObject["finalPrice"].ToString()) -
			            decimal.Parse(presentationObject["paidUp"].ToString());
			decimal distributedMoney = 0;

			if (state)
			{
				if (d <= freeMoney)
					distributedMoney = d;
				else
					distributedMoney = freeMoney;
				// Акции ничего не достаётся (остаток распределён) — отметку не принимаем, как в вебе:
				// иначе по «ОК» записалась бы оплата в 0 ₽. Снимаем после события: грид ещё внутри CommitEdit.
				if (distributedMoney <= 0)
				{
					int actionId = Convert.ToInt32(presentationObject[Action.ParamNames.ActionId]);
					BeginInvoke((MethodInvoker)(() => Uncheck(actionId)));
					return;
				}
				freeMoney -= distributedMoney;
				dicWithDistributedMoney[presentationObject] = distributedMoney;
			}
			else if (dicWithDistributedMoney.TryGetValue(presentationObject, out distributedMoney))
			{
				// Снятая отказом отметка в словарь не попадала — остаток не меняется.
				dicWithDistributedMoney.Remove(presentationObject);
				freeMoney += distributedMoney;
			}
			lblRest.Text = freeMoney.ToString("c");
		}

		/// <summary>
		/// Снять отметку акции так же, как «отметить все» в SmartGrid (MultiSelectCheckAll): через
		/// значение ячейки. Грид сам уберёт объект из Added2Checked и поднимет ObjectChecked(false).
		/// </summary>
		private void Uncheck(int actionId)
		{
			DataGridView grid = grdCandidates.InternalGrid;
			DataGridViewColumn checkColumn = null;
			foreach (DataGridViewColumn column in grid.Columns)
				if (column.DataPropertyName == SmartGrid.COL_IsSelected)
					checkColumn = column;
			if (checkColumn == null)
				return;

			foreach (DataGridViewRow row in grid.Rows)
			{
				DataRowView rowView = row.DataBoundItem as DataRowView;
				if (rowView == null || Convert.ToInt32(rowView[Action.ParamNames.ActionId]) != actionId)
					continue;
				DataGridViewCell cell = row.Cells[checkColumn.Index];
				if (ParseHelper.GetBooleanFromObject(cell.Value, false))
				{
					cell.Value = false;
					grid.RefreshEdit();
				}
				return;
			}
		}

		private void btnOk_Click(object sender, EventArgs e)
		{
			try
			{
				Application.DoEvents();
				Cursor.Current = Cursors.WaitCursor;

				List<KeyValuePair<int, decimal>> sums = new List<KeyValuePair<int, decimal>>();
				foreach (PresentationObject presentationObject in grdCandidates.Added2Checked)
				{
					// Привязку на 0 ₽ не пишем, даже если отметка почему-то осталась.
					decimal summa;
					if (!dicWithDistributedMoney.TryGetValue(presentationObject, out summa) || summa <= 0)
						continue;
					sums.Add(new KeyValuePair<int, decimal>(
						Convert.ToInt32(presentationObject[Action.ParamNames.ActionId]), summa));
				}
				payment.PayActions(sums);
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
	}
}
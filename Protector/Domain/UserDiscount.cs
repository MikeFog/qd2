using System;
using System.Collections.Generic;
using System.Data;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.DataAccess;

namespace Protector.Domain
{
	/// <summary>
	/// Коэффициент пользователя (период и максимальный коэффициент). Здесь — часть без WinForms (общая с вебом, подключена
	/// в FogSoft.Core); карточка с userID из отбора журнала — в UserDiscount.WinForms.cs, только в Protector.
	/// </summary>
	public partial class UserDiscount : PresentationObject
	{
        public struct ParamNames
        {
            public const string StartDate = "startDate";
            public const string FinishDate = "finishDate";
            public const string MaxRatio = "maxRatio";
        }

        public UserDiscount(DataRow row)
			: base(EntityManager.GetEntity((int)Entities.UserDiscount), row)
		{
		}

		public UserDiscount()
			: base(EntityManager.GetEntity((int)Entities.UserDiscount))
		{
		}

		/// <summary>
		/// Один и тот же коэффициент на один период нескольким пользователям — по записи на каждого, как форма
		/// Protector «Установить пользовательский коэффициент» (<c>SetUsersDiscount</c>). В отличие от неё — одной
		/// транзакцией: отказ на одном пользователе не оставляет записанными остальных.
		/// </summary>
		public static void SetForUsers(IEnumerable<object> userIds, DateTime startDate, DateTime finishDate, decimal maxRatio)
		{
			DataAccessor.BeginTransaction();
			try
			{
				foreach (object userId in userIds)
				{
					UserDiscount discount = new UserDiscount();
					discount[User.ParamNames.UserID] = userId;
					discount[ParamNames.StartDate] = startDate.Date;
					discount[ParamNames.FinishDate] = finishDate.Date;
					discount[ParamNames.MaxRatio] = maxRatio;
					discount.IsNew = true;
					discount.Update();
				}
				DataAccessor.CommitTransaction();
			}
			catch
			{
				// UserDiscountIUD при сбое сам делает rollback, и тогда откатить уже нечего: ошибка отката заслонила бы
				// исходную, а показать надо её.
				try
				{
					DataAccessor.RollbackTransaction();
				}
				catch
				{
				}
				throw;
			}
		}
	}
}

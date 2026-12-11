using System.Data;
using FogSoft.WinForm.Classes;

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
	}
}

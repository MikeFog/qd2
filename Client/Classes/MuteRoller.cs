using System.Data;
using FogSoft.WinForm.Classes;

namespace Merlin.Classes
{
	internal class MuteRoller : PresentationObject
	{
		public struct ParamNames
		{
			public const string RollerId = "rollerID";
			public const string Duration = "duration";
		}

		public MuteRoller() : base(GetEntity())
		{
		}

		public MuteRoller(DataRow row) : base(GetEntity(), row)
		{
		}

		private MuteRoller(int duration, int firmId, int? advertTypeId, string name) : this()
		{
			this[ParamNames.Duration] = duration;
            this[Firm.ParamNames.FirmId] = firmId;
            if (advertTypeId.HasValue)
                this[AdvertType.ParamNames.AdvertTypeId] = advertTypeId.Value;
            if (name != null)
                this["rollerName"] = name;
            this["withShow"] = 1;
            isNew = false;
		}

		public int RollerID
		{
			get { return ParseHelper.GetInt32FromObject(this[ParamNames.RollerId], 0); }
		}

		/// <param name="name">Название (загрузка графика размещения); null — обычная пустышка «Ролик - чч:мм:сс».</param>
		public static Roller GetRoller(int duration, int firmId, int? advertTypeId, string name = null)
		{
			MuteRoller roller = new MuteRoller(duration, firmId, advertTypeId, name);
			roller.Refresh();
			Roller r = new Roller(roller.RollerID);
			return r;
		}

		public static Entity GetEntity()
		{
			return EntityManager.GetEntity((int) Entities.MuteRoller);
		}
	}
}
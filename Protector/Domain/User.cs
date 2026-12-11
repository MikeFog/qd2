using FogSoft.WinForm.Classes;
using System.Data;

namespace Protector.Domain
{
	class UserMassmedia : PresentationObject
	{
		public UserMassmedia(int massmediaID, int userID)
			: base(EntityManager.GetEntity((int)Entities.UserMassmedia))
		{
			parameters[User.ParamNames.UserID] = userID;
			parameters["massmediaID"] = massmediaID;
		}
	}

	class UserMassmediaAdd : PresentationObject
	{
		public UserMassmediaAdd(int massmediaID, int userID)
			: base(EntityManager.GetEntity((int)Entities.UserMassmediaAdd))
		{
			parameters[User.ParamNames.UserID] = userID;
			parameters["massmediaID"] = massmediaID;
		}
	}

	/// <summary>
	/// Пользователь. Здесь — часть без WinForms (общая с вебом, подключена в FogSoft.Core); формы, выбор прав и меню,
	/// проверка лицензии при создании — в User.WinForms.cs, только в Protector.
	/// </summary>
	public partial class User : ObjectContainer 
	{
		public struct ParamNames
		{
			public const string UserID = "userID";
			public const string MenuID = "menuID";
		}

		/// <summary>Сущности строк двух списков станций карточки (selector «Чужие» и «Свои»).</summary>
		private const string MassmediaWorkEntity = "massmediaInUser";
		private const string MassmediaAddEntity = "massmediaAddInUser";

		public User()
			: base(EntityManager.GetEntity((int)Entities.User))
		{
		}

		public User(DataRow row)
			: base(EntityManager.GetEntity((int)Entities.User), row)
		{
		}
		
		public User(Entity entity) : base(entity)
		{
		}

		public User(Entity entity, DataRow row) : base(entity, row)
		{
		}

		public int UserID
		{
			get { return ParseHelper.GetInt32FromObject(this[ParamNames.UserID], 0); }
		}

		/// <summary>
		/// Станции пользователя, отмеченные и снятые в карточке: «Чужие радиостанции» (massmediaInUser) — UserMassmedia,
		/// «Свои» (massmediaAddInUser) — UserMassmediaAdd, по строке на станцию. То же, что делает десктопная
		/// UserPassport.ApplyChanges после сохранения пользователя; веб зовёт этот метод сам сразу после Update(),
		/// когда у нового пользователя уже есть userID.
		/// </summary>
		public override void SubmitChildrenChanges()
		{
			foreach (ChildrenChanges changes in childrenChangesList)
			{
				bool add = string.Equals(changes.Entity.CodeName, MassmediaAddEntity, System.StringComparison.OrdinalIgnoreCase);
				if (!add && !string.Equals(changes.Entity.CodeName, MassmediaWorkEntity, System.StringComparison.OrdinalIgnoreCase))
					continue;

				foreach (PresentationObject po in changes.AddedObjects)
					CreateMassmediaLink(add, po).Update();
				foreach (PresentationObject po in changes.DeletedObjects)
					CreateMassmediaLink(add, po).Delete(true);
			}
			childrenChangesList.Clear();
		}

		private PresentationObject CreateMassmediaLink(bool add, PresentationObject massmedia)
		{
			int massmediaId = int.Parse(massmedia.IDs[0].ToString());
			return add
				? (PresentationObject)new UserMassmediaAdd(massmediaId, UserID)
				: new UserMassmedia(massmediaId, UserID);
		}
	}
}

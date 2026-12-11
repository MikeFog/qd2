using FogSoft.WinForm.Classes;
using System;
using System.Collections.Generic;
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
	/// Пользователь. Здесь — часть без WinForms (общая с вебом, подключена в FogSoft.Core); формы, выбор прав и меню —
	/// в User.WinForms.cs, только в Protector.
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

		/// <summary>Колонка «отмечено» в выдаче прав и пунктов меню пользователя (UserAdditionalRights / UserAdditionalMenus).</summary>
		public const string SelectedColumn = "isObjectSelected";

		/// <summary>Ключ действия сущности в выдаче прав и в записи личного права (UserAdditionalRightID).</summary>
		public const string EntityActionIdColumn = "entityActionID";

		/// <summary>
		/// Пункты меню пользователя: строка на пункт, который у него есть от групп или личной записью (у администратора —
		/// все). <see cref="SelectedColumn"/> — итог «доступен», <c>img</c> = <c>tick.png</c>, если есть личная запись
		/// (разрешение или запрет), иначе <c>tick_circle.png</c>. Десктоп: EditUserAdditionalMenus.
		/// </summary>
		public DataTable LoadAdditionalMenus(string languageCode)
		{
			return EntityManager.GetEntity((int)Entities.UserAdditionalMenu).GetContent(Filter(ParamNames.UserID, UserID, "languageCode", languageCode));
		}

		/// <summary>
		/// Права пользователя: строка на каждое действие, которое можно раздавать. <see cref="SelectedColumn"/> — итог
		/// «разрешено», <c>isUserRight</c> — есть личная запись. Десктоп: EditUserAdditionalRights (GetContent сущности 210).
		/// </summary>
		public DataTable LoadAdditionalRights()
		{
			return EntityManager.GetEntity((int)Entities.UserAdditionalRight).GetContent(Filter(ParamNames.UserID, UserID));
		}

		/// <summary>
		/// Запись изменений пунктов меню: отмеченный — AddItem, снятый — DeleteItem процедуры UserAdditionalMenuIUD.
		/// Процедура сама решает, что писать: личное разрешение, если пункта нет от групп, или снятие личного запрета;
		/// при снятии — личный запрет, если пункт есть от групп. Сначала отмеченные, затем снятые, по одному вызову на
		/// пункт, без общей транзакции — как десктопный ProcessMenu.
		/// </summary>
		public void SaveAdditionalMenus(IEnumerable<object> addedMenuIds, IEnumerable<object> deletedMenuIds)
		{
			Entity entity = EntityManager.GetEntity((int)Entities.UserAdditionalMenu);
			foreach (object menuId in addedMenuIds)
				entity.CreateObject(Filter(ParamNames.UserID, UserID, ParamNames.MenuID, menuId)).Update();
			foreach (object menuId in deletedMenuIds)
				entity.CreateObject(Filter(ParamNames.UserID, UserID, ParamNames.MenuID, menuId)).Delete(true);
		}

		/// <summary>
		/// Запись изменений прав: то же, что <see cref="SaveAdditionalMenus"/>, процедурой UserAdditionalRightID
		/// (десктоп: ProcessGroupRights).
		/// </summary>
		public void SaveAdditionalRights(IEnumerable<object> addedActionIds, IEnumerable<object> deletedActionIds)
		{
			Entity entity = EntityManager.GetEntity((int)Entities.UserAdditionalRight);
			foreach (object actionId in addedActionIds)
				entity.CreateObject(Filter(ParamNames.UserID, UserID, EntityActionIdColumn, actionId)).Update();
			foreach (object actionId in deletedActionIds)
				entity.CreateObject(Filter(ParamNames.UserID, UserID, EntityActionIdColumn, actionId)).Delete(true);
		}

		/// <summary>Группы пользователя (журнал 223 «Удалить из группы»). Десктоп: ShowUserGroups.</summary>
		public DataTable LoadGroups()
		{
			return EntityManager.GetEntity((int)Entities.UserGroup).GetContent(Filter(ParamNames.UserID, UserID));
		}

		/// <summary>Коэффициенты пользователя (журнал 224). Десктоп: EditUserDiscount.</summary>
		public DataTable LoadDiscounts()
		{
			return EntityManager.GetEntity((int)Entities.UserDiscount).GetContent(Filter(ParamNames.UserID, UserID));
		}

		/// <summary>Новый коэффициент этого пользователя — для карточки (десктоп берёт userID из отбора журнала).</summary>
		public PresentationObject CreateDiscount()
		{
			var discount = new UserDiscount();
			discount[ParamNames.UserID] = UserID;
			return discount;
		}

		/// <summary>
		/// Все пункты меню, которые раздаются (не устаревшие и не общие — процедура MenuItems), одним списком с
		/// <c>parentID</c>, в порядке <c>position</c> внутри родителя. Десктоп строит то же дерево по сценарию
		/// «Пункты меню» (сущность 110 → 110), уровень за уровнем.
		/// </summary>
		public static DataTable LoadMenuTree()
		{
			Entity menu = EntityManager.GetEntity((int)Entities.MenuItem);
			DataTable all = null;
			var parents = new Queue<object>();
			parents.Enqueue(null);
			while (parents.Count > 0)
			{
				object parentId = parents.Dequeue();
				DataTable level = menu.GetContent(parentId == null ? Filter() : Filter(ParamNames.MenuID, parentId));
				if (all == null)
					all = level.Clone();
				foreach (DataRow row in level.Rows)
				{
					all.ImportRow(row);
					if (ParseHelper.GetBooleanFromObject(row["isHasChilds"], false))
						parents.Enqueue(row[ParamNames.MenuID]);
				}
			}
			return all;
		}

		internal static Dictionary<string, object> Filter(params object[] pairs)
		{
			var filter = new Dictionary<string, object>(StringComparer.InvariantCultureIgnoreCase);
			for (int i = 0; i < pairs.Length; i += 2)
				filter[(string)pairs[i]] = pairs[i + 1];
			return filter;
		}
	}
}

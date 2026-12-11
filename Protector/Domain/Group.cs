using System;
using System.Collections.Generic;
using System.Data;
using FogSoft.WinForm.Classes;

namespace Protector.Domain
{
	/// <summary>
	/// Группа пользователей. Здесь — часть без WinForms (общая с вебом, подключена в FogSoft.Core); меню действий с
	/// формами — в Group.WinForms.cs, только в Protector.
	/// </summary>
	public partial class Group : ObjectContainer
	{
		public struct ParamNames
		{
			public const string MenuID = "menuID";
			public const string GroupID = "groupID";
			public const string EntityActionID = "entityActionID";
		}

		#region Constructor -----------------------------------

		public Group() : base(EntityManager.GetEntity((int) Entities.Group))
		{
			base.ChildEntity = EntityManager.GetEntity((int) Entities.GroupMember);
		}

		public Group(DataRow row) : base(EntityManager.GetEntity((int) Entities.Group), row)
		{
			base.ChildEntity = EntityManager.GetEntity((int) Entities.GroupMember);
		}

		//public Group(Entity entity, DataRow row) : this(row) {}		

		#endregion

		public DataTable GetUsers() 
		{
            Entity oldChild = ChildEntity;
            ChildEntity = EntityManager.GetEntity((int)Entities.User);
			DataTable res = GetContent();
			ChildEntity = oldChild;
            return res;
		}

		/// <summary>Список справа — участники группы (сущность 109). Десктоп: ветка ShowGroupMembers в DoAction.</summary>
		public void ShowMembers()
		{
			ChildEntity = EntityManager.GetEntity((int)Entities.GroupMember);
		}

		/// <summary>Список справа — права группы (сущность 172, «Отобрать право»). Десктоп: ветка ShowGroupRights в DoAction.</summary>
		public void ShowRights()
		{
			ChildEntity = EntityManager.GetEntity((int)Entities.GroupRightsAssigned);
		}

		/// <summary>
		/// Новый пользователь для «Создать пользователя и добавить в группу»: ребёнок сущности 107 с groupID группы;
		/// UserIUD при создании сам включает его в группу. Десктоп: AssignNewUser (ChildEntity на время — пользователь).
		/// </summary>
		public PresentationObject CreateNewUser()
		{
			return WithChild(Entities.User, CreateNewChild);
		}

		/// <summary>Вторая половина «Создать пользователя…» после сохранения карточки — под той же сущностью, что десктоп.</summary>
		public void CompleteNewUser(PresentationObject user)
		{
			WithChild(Entities.User, () =>
			{
				CompleteNewChild(user);
				return user;
			});
		}

		/// <summary>«Добавить в группу существующего пользователя»: AddItem процедуры GroupMemberID. Десктоп: AssignExistingUser.</summary>
		public void AddExistingUser(object userId)
		{
			PresentationObject member = EntityManager.GetEntity((int)Entities.GroupMember)
				.CreateObject(User.Filter(User.ParamNames.UserID, userId, ParamNames.GroupID, GroupID));
			member.IsNew = true;
			member.Update();
		}

		/// <summary>Пункты меню, выданные группе: строка на пункт (GroupMenus). Десктоп: EditMenuAccess.</summary>
		public DataTable LoadMenus()
		{
			return ReadFresh(Entities.GroupMenu);
		}

		/// <summary>
		/// Запись изменений пунктов меню группы: отмеченный — UpdateItem, снятый — DeleteItem процедуры GroupMenuID. Сначала
		/// отмеченные, затем снятые, по одному вызову на пункт, без общей транзакции — как десктопный ProcessMenu.
		/// </summary>
		public void SaveMenus(IEnumerable<object> addedMenuIds, IEnumerable<object> deletedMenuIds)
		{
			Entity entity = EntityManager.GetEntity((int)Entities.GroupMenu);
			foreach (object menuId in addedMenuIds)
				entity.CreateObject(User.Filter(ParamNames.GroupID, GroupID, ParamNames.MenuID, menuId)).Update();
			foreach (object menuId in deletedMenuIds)
				entity.CreateObject(User.Filter(ParamNames.GroupID, GroupID, ParamNames.MenuID, menuId)).Delete(true);
		}

		/// <summary>
		/// Права группы: строка на каждое раздаваемое действие, <see cref="User.SelectedColumn"/> — выдано группе
		/// (GroupRights). Десктоп: EditGroupRights (GetContent сущности 112).
		/// </summary>
		public DataTable LoadRights()
		{
			return ReadFresh(Entities.GroupRight);
		}

		/// <summary>Запись изменений прав группы процедурой GroupRightID — то же, что <see cref="SaveMenus"/> (десктоп: ProcessGroupRights).</summary>
		public void SaveRights(IEnumerable<object> addedActionIds, IEnumerable<object> deletedActionIds)
		{
			Entity entity = EntityManager.GetEntity((int)Entities.GroupRight);
			foreach (object actionId in addedActionIds)
				entity.CreateObject(User.Filter(ParamNames.GroupID, GroupID, ParamNames.EntityActionID, actionId)).Update();
			foreach (object actionId in deletedActionIds)
				entity.CreateObject(User.Filter(ParamNames.GroupID, GroupID, ParamNames.EntityActionID, actionId)).Delete(true);
		}

		/// <summary>
		/// Список справа. У прав группы (сущность 172) названия сущности и действия — метаданные (iEntity.name,
		/// iEntityAction.alias), а не данные: в вебе они переводятся при выводе, как в окне прав (docs/tasks/web-i18n.md, §2).
		/// В десктопе переводчика нет, Tr.T возвращает текст как есть. Таблица может прийти из кэша контейнера уже
		/// переведённой, поэтому исходные названия сохраняются в служебных колонках и переводятся всегда от них.
		/// </summary>
		public override DataTable GetContent(Dictionary<string, object> filterValues, bool forceFilterUsage)
		{
			DataTable content = base.GetContent(filterValues, forceFilterUsage);
			if (ChildEntity == null || ChildEntity.Id != (int)Entities.GroupRightsAssigned)
				return content;

			if (!content.Columns.Contains(EntityNameSource))
			{
				content.Columns.Add(EntityNameSource, typeof(object));
				content.Columns.Add(ActionNameSource, typeof(object));
				foreach (DataRow row in content.Rows)
				{
					row[EntityNameSource] = row["entityName"];
					row[ActionNameSource] = row["ActionName"];
				}
			}

			foreach (DataRow row in content.Rows)
			{
				if (row[EntityNameSource] == DBNull.Value || row[ActionNameSource] == DBNull.Value)
					continue;
				row["entityName"] = Tr.T(row[EntityNameSource].ToString());
				row["ActionName"] = Tr.T(row[ActionNameSource].ToString());
				row["NAME"] = string.Format("{0} - {1}", row["entityName"], row["ActionName"]);
			}
			return content;
		}

		private const string EntityNameSource = "entityNameSource";
		private const string ActionNameSource = "ActionNameSource";

		private object GroupID => parameters[ParamNames.GroupID];

		/// <summary>
		/// Строки сущности по этой группе, всегда из базы. Кэш сущности (ObjectsIterator.GetContent) сверяет отбор по ссылке
		/// на значение, а <see cref="GroupID"/> — каждый раз тот же объект из параметров группы: без сброса второе открытие
		/// окна получило бы строки первого, и выданное после него осталось бы неотмеченным.
		/// </summary>
		private DataTable ReadFresh(Entities source)
		{
			Entity entity = EntityManager.GetEntity((int)source);
			entity.ClearCache();
			return entity.GetContent(User.Filter(ParamNames.GroupID, GroupID));
		}

		private T WithChild<T>(Entities child, Func<T> action)
		{
			Entity oldChild = ChildEntity;
			ChildEntity = EntityManager.GetEntity((int)child);
			try
			{
				return action();
			}
			finally
			{
				ChildEntity = oldChild;
			}
		}

		public override bool IsActionEnabled(string actionName, ViewType type)
		{
			if (string.Compare(actionName, "ShowGroupMembers") == 0)
				return ChildEntity.Id != (int) Entities.GroupMember;
			if (string.Compare(actionName, "ShowGroupRights") == 0)
				return ChildEntity.Id != (int) Entities.GroupRightsAssigned;
			return base.IsActionEnabled(actionName, type);
		}
	}
}
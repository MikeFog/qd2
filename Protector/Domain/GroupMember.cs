using System.Data;
using FogSoft.WinForm.Classes;

namespace Protector.Domain
{
	/// <summary>
	/// Пользователь в составе группы (строка списка группы). Здесь — часть без WinForms (общая с вебом, подключена в
	/// FogSoft.Core); вопрос «Удалить из группы» — в GroupMember.WinForms.cs, только в Protector.
	/// </summary>
	public partial class GroupMember : User
	{
		public GroupMember() : base(EntityManager.GetEntity((int)Entities.GroupMember)) { }
		public GroupMember(DataRow row) : base(EntityManager.GetEntity((int)Entities.GroupMember), row) { }
		public GroupMember(Entity entity, DataRow row) : base(entity, row) { }	
	}
}
using System.Windows.Forms;
using FogSoft.WinForm.Forms;

namespace Protector.Domain
{
	/// <summary>Десктопная (WinForms) часть члена группы: только в Protector, в веб-сборку не попадает.</summary>
	public partial class GroupMember
	{
		private const string DETACH_PROMPT = "Удалить пользователя '{0}' из состава группы?";

		public override void Detach()
		{
			if(UserMessage.ShowQuestion(string.Format(DETACH_PROMPT, Name)) == DialogResult.Yes)
				base.Detach(true);
		}
	}
}
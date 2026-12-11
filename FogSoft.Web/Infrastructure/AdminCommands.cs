using System.Data;
using FogSoft.Web.Components;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.DataAccess;
using Microsoft.AspNetCore.Components;
using ProtectorEntities = Protector.Domain.Entities;
using ProtectorUser = Protector.Domain.User;
using UserDiscount = Protector.Domain.UserDiscount;

namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Пункты администратора, которые выполняются на месте — окном поверх текущего экрана, без перехода
/// (<see cref="AdminScreens.IsCommand"/>): в Protector это пункты меню, открывающие модальную форму
/// (<c>FrmMain</c>, docs/tasks/web-protector.md, этап П.4).
///
/// Доступ — только администратору, проверка здесь, на сервере, а не только тем, что пункта нет в меню: две из четырёх
/// операций идут мимо сущностей (<c>AdminChangePassword</c>, <c>job_DeleteEmptyActions</c> — прямые вызовы процедур),
/// и <see cref="AdminScreens.EnsureAllowed"/> их не видит; в SQL проверки администратора нет.
///
/// Scoped — пользуется диалогами circuit.
/// </summary>
public sealed class AdminCommands
{
	/// <summary>
	/// Таймаут пересчёта остатков, с: как в Protector (<c>FrmMain.RecalculateWindows</c>) — пересчёт всех окон идёт
	/// десятки секунд, таймаут по умолчанию (30 с) его обрывал.
	/// </summary>
	private const int RecalculateTimeout = 600;

	private readonly DialogService _dialogs;
	private readonly BusyService _busy;
	private readonly PassportDialog _passports;

	public AdminCommands(DialogService dialogs, BusyService busy, PassportDialog passports)
	{
		_dialogs = dialogs;
		_busy = busy;
		_passports = passports;
	}

	/// <param name="codeName">Код пункта (<see cref="AdminScreens"/>).</param>
	/// <param name="caption">Подпись пункта — заголовок окна.</param>
	public async Task RunAsync(string codeName, string caption)
	{
		if (!AdminScreens.IsAdmin)
		{
			ErrorManager.Log.Warn(string.Format(
				"Отказано: пункт администратора не администратором. Пользователь: {0} (id {1}); пункт: {2}.", // i18n-ok: лог
				SecurityManager.LoggedUser?.LoginName, SecurityManager.LoggedUser?.Id, codeName));
			await ShowInfo(caption, Tr.T("Недостаточно прав: этот пункт доступен только администратору."));
			return;
		}

		try
		{
			if (string.Equals(codeName, AdminScreens.UsersDiscount, StringComparison.OrdinalIgnoreCase))
				await SetUsersDiscount(caption);
			else if (string.Equals(codeName, AdminScreens.AdminPassword, StringComparison.OrdinalIgnoreCase))
				await ChangeAdminPassword(caption);
			else if (string.Equals(codeName, AdminScreens.RecalculateWindows, StringComparison.OrdinalIgnoreCase))
				await RecalculateWindows(caption);
			else if (string.Equals(codeName, AdminScreens.SysParams, StringComparison.OrdinalIgnoreCase))
				await EditSysParams();
		}
		catch (Exception ex)
		{
			await ShowInfo(caption, ErrorPresenter.Describe(ex));
		}
	}

	/// <summary>
	/// «Установить пользовательский коэффициент» (<c>SetUsersDiscount</c>): активные пользователи галочками, период,
	/// коэффициент; запись — <see cref="UserDiscount.SetForUsers"/>. Отказ проверки или процедуры — текстом над
	/// формой, окно открывается снова с тем же вводом.
	/// </summary>
	private async Task SetUsersDiscount(string caption)
	{
		Entity users = EntityManager.GetEntity((int)ProtectorEntities.User);
		DataTable active = await _busy.RunAsync(() =>
		{
			// Кэш сущности при том же отборе отдаёт ту же таблицу (ObjectsIterator.GetContent): читаем заново, в копию.
			users.ClearCache();
			var filter = new Dictionary<string, object>(StringComparer.InvariantCultureIgnoreCase) { ["activeOnly"] = true };
			return users.GetContent(filter).Copy();
		});

		var model = new UsersDiscountForm.Model { UserEntity = users, Users = active, Start = DateTime.Today, Finish = DateTime.Today };
		RenderFragment body = builder =>
		{
			builder.OpenComponent<UsersDiscountForm>(0);
			builder.AddComponentParameter(1, nameof(UsersDiscountForm.Value), model);
			builder.CloseComponent();
		};

		while (true)
		{
			if (await _dialogs.ShowAsync(caption, body, okText: Tr.T("Установить"), wide: true) != DialogOutcome.Ok)
				return;

			model.Message = ValidateDiscount(model);
			if (model.Message != null)
				continue;

			List<object> ids = model.SelectedRows.Select(r => r[ProtectorUser.ParamNames.UserID]).ToList();
			try
			{
				// Два знака после запятой — как поле формы Protector (NumericUpDown, DecimalPlaces = 2): лишние знаки он округлял.
				decimal ratio = Math.Round(model.Ratio, 2);
				await _busy.RunAsync(() => UserDiscount.SetForUsers(ids, model.Start, model.Finish, ratio));
			}
			catch (Exception ex)
			{
				model.Message = ErrorPresenter.Describe(ex);
				continue;
			}

			await ShowInfo(caption, Tr.Format("Коэффициент установлен пользователям: {0}", ids.Count));
			return;
		}
	}

	private static string? ValidateDiscount(UsersDiscountForm.Model model)
	{
		// Тот же отказ, что даёт сама UserDiscountIUD (и карточка коэффициента пользователя): один случай — один текст.
		if (model.Finish.Date < model.Start.Date)
			return MessageAccessor.GetMessage("InvalidDiscountInterval");
		// Границы — как у поля коэффициента в Protector (NumericUpDown по умолчанию: от 0 до 100).
		if (model.Ratio < 0 || model.Ratio > 100)
			return Tr.T("Коэффициент должен быть от 0 до 100.");
		if (model.SelectedRows.Count == 0)
			return Tr.T("Выберите хотя бы одного пользователя.");
		return null;
	}

	/// <summary>
	/// «Сменить пароль пользователя 'admin'» (<c>ChangePasswordFrm</c>): пароль главного администратора (userID = 0) —
	/// тем же хэшем <see cref="SecurityManager.GetHash"/>, что проверяется при входе. В отличие от Protector пустой
	/// пароль не принимается.
	/// </summary>
	private async Task ChangeAdminPassword(string caption)
	{
		var model = new AdminPasswordForm.Model();
		RenderFragment body = builder =>
		{
			builder.OpenComponent<AdminPasswordForm>(0);
			builder.AddComponentParameter(1, nameof(AdminPasswordForm.Value), model);
			builder.CloseComponent();
		};

		try
		{
			while (true)
			{
				if (await _dialogs.ShowAsync(caption, body, okText: Tr.T("Сменить")) != DialogOutcome.Ok)
					return;

				if (model.Password.Length == 0)
				{
					model.Message = Tr.T("Введите новый пароль.");
					continue;
				}
				if (!string.Equals(model.Password, model.Confirm, StringComparison.Ordinal))
				{
					model.Message = MessageAccessor.GetMessage("ConfirmationPassword");
					continue;
				}

				byte[] hash = SecurityManager.GetHash(model.Password);
				try
				{
					await _busy.RunAsync(() => DataAccessor.ExecuteNonQuery("AdminChangePassword",
						new Dictionary<string, object> { ["password"] = hash }));
				}
				catch (Exception ex)
				{
					model.Message = ErrorPresenter.Describe(ex);
					continue;
				}

				ErrorManager.Log.Info(string.Format("Пароль пользователя 'admin' изменён. Изменил: {0} (id {1}).", // i18n-ok: лог
					SecurityManager.LoggedUser?.LoginName, SecurityManager.LoggedUser?.Id));
				await ShowInfo(caption, Tr.T("Пароль пользователя 'admin' изменён."));
				return;
			}
		}
		finally
		{
			// Пароль открытым текстом не держим дольше окна.
			model.Password = model.Confirm = "";
		}
	}

	/// <summary>
	/// «Пересчитать остатки в окнах» (<c>FrmMain.tsmiRecalculateTariffWindow_Click</c>): <c>job_DeleteEmptyActions</c>.
	/// Protector запускает сразу; здесь — после вопроса: процедура на время пересчёта берёт исключительную блокировку
	/// всей <c>TariffWindow</c> (размещение у всех ждёт) и попутно удаляет акции без кампаний и историю старше срока
	/// хранения (<c>DeleteHistory</c>).
	/// </summary>
	private async Task RecalculateWindows(string caption)
	{
		RenderFragment question = builder =>
		{
			builder.OpenElement(0, "p");
			builder.AddContent(1, Tr.T("Пересчитать остатки во всех рекламных окнах?"));
			builder.CloseElement();
			builder.OpenElement(2, "p");
			builder.AddContent(3, Tr.T("Пока идёт пересчёт, размещение рекламы у всех пользователей ждёт его окончания. Заодно удаляются акции без кампаний и история старше срока хранения из «Системных настроек»."));
			builder.CloseElement();
		};
		if (await _dialogs.ShowAsync(caption, question, okText: Tr.T("Пересчитать")) != DialogOutcome.Ok)
			return;

		var watch = System.Diagnostics.Stopwatch.StartNew();
		// Без клиентской транзакции: её ведёт сама процедура (XACT_ABORT, TRY/CATCH), как в Protector.
		await _busy.RunAsync(() => DataAccessor.ExecuteNonQuery("job_DeleteEmptyActions",
			new Dictionary<string, object>(), RecalculateTimeout, false));
		ErrorManager.Log.Info(string.Format("Остатки в окнах пересчитаны за {0:0.0} с. Запустил: {1} (id {2}).", // i18n-ok: лог
			watch.Elapsed.TotalSeconds, SecurityManager.LoggedUser?.LoginName, SecurityManager.LoggedUser?.Id));

		await ShowInfo(caption, MessageAccessor.GetMessage("TariffWindowsRecalculates"));
	}

	/// <summary>«Системные настройки» (<c>FrmMain.miSysParams_Click</c>): карточка сущности 214.</summary>
	private async Task EditSysParams()
	{
		var settings = new PresentationObject(EntityManager.GetEntity((int)ProtectorEntities.SysParam)) { IsNew = false };
		await _busy.RunAsync(() => settings.Refresh());
		await _passports.ShowAsync(settings, isNew: false);
	}

	private Task ShowInfo(string caption, string text) =>
		_dialogs.ShowAsync(caption, builder => builder.AddContent(0, text), okText: Tr.T("Ок"), showCancel: false);
}

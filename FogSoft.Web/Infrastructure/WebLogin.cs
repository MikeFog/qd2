using FogSoft.WinForm.Classes;
using log4net;

namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Вход пользователя: форма входа (Home) и автологин разработчика (MainLayout).
/// </summary>
public static class WebLogin
{
	private static readonly ILog Log = LogManager.GetLogger(typeof(WebLogin));

	/// <summary>
	/// Вход из формы: с задержкой после неверных паролей (<see cref="LoginThrottle"/>) и записью в лог, кто и
	/// откуда вошёл. <paramref name="wait"/> больше нуля — пароль не проверялся, нужно подождать.
	/// </summary>
	public static bool TryLogin(UserSession session, string login, string password,
		LoginThrottle throttle, ClientConnection connection, out TimeSpan wait)
	{
		string from = connection.Certificate.Length == 0
			? $"адрес {connection.Address}" // i18n-ok: лог
			: $"адрес {connection.Address}, сертификат {connection.Certificate}"; // i18n-ok: лог

		// Такой строкой можно обойти задержку (LoginThrottle.IsAcceptable): пароль не проверяется.
		if (!LoginThrottle.IsAcceptable(login))
		{
			wait = TimeSpan.Zero;
			Log.Warn($"Недопустимый логин: «{Printable(login)}», {from}");
			return false;
		}

		wait = throttle.Attempt(login, connection.Address);
		if (wait > TimeSpan.Zero)
			return false;

		if (!Login(session, login, password))
		{
			Log.Warn($"Неверный логин или пароль: «{Printable(login)}», {from}");
			return false;
		}

		throttle.Succeeded(login, connection.Address);
		Log.Info($"Вход: «{Printable(login)}», {from}");
		return true;
	}

	/// <summary>Возвращает false при неверном логине или пароле.</summary>
	private static bool Login(UserSession session, string login, string password)
	{
		SecurityManager.Login(login, password);
		if (SecurityManager.LoggedUser == null)
			return false;

		// Словарь процедур обязателен до первого DoAction и не грузится
		// лениво — см. CoreBootstrap. В десктопе это делает
		// SplashLogginForm после входа, здесь — мы.
		CoreBootstrap.EnsureDictionariesLoaded();
		session.Language = WebLanguage.Normalize(UserSettings.Load(WebLanguage.SettingName));
		return true;
	}

	// Логин вводит неизвестно кто: перевод строки в нём подделал бы запись лога.
	private static string Printable(string login) =>
		new(login.Take(64).Select(c => char.IsControl(c) ? ' ' : c).ToArray());

	/// <summary>
	/// Автологин для отладки — аналог TestMode в SplashLogginForm десктопа.
	/// Работает только в Development. Пароли — в user-secrets (профиль Windows,
	/// в репозиторий не попадают), задаются скриптом FogSoft.Web/dev-autologin.ps1:
	/// <c>DevAutoLogin:Passwords:&lt;логин&gt;</c> и <c>DevAutoLogin:User</c> — кто
	/// входит по умолчанию. Другого пользователя выбирает параметр адреса
	/// <c>?devuser=fog</c>: переход по адресу создаёт новый circuit, и автологин
	/// входит заново — так проверяются права не-администратора.
	/// </summary>
	public static void TryDevAutoLogin(UserSession session, IConfiguration configuration,
		IWebHostEnvironment environment, string? requestedLogin)
	{
		if (session.User != null || !environment.IsDevelopment())
			return;
		string? login = string.IsNullOrEmpty(requestedLogin) ? configuration["DevAutoLogin:User"] : requestedLogin;
		if (string.IsNullOrEmpty(login))
			return;
		string? password = configuration["DevAutoLogin:Passwords:" + login];
		if (string.IsNullOrEmpty(password))
			return;
		Login(session, login, password);
	}
}

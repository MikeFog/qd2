using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Откуда пришёл пользователь: адрес и, при входе по сертификату, чей это компьютер.
///
/// HttpContext внутри circuit недоступен, а пользователь HTTP-соединения туда приходит штатно — через
/// <see cref="AuthenticationStateProvider"/>. Поэтому сведения кладутся claims-ами в <c>HttpContext.User</c>.
/// Identity остаётся неаутентифицированной: входом в программу это не является (и антиподделочные токены
/// не меняются) — вход по-прежнему логин и пароль, см. <see cref="WebLogin"/>.
/// </summary>
public sealed record ClientConnection(string Address, string Certificate)
{
	private const string AddressClaim = "qd2:address";
	private const string CertificateClaim = "qd2:certificate";

	public static ClientConnection Unknown { get; } = new("", "");

	/// <summary>
	/// Первым в конвейере: при <paramref name="gate"/> запрос без принятого сертификата дальше не идёт.
	/// Kestrel проверяет сертификат при установке соединения; здесь — повторно на каждый запрос, чтобы отзыв
	/// действовал и на уже открытые соединения и чтобы адрес без HTTPS не оказался открытой дверью.
	/// Уже подключённую вкладку (WebSocket) отзыв не обрывает — только перезапуск службы.
	/// </summary>
	public static void Use(IApplicationBuilder app, ClientCertificateGate? gate) =>
		app.Use(async (context, next) =>
		{
			string certificate = "";
			if (gate != null)
			{
				var presented = context.Connection.ClientCertificate;
				string? owner = gate.Check(presented);
				if (owner == null)
				{
					context.Response.StatusCode = StatusCodes.Status403Forbidden;
					return;
				}
				certificate = $"{owner} [{presented!.Thumbprint}]";
			}

			context.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
			{
				new Claim(AddressClaim, context.Connection.RemoteIpAddress?.ToString() ?? ""),
				new Claim(CertificateClaim, certificate),
			}));
			await next(context);
		});

	public static async Task<ClientConnection> GetAsync(AuthenticationStateProvider provider)
	{
		ClaimsPrincipal user = (await provider.GetAuthenticationStateAsync()).User;
		return new ClientConnection(
			user.FindFirst(AddressClaim)?.Value ?? "",
			user.FindFirst(CertificateClaim)?.Value ?? "");
	}
}

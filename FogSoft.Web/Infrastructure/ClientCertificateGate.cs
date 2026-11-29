using System.Security.Cryptography.X509Certificates;
using log4net;

namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Настройки раздела <c>ClientCertificate</c> в appsettings.json: вход только с компьютеров, у которых есть
/// сертификат (docs/tasks/web-internet-access.md). По умолчанию выключено.
/// </summary>
public sealed class ClientCertificateOptions
{
	public const string Section = "ClientCertificate";

	public bool Required { get; set; }

	/// <summary>Открытая часть своего корневого сертификата (.cer). Относительный путь — от папки программы.</summary>
	public string RootCertificate { get; set; } = "";

	/// <summary>Список разрешённых: в строке отпечаток, после него через «;» — чей и какой компьютер.</summary>
	public string AllowedList { get; set; } = "";
}

/// <summary>
/// Решает, пускать ли сертификат: подписан своим корнем, действует по сроку, предназначен для входа
/// и его отпечаток есть в списке разрешённых.
///
/// Оба файла перечитываются, когда меняются: выдача и отзыв не требуют перезапуска службы (перезапуск
/// разлогинивает всех). Не читается корень или список — не пускается никто: молча открыть вход хуже простоя.
/// </summary>
public sealed class ClientCertificateGate
{
	private const string ClientAuthenticationOid = "1.3.6.1.5.5.7.3.2";

	private static readonly ILog Log = LogManager.GetLogger(typeof(ClientCertificateGate));

	private readonly string _rootPath;
	private readonly string _listPath;
	private readonly object _sync = new();

	private (DateTime Root, DateTime List) _stamp;
	private X509Certificate2? _root;
	private Dictionary<string, string> _allowed = new(StringComparer.OrdinalIgnoreCase);
	// Последний записанный отказ по отпечатку: проверка идёт на каждый запрос, лог не должен ею забиваться.
	private readonly Dictionary<string, DateTime> _reported = new(StringComparer.OrdinalIgnoreCase);

	public ClientCertificateGate(ClientCertificateOptions options, string baseFolder)
	{
		_rootPath = Resolve(options.RootCertificate, baseFolder);
		_listPath = Resolve(options.AllowedList, baseFolder);
	}

	/// <summary>Читает файлы сразу при запуске, чтобы ошибка настройки попала в лог до первого пользователя.</summary>
	public void CheckConfiguration()
	{
		lock (_sync)
		{
			if (Reload())
				Log.Info($"Вход по сертификату включён: разрешено сертификатов — {_allowed.Count} ({_listPath})");
		}
	}

	/// <summary><c>null</c> — сертификат не принят; иначе подпись из списка разрешённых (чей, какой компьютер).</summary>
	public string? Check(X509Certificate2? certificate)
	{
		if (certificate == null)
			return null;

		lock (_sync)
		{
			if (!Reload())
				return null;

			string thumbprint = certificate.Thumbprint;
			if (!_allowed.TryGetValue(thumbprint, out string? owner))
				return Refuse(certificate, "нет в списке разрешённых"); // i18n-ok: лог

			DateTime now = DateTime.Now;
			if (now < certificate.NotBefore || now > certificate.NotAfter)
				return Refuse(certificate, "срок действия не наступил или истёк"); // i18n-ok: лог

			using var chain = new X509Chain();
			chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
			chain.ChainPolicy.CustomTrustStore.Add(_root!);
			// Отзыв — удалением из списка; своего CRL у корня нет.
			chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
			chain.ChainPolicy.DisableCertificateDownloads = true;
			chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid(ClientAuthenticationOid));
			if (!chain.Build(certificate))
				return Refuse(certificate, "не подписан своим корнем: " // i18n-ok: лог
					+ string.Join(", ", chain.ChainStatus.Select(s => s.Status)));

			return owner;
		}
	}

	private bool Reload()
	{
		try
		{
			var root = new FileInfo(_rootPath);
			var list = new FileInfo(_listPath);
			if (!root.Exists)
				throw new FileNotFoundException("Нет корневого сертификата", _rootPath); // i18n-ok: лог
			if (!list.Exists)
				throw new FileNotFoundException("Нет списка разрешённых сертификатов", _listPath); // i18n-ok: лог

			var stamp = (root.LastWriteTimeUtc, list.LastWriteTimeUtc);
			if (_root != null && stamp == _stamp)
				return true;

			var allowed = ParseList(File.ReadAllLines(_listPath));
			var certificate = X509CertificateLoader.LoadCertificateFromFile(_rootPath);
			_root?.Dispose();
			_root = certificate;
			_allowed = allowed;
			_stamp = stamp;
			_reported.Clear();
			Log.Info($"Список разрешённых сертификатов прочитан: {_allowed.Count}");
			return true;
		}
		catch (Exception ex)
		{
			// Прежний список не используется: в нём мог остаться отозванный.
			_root?.Dispose();
			_root = null;
			if (ShouldReport(""))
				Log.Error("Вход по сертификату: не читается корень или список разрешённых, никто не допускается", ex);
			return false;
		}
	}

	/// <summary>Пустые строки и строки с «#» пропускаются; пробелы и двоеточия в отпечатке не важны.</summary>
	private static Dictionary<string, string> ParseList(IEnumerable<string> lines)
	{
		var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (string line in lines)
		{
			string text = line.Trim();
			if (text.Length == 0 || text[0] == '#')
				continue;
			string[] parts = text.Split(';', 2);
			// Заодно отбрасывает невидимые символы, которые приезжают при копировании отпечатка из свойств сертификата.
			string thumbprint = new(parts[0].Where(char.IsAsciiHexDigit).ToArray());
			if (thumbprint.Length == 40)
				result[thumbprint] = parts.Length > 1 ? parts[1].Trim() : "";
			else
				Log.Warn($"Список разрешённых сертификатов: строка пропущена, это не отпечаток: {text}");
		}
		return result;
	}

	private string? Refuse(X509Certificate2 certificate, string reason)
	{
		if (ShouldReport(certificate.Thumbprint))
			Log.Warn($"Сертификат не принят ({reason}): {certificate.Subject}, отпечаток {certificate.Thumbprint}");
		return null;
	}

	private bool ShouldReport(string key)
	{
		DateTime now = DateTime.UtcNow;
		if (_reported.TryGetValue(key, out DateTime last) && now - last < TimeSpan.FromMinutes(10))
			return false;
		if (_reported.Count > 1000)
			_reported.Clear();
		_reported[key] = now;
		return true;
	}

	private static string Resolve(string path, string baseFolder) =>
		string.IsNullOrWhiteSpace(path) ? "" : Path.GetFullPath(path, baseFolder);
}

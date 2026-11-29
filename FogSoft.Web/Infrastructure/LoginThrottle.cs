namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Задержка после неверных паролей, по паре «логин + адрес»: по одному логину нельзя — чужой запирал бы
/// учётную запись настоящему пользователю. Живёт в памяти процесса, перезапуск службы всё забывает.
///
/// Первые <see cref="FreeAttempts"/> попыток без задержки; дальше каждая следующая — после паузы
/// 30 секунд, 1, 2, 4, 8 и не больше 15 минут. Верный пароль или час без попыток обнуляют счёт.
/// </summary>
public sealed class LoginThrottle
{
	public const int FreeAttempts = 5;

	/// <summary>Длина <c>@loginName</c> в <c>GetUserData</c> и колонки <c>User.loginName</c>.</summary>
	private const int MaxLoginLength = 32;

	/// <summary>
	/// Логин, который база прочтёт ровно так, как его видит счётчик: не длиннее параметра процедуры (длиннее она
	/// обрезает) и только из печатных знаков ASCII и русских букв. Сравнение в базе (Cyrillic_General_CI_AS) не
	/// различает ещё и ширину знаков, а часть знаков Unicode (в том числе некоторые кириллические) пропускает — разные строки оказывались бы одним
	/// пользователем с разными счётчиками. Другие логины не проверяются вовсе.
	/// </summary>
	public static bool IsAcceptable(string login) =>
		login.Length <= MaxLoginLength && login.All(c => c is >= ' ' and <= '~' or >= 'А' and <= 'я' or 'Ё' or 'ё'); // i18n-ok: набор знаков

	private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(15);
	private static readonly TimeSpan Forget = TimeSpan.FromHours(1);

	private readonly TimeProvider _time;
	private readonly Dictionary<(string Login, string Address), Entry> _entries = new();

	public LoginThrottle(TimeProvider time) => _time = time;

	private sealed class Entry
	{
		public int Attempts;
		public DateTimeOffset Last;
		public DateTimeOffset BlockedUntil;
	}

	/// <summary>
	/// Разрешает или откладывает проверку пароля. Разрешённая попытка сразу считается неудачной (успех —
	/// <see cref="Succeeded"/>): иначе одновременные запросы из многих вкладок прошли бы все разом.
	/// </summary>
	/// <returns><see cref="TimeSpan.Zero"/> — проверять; иначе сколько ещё ждать.</returns>
	public TimeSpan Attempt(string login, string address)
	{
		DateTimeOffset now = _time.GetUtcNow();
		lock (_entries)
		{
			var key = Key(login, address);
			if (_entries.TryGetValue(key, out Entry? entry) && now - entry.Last >= Forget)
				entry = null;
			if (entry != null && now < entry.BlockedUntil)
				return entry.BlockedUntil - now;

			if (entry == null)
			{
				if (_entries.Count >= 10_000)
					foreach (var old in _entries.Where(p => now - p.Value.Last >= Forget).Select(p => p.Key).ToList())
						_entries.Remove(old);
				_entries[key] = entry = new Entry();
			}

			entry.Attempts++;
			entry.Last = now;
			if (entry.Attempts >= FreeAttempts)
			{
				double factor = Math.Pow(2, Math.Min(entry.Attempts - FreeAttempts, 10));
				entry.BlockedUntil = now + TimeSpan.FromTicks(Math.Min((long)(FirstDelay.Ticks * factor), MaxDelay.Ticks));
			}
			return TimeSpan.Zero;
		}
	}

	public void Succeeded(string login, string address)
	{
		lock (_entries)
			_entries.Remove(Key(login, address));
	}

	// Логин в базе сравнивается без учёта регистра и хвостовых пробелов — счётчик так же (см. IsAcceptable).
	private static (string, string) Key(string login, string address) =>
		(login.TrimEnd().ToUpperInvariant(), address);
}

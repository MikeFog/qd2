using System.Data;
using System.Security.Cryptography;
using FogSoft.WinForm.Classes;
using FogSoft.WinForm.DataAccess;
using Merlin.Classes;
using NAudio.Wave;

namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Файлы роликов на сервере. Веб стоит на той же машине, что и папка роликов (на проде
/// C:\FTP\Repository, туда же файлы кладут по FTP), поэтому в <c>Roller.path</c> лежит
/// локальный путь сервера и веб читает и пишет файлы напрямую — как десктоп под RDP
/// (MediaControl, RollersCopyFrm, RollersDeleteFrm, RollerPassportForm).
///
/// Папка роликов нужна только для выбора и загрузки файла в карточке ролика — ключ
/// <c>RollerFolder</c> в FogSoft.Web.dll.config. Прослушивание, сохранение и удаление идут
/// по пути из базы, какой бы он ни был.
/// </summary>
public static class RollerFiles
{
	public const string FolderSetting = "RollerFolder";

	/// <summary>Звуковые файлы, которые принимал десктопный диалог «Загрузить с диска».</summary>
	public static readonly string[] Extensions = { ".mp3", ".mp2", ".wav" };

	/// <summary>Фильтр для &lt;input type="file"&gt;.</summary>
	public static string Accept => string.Join(",", Extensions);

	/// <summary>
	/// Предел загрузки. Ролик в mp3 — сотни килобайт, минутный wav — около 10 МБ; предел нужен,
	/// чтобы отказ был внятным, а не обрывом соединения.
	/// </summary>
	public const long MaxUploadBytes = 100L * 1024 * 1024;

	/// <summary>Папка роликов из конфига; null — не задана.</summary>
	public static string? Folder
	{
		get
		{
			string folder = ConfigurationUtil.GetSettings(FolderSetting, "");
			return folder.Length == 0 ? null : folder;
		}
	}

	/// <summary>Сообщение, если папкой пользоваться нельзя; null — можно.</summary>
	public static string? FolderProblem()
	{
		string? folder = Folder;
		if (folder == null)
			return Tr.Format("Папка роликов не задана: ключ {0} в настройках веба.", FolderSetting);
		if (!Directory.Exists(folder))
			return Tr.Format("Папка роликов {0} недоступна.", folder);
		return null;
	}

	public static bool IsSound(string fileName) =>
		Extensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase);

	/// <summary>Звуковые файлы папки роликов, новые сверху: только что пришедший по FTP — первым.</summary>
	public static List<FileInfo> List()
	{
		var folder = new DirectoryInfo(Folder!);
		return folder.EnumerateFiles()
			.Where(f => IsSound(f.Name))
			.OrderByDescending(f => f.LastWriteTime)
			.ToList();
	}

	/// <summary>
	/// Продолжительность в секундах — как RollerPassportForm.GetFileDuration: полное время файла,
	/// округлённое до целых секунд от нуля. Десктоп читал AudioFileReader; для mp3 это
	/// Mp3FileReader, который считает время по заголовкам кадров, — здесь тот же разбор кадров
	/// из NAudio.Core, без декодера (звук не распаковывается, нужен только счёт отсчётов).
	/// </summary>
	public static int DurationSeconds(string path)
	{
		using WaveStream reader = Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase)
			? new WaveFileReader(path)
			: new Mp3FileReaderBase(path, format => new CountOnlyDecompressor(format));
		return (int)Math.Round(reader.TotalTime.TotalSeconds, MidpointRounding.AwayFromZero);
	}

	/// <summary>
	/// Принимает загруженный файл под временным именем; своё имя он получит, когда ясно, свободно ли оно
	/// (RollerFileField). Временный — в самой папке роликов: перенесённый файл сохраняет права места, где
	/// создан, и из папки временных файлов службы его не прочитали бы те, кто работает под RDP и по FTP.
	/// В списке папки его не видно — расширение не звуковое.
	/// </summary>
	/// <returns>Полный путь временного файла; убирает его вызывающий (<see cref="DeleteTemp"/>).</returns>
	public static async Task<string> SaveTempAsync(Stream content)
	{
		string temp = Path.Combine(Folder!, Guid.NewGuid().ToString("N") + ".upload");
		try
		{
			await using var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
			await content.CopyToAsync(target);
		}
		catch
		{
			// Оборванная загрузка не должна оставить в папке половину файла.
			DeleteTemp(temp);
			throw;
		}

		return temp;
	}

	/// <summary>Убирает временный файл, если он ещё есть. Неудача не мешает карточке — только в лог.</summary>
	public static void DeleteTemp(string temp)
	{
		try
		{
			File.Delete(temp);
		}
		catch (Exception ex)
		{
			ErrorManager.Log.Warn($"Временный файл ролика {temp} не удалён: {ex.Message}"); // i18n-ok: лог
		}
	}

	/// <summary>Даёт временному файлу его имя, если оно свободно. Занято — false, существующий файл не тронут.</summary>
	public static bool TryPlace(string temp, string path)
	{
		try
		{
			// Без overwrite: проверка «уже есть» и перенос — одним действием.
			File.Move(temp, path);
			return true;
		}
		catch (IOException) when (File.Exists(path))
		{
			return false;
		}
	}

	/// <summary>Ставит временный файл на место существующего.</summary>
	public static void Replace(string temp, string path) => File.Move(temp, path, overwrite: true);

	public static bool SameContent(string first, string second)
	{
		using FileStream a = File.OpenRead(first);
		using FileStream b = File.OpenRead(second);
		return a.Length == b.Length && SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b));
	}

	/// <summary>
	/// Ролик, у которого записан этот файл: «название» (фирма); null — файл ничей. Процедура смотрит всю
	/// таблицу роликов: журнал (Rollers) не отдаёт копии роликов «для всех фирм», а путь у них свой.
	/// </summary>
	public static string? Owner(string path)
	{
		DataTable owners = DataAccessor.LoadDataSet("RollerByFilePath",
			new Dictionary<string, object> { [Roller.ParamNames.Path] = path }).Tables[0];
		if (owners.Rows.Count == 0)
			return null;

		string firm = Convert.ToString(owners.Rows[0]["firmName"]) ?? "";
		return $"«{owners.Rows[0]["name"]}»" + (firm.Length == 0 ? "" : $" ({firm})");
	}

	/// <summary>Тип для &lt;audio&gt; по расширению.</summary>
	public static string ContentType(string path) =>
		Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase) ? "audio/wav" : "audio/mpeg";

	/// <summary>
	/// «Декодер» для <see cref="Mp3FileReaderBase"/>, который ничего не декодирует: читателю он
	/// нужен только ради формата вывода, а продолжительность считается по кадрам.
	/// </summary>
	private sealed class CountOnlyDecompressor : IMp3FrameDecompressor
	{
		public CountOnlyDecompressor(WaveFormat mp3Format)
		{
			OutputFormat = new WaveFormat(mp3Format.SampleRate, 16, mp3Format.Channels);
		}

		public WaveFormat OutputFormat { get; }

		public int DecompressFrame(Mp3Frame frame, byte[] dest, int destOffset) => 0;

		public void Reset() { }

		public void Dispose() { }
	}
}

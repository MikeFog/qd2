using System;
using System.IO;
using FogSoft.WinForm.Forms;

namespace FogSoft.WinForm.Classes
{
	/// <summary>
	/// Проверка папки до начала сохранения: лучше одно сообщение сразу, чем отказ по каждому файлу
	/// (корень C:\ обычному пользователю Windows создавать файлы не даёт).
	/// </summary>
	public static class FolderAccess
	{
		/// <summary>Папка есть и в неё можно записать файл. Если нет — сама показывает причину.</summary>
		public static bool EnsureWritable(string path)
		{
			if (!Directory.Exists(path))
			{
				UserMessage.ShowExclamation($"Папка «{path}» не найдена. Выберите другую папку.");
				return false;
			}
			if (!CanWrite(path))
			{
				UserMessage.ShowExclamation($"Нет возможности записать файлы в папку «{path}». Выберите другую папку.");
				return false;
			}
			return true;
		}

		/// <summary>Проверяет запись пробным файлом, без сообщений.</summary>
		public static bool CanWrite(string path)
		{
			string probe = Path.Combine(path, Path.GetRandomFileName());
			try
			{
				File.WriteAllBytes(probe, new byte[0]);
			}
			catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
			{
				return false;
			}

			try
			{
				File.Delete(probe);
			}
			catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
			{
				// Папка с правом записи, но без удаления: сохранению это не мешает.
			}
			return true;
		}
	}
}

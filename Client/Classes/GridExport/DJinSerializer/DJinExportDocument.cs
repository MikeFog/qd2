using FogSoft.WinForm.Classes;
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;

namespace Merlin.Classes.GridExport.DJinSerializer
{
	internal class DJinExportDocument : ExportDocument
	{
        protected override IList<ExportFile> Build(Massmedia mm, DateTime date, string fileName, DataTable data)
		{
			// Один файл на сутки: broadcastStart у всех прайс-листов 00:00, час окна всегда меньше 24,
			// хвоста после полуночи (второго файла) не бывает. Файл пишется, только если в нём есть выпуски.
			List<ExportFile> files = new List<ExportFile>();

            if (data.Select("isToday = 1 and rolActionTypeID is not null").Length > 0)
			{
				DataRow[] rows = data.Select("isToday = 1");
				if (rows.Length > 0)
				{
					// Имя не менять: на него настроена обработка файла у заказчика (шаблон «..._0000-2359.txt»);
					// время в нём - константа, broadcastStart у всех прайс-листов 00:00
					files.Add(BuildFile(string.Format("{0}_{1}_0000-2359.txt", fileName, date.ToString("dd_MM_yyyy")),
						rows, mm, date, mm.UsesFiller));
				}
            }

			return files;
        }

		/// <summary>Блоки сетки и постобработка (BlockManager) — прежде файл писался и перечитывался с диска.</summary>
		private ExportFile BuildFile(string name, DataRow[] rows, Massmedia mm, DateTime date, bool usesFiller)
		{
			using (MemoryStream stream = new MemoryStream())
			{
				ExportBlocks(stream, rows, mm, date);
				return new ExportFile { Name = name, Content = BlockManager.Process(stream.ToArray(), usesFiller) };
			}
		}

		private readonly Random random = new Random(unchecked((int) DateTime.Now.Ticks));
		private readonly string strAddedPath = string.Format("{{0}}{0}{{1}}.mp3", Path.DirectorySeparatorChar);

				
		protected override void PrintRoller(Stream file, DataRow row, Massmedia mm, DateTime date, int type, Additional additional)
		{
			if (/*string.IsNullOrEmpty(row[ExportParams.name].ToString()) && */additional.IsAlive)
				return;

			string typePreffix;
			string volume;

			if(	type == 3)
			{
				typePreffix = DJinParam.strRollerProgram;
                volume = mm.VolumePStr;
            }
			else if(type == 2)
			{
				typePreffix = DJinParam.strRollerNews;
                volume = mm.VolumeNStr;
            }
            else if (type == 4 || type == 5 || type == 44 || type == 55 || type == 7)
            {
                // 44/55 - идентификаторы локального/федерального СМИ, автоматически
                // добавленные к политической агитации, 7 - анонс агитации.
                // Метка нужна постобработке (BlockManager) для порядка внутри блока
                typePreffix = DJinParam.strRoller + $"-type-{type}";
                volume = mm.VolumeNStr;
            }
            else if (type == 10)
            {
                // Музыка: в файле метка "m" (BlockManager.NormalizeAgitationMarker); до этого - временная,
                // иначе её не отличить от музыкальной добивки (strEtc = "m"), которую BlockManager держит в хвосте блока
                typePreffix = DJinParam.strRollerMusicTemp;
                volume = mm.VolumeMStr;
            }
            else if (type == 6 || type == 8 || type == 9)
            {
                // Ролик политической агитации и локальное промо (8 - со спонсором,
                // 9 - без) - обычные рекламные ролики по звуку, метка нужна для
                // сортировки внутри блока; метка промо без спонсора (9) остаётся и в файле (BlockManager)
                typePreffix = DJinParam.strRoller + $"-type-{type}";
                volume = mm.VolumeCStr;
            }
            else
			{
				typePreffix = DJinParam.strRoller;
				volume = mm.VolumeCStr;
            }

			PrintLine(file, string.Empty, typePreffix, string.Empty, string.Empty, GetFullPath(row, mm, date, type),
					  row[ExportParams.rollerDurationString].ToString(), volume);
		}

		private static string GetFullPath(DataRow row, Massmedia mm, DateTime date, int type)
		{
			string strFileName = GetFileName(row, date, type);
			string strPath = string.IsNullOrEmpty(row[ExportParams.currentPath].ToString())
			                 	? mm.RollersPath
			                 	: row[ExportParams.currentPath].ToString();
			return Path.GetFullPath(string.Format("{0}{1}{2}", strPath, Path.DirectorySeparatorChar, ExportHelper.RemoveInvalidFileNameChars(strFileName)));
		}

		private static string GetFileName(DataRow row, DateTime date, int type)
		{
			string fileName;
			if (string.IsNullOrEmpty(row[ExportParams.path].ToString()))
				fileName = string.Format("{0}.mp3", row[ExportParams.name]);
			else
				fileName = Path.GetFileName(row[ExportParams.path].ToString());

			// 6/8/9 - агитация и локальное промо (обычные ролики кампании, как тип 1),
			// 7/44/55 - файлы станции, как ручные 4/5: суффикс с датой к имени файла не добавляется
			if (type != 1 && type != 4 && type != 5 && type != 6 && type != 7 && type != 8 && type != 9
				&& type != 10 && type != 44 && type != 55)
			{
				fileName = string.Format("{0}{1}{2}{3}"
				                         , Path.GetFileNameWithoutExtension(fileName)
				                         , date.ToString("yyMMdd")
				                         , row[ExportParams.suffix]
				                         ,
				                         string.IsNullOrEmpty(Path.GetExtension(fileName))
				                         	? DJinParam.strDefaultExt
				                         	: Path.GetExtension(fileName));
			}
			return fileName;
		}

		protected override void PrintBlockStart(Stream file, DateTime? lastBlock, string fullDuration, string description, Massmedia mm,
									 Additional additional, int type, bool isExtension, DataRow block)
		{
			if (!isExtension)
			{
				string blockName =
					string.Format(DJinParam.strBlockComment, type > 1 && type != 10 ? description : DJinParam.strAdvert,
					              ((DateTime) lastBlock).ToString("t"));
				string blockStart = string.Format("B{0}{1}{2}{3}{4}T", block["blockType"], block["notEarly"], block["notLater"], block["openBlock"], block["openPhonogram"]);
				PrintLine(file, blockStart, string.Empty, ((DateTime) lastBlock).ToString("T"),
				          blockName, string.Empty, fullDuration);
            }

            if ((!additional.NeedInJingle || !additional.NeedOutJingle) || !StringUtil.IsDBNullOrNull(block[ExportParams.description]))
			{
				// Влёт помечен отдельно от аута: в склеенном блоке он бывает в середине (BlockManager)
				if (additional.NeedInJingle && !additional.IsAlive)
					PrintLine(file, string.Empty, DJinParam.strJingleIn, string.Empty, string.Empty,
							  Path.GetFullPath(string.Format(strAddedPath, mm.EnterPath, random.Next(mm.EnterMin, mm.EnterMax + 1))),
							  string.Empty, mm.VolumeJStr);
			}
		}

		protected override void PrintJingleInPlace(Stream file, Massmedia mm, Additional additional)
		{
			if (!additional.IsAlive)
				PrintLine(file, string.Empty, DJinParam.strJingleInPlace, string.Empty, string.Empty, string.Empty, "00:00:00");
		}

		protected override void PrintBlockEnd(Stream file, DateTime? lastBlock, Massmedia mm, Additional additional, bool isExtension)
		{
			if (lastBlock != null)
			{
				if (additional.NeedOutJingle && !additional.IsAlive)
					PrintLine(file, string.Empty, DJinParam.strJingle, string.Empty, string.Empty,
							  Path.GetFullPath(string.Format(strAddedPath, mm.ExitPath, random.Next(mm.ExitMin, mm.ExitMax + 1))),
							  string.Empty, mm.VolumeJStr);
				if (additional.NeedExt && !additional.IsAlive)
					PrintLine(file, string.Empty, DJinParam.strEtc, string.Empty, string.Empty,
							  Path.GetFullPath(string.Format(strAddedPath, mm.EtcPath, random.Next(mm.EtcMin, mm.EtcMax + 1))),
					          string.Empty, mm.VolumeMStr);
				if (!isExtension)
				{
                    PrintLine(file, DJinParam.strBlockEnd, string.Empty, ((DateTime) lastBlock).ToString("T"), string.Empty,
					          string.Empty,
					          string.Empty);
				}
			}
		}

		private static void PrintLine(Stream file, string s0, string s1, string s2, string s3, string s4, string s5, string s6 = "")
		{
			byte[] bytes = DJinParam.Encoding.GetBytes(string.Format(DJinParam.strLine, s0, s1, s2, s3, s4, s5, s6));
			file.Write(bytes, 0, bytes.Length);
		}
	}
}

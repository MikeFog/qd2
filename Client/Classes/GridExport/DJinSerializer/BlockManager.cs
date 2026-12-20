using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;

namespace Merlin.Classes.GridExport.DJinSerializer
{
    public static class BlockManager
    {
        // Метки типов роликов, которые проставляет DJinExportDocument.PrintRoller.
        // Нужны для сортировки внутри блока; в готовый файл метки агитации не
        // попадают, а 4/5 и промо без спонсора (9) остаются только у станций с добивщиком
        // (см. NormalizeAgitationMarker).
        private const string TypeLocalSmi = "c-type-4";
        private const string TypeFederalSmi = "c-type-5";
        private const string TypeAgitLocalSmi = "c-type-44";
        private const string TypeAgitFederalSmi = "c-type-55";
        private const string TypeAgitAnnounce = "c-type-7";
        private const string TypeAgitation = "c-type-6";
        private const string TypePromoSponsor = "c-type-8";
        private const string TypePromoNoSponsor = "c-type-9";

        private class Block
        {
            public List<string> Lines = new List<string>();
        }

        /// <summary>
        /// Постобработка готового файла в памяти (веб отдаёт файл, не записывая его на сервере).
        /// Результат тот же, что был у File.ReadAllLines/WriteAllLines: строки в windows-1251,
        /// каждая с CRLF (Environment.NewLine в Windows), без BOM.
        /// </summary>
        /// <param name="usesFiller">
        /// Файл обработает добивщик (Broadcast Schedule): ему остаются метки c-type-4/5/9 и fake-in.
        /// Без добивщика файл идёт прямо на передающий компьютер, и всё, что добивщик перед DJin убирает
        /// (его AudioBlock.save: строки fake-in пропускаются, c-type-4/5/9 заменяются на c), здесь убирается сразу.
        /// </param>
        public static byte[] Process(byte[] content, bool usesFiller)
        {
            var blocks = ParseBlocks(ReadLines(DJinParam.Encoding.GetString(content)));
            var output = new StringBuilder();

            foreach (var block in blocks)
            {
                var processed = ProcessBlock(block);
                if (processed == null)
                    continue;

                // Служебные метки снимаются со всех блоков, в том числе отданных без перестановки
                foreach (var line in processed.Lines)
                {
                    if (!usesFiller && IsJingleInPlace(line))
                        continue;

                    output.Append(NormalizeAgitationMarker(line, usesFiller)).Append("\r\n");
                }
            }

            return DJinParam.Encoding.GetBytes(output.ToString());
        }

        /// <summary>Деление на строки — как File.ReadAllLines (CRLF, LF, CR).</summary>
        private static IEnumerable<string> ReadLines(string text)
        {
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                    yield return line;
            }
        }

        // ---------------- DataTable -> группы ----------------

        private static List<Block> ParseBlocks(IEnumerable<string> lines)
        {
            var blocks = new List<Block>();
            Block current = null;
            foreach (var line in lines)
            {
                if (line.StartsWith("\"B", StringComparison.OrdinalIgnoreCase))
                {
                    current = new Block();
                    current.Lines.Add(line);
                }
                else if (current != null)
                {
                    current.Lines.Add(line);
                    if (line.StartsWith("\"E\"", StringComparison.OrdinalIgnoreCase))
                    {
                        blocks.Add(current);
                        current = null;
                    }
                }
            }
            return blocks;
        }

        private static Block ProcessBlock(Block original)
        {
            var lines = original.Lines;

            if (lines.Count == 0)
                return original;

            // Buscamos B y E
            int btIndex = lines.FindIndex(l => l.StartsWith("\"B", StringComparison.OrdinalIgnoreCase));
            int eIndex = lines.FindIndex(l => l.StartsWith("\"E\"", StringComparison.OrdinalIgnoreCase));

            if (btIndex == -1 || eIndex == -1 || eIndex <= btIndex)
            {
                // Bloque mal formado, lo devolvemos tal cual
                return original;
            }

            var btLine = lines[btIndex];
            var eLine = lines[eIndex];

            // Todas las líneas "intermedias" (entre BT y E, excluyendo BT y E)
            var middle = lines.Skip(btIndex + 1).Take(eIndex - btIndex - 1).ToList();

            // Пустой блок (BT сразу за которым E, без строк между ними) - не включаем в результат
            if (middle.Count == 0)
            {
                return null;
            }

            // Метка места влёта нужна, только если настоящего влёта в склеенном блоке нет, и одна - первая
            bool hasJingleIn = middle.Any(line => GetTypeMarker(line) == DJinParam.strJingleIn);
            int firstInPlace = middle.FindIndex(IsJingleInPlace);
            middle = middle.Where((line, index) => !IsJingleInPlace(line) || (!hasJingleIn && index == firstInPlace)).ToList();

            // Кроме метки, ничего не напечатано (ролики прямого эфира не пишутся) - блок пустой
            if (middle.All(IsJingleInPlace))
            {
                return null;
            }

            // Identificar c-type-4, c-type-5 y las demás
            string cType4Line = null;
            string cType5Line = null;
            string agitLocalLine = null;
            string agitFederalLine = null;
            string agitAnnounceLine = null;
            var agitationLines = new List<string>();
            var promoSponsorLines = new List<string>();
            var promoNoSponsorLines = new List<string>();
            var otherLines = new List<string>();

            foreach (var line in middle)
            {
                string col1 = GetTypeMarker(line);

                if (col1 == TypeLocalSmi)
                    cType4Line = line;
                else if (col1 == TypeFederalSmi)
                    cType5Line = line;
                else if (col1 == TypeAgitLocalSmi)
                    agitLocalLine = line;
                else if (col1 == TypeAgitFederalSmi)
                    agitFederalLine = line;
                else if (col1 == TypeAgitAnnounce)
                    agitAnnounceLine = line;
                else if (col1 == TypeAgitation)
                    agitationLines.Add(line);
                else if (col1 == TypePromoSponsor)
                    promoSponsorLines.Add(line);
                else if (col1 == TypePromoNoSponsor)
                    promoNoSponsorLines.Add(line);
                else
                    otherLines.Add(line);
            }

            bool hasAgitation = agitLocalLine != null || agitFederalLine != null
                                || agitAnnounceLine != null || agitationLines.Count > 0;
            bool hasPromo = promoSponsorLines.Count > 0 || promoNoSponsorLines.Count > 0;

            // Si el bloque NO tiene c-type-4 ni c-type-5 ni política ni промо → dejar todo igual
            if (cType4Line == null && cType5Line == null && !hasAgitation && !hasPromo)
            {
                return BuildBlock(btLine, middle, eLine);
            }

            // Голова - служебные строки, что стояли в начале блока до первого ролика:
            // это джингл влёта (In). Считаем по исходному порядку, а не считаем первую
            // строку джинглом влёта: у блока может не быть влёта (тариф с
            // needInJingle = 0), и тогда единственная служебная строка - это аут,
            // его место в конце. Служебные строки все попали в otherLines, поэтому
            // первые headCount из них - ровно эти строки.
            int headCount = 0;
            while (headCount < middle.Count && IsServiceLine(middle[headCount]))
                headCount++;

            // Хвост - всё, что идёт после последнего обычного ролика (аут, добивка, метка места влёта).
            int tailStart = otherLines.Count;
            while (tailStart > 0 && (IsServiceLine(otherLines[tailStart - 1]) || IsJingleInPlace(otherLines[tailStart - 1])))
                tailStart--;

            // Обычных роликов в блоке нет - всё служебное после влёта уходит в хвост
            tailStart = Math.Max(tailStart, Math.Min(headCount, otherLines.Count));

            var headLines = otherLines.Take(headCount).ToList();
            var bodyLines = otherLines.Skip(headCount).Take(tailStart - headCount).ToList();
            var tailLines = otherLines.Skip(tailStart).ToList();

            // Есть ли в блоке реклама, кроме служебных строк?
            // Ролики агитации и промо со спонсором - обычные рекламные ролики,
            // поэтому тоже считаются; идентификаторы СМИ, анонс и промо без
            // спонсора - нет, как и ручные 4/5
            bool hasRealRollers = agitationLines.Count > 0 || promoSponsorLines.Count > 0
                                  || bodyLines.Any(line => !IsServiceLine(line) && !IsJingleInPlace(line));

            // Рекламы нет - джинглы влёта и аута (In/Out) и метка места влёта не нужны
            if (!hasRealRollers)
            {
                headLines = headLines.Where(line => !IsJingle(line)).ToList();
                bodyLines = bodyLines.Where(line => !IsJingle(line)).ToList();
                tailLines = tailLines.Where(line => !IsJingle(line)).ToList();
            }

            // Порядок внутри блока:
            // 1) BT (вне этого списка)
            // 2) c-type-4 - ручной идентификатор локального СМИ, если есть
            // 3) локальное промо без спонсора (9) - вплотную перед влётом. В склеенном
            //    блоке (TariffUnion, windowPrevId) влёт бывает в середине: у первого окна
            //    его нет, а у следующего есть - тогда промо встаёт перед ним, а не в начало
            //    блока. Вместо влёта может быть метка места влёта (окно с влётом пустое) -
            //    промо встаёт перед ней. Нет ни того, ни другого - промо сразу за c-type-4
            // 4) джингл влёта (In)
            // 5) локальное промо со спонсором (8) - вплотную за влётом (или меткой места
            //    влёта), в том числе в середине склеенного блока, а без влёта - сразу за
            //    промо без спонсора
            // 6) обычные ролики в исходном порядке (позиционирование не трогаем)
            // 7) политическая часть: локальное СМИ (44) -> анонс (7) -> ролики
            //    агитации (6) -> федеральное СМИ (55).
            //    44/55 обрамляют только агитацию; их не будет, если блок уже
            //    обрамлён ручными 4/5 (тогда агитация идёт перед закрывающим 5)
            // 8) джингл аута и музыкальная добивка - остаются в конце блока
            // 9) c-type-5 - ручной идентификатор федерального СМИ, если есть
            // 10) E (вне этого списка)
            // Несколько промо одного вида идут в исходном порядке.

            var newMiddle = new List<string>();

            if (cType4Line != null)
                newMiddle.Add(cType4Line);

            int promoNoSponsorIndex = newMiddle.Count;
            newMiddle.AddRange(headLines);
            int promoSponsorIndex = newMiddle.Count;

            // Mantener orden original en las "otras"
            newMiddle.AddRange(bodyLines);

            if (agitLocalLine != null)
                newMiddle.Add(agitLocalLine);

            if (agitAnnounceLine != null)
                newMiddle.Add(agitAnnounceLine);

            foreach (var line in agitationLines)
            {
                newMiddle.Add(line);
            }

            if (agitFederalLine != null)
                newMiddle.Add(agitFederalLine);

            newMiddle.AddRange(tailLines);

            if (cType5Line != null)
                newMiddle.Add(cType5Line);

            int inJingleIndex = newMiddle.FindIndex(line => GetTypeMarker(line) == DJinParam.strJingleIn || IsJingleInPlace(line));
            // Сначала промо со спонсором: его место дальше, индекс промо без спонсора не сдвигается
            newMiddle.InsertRange(inJingleIndex >= 0 ? inJingleIndex + 1 : promoSponsorIndex, promoSponsorLines);
            newMiddle.InsertRange(inJingleIndex >= 0 ? inJingleIndex : promoNoSponsorIndex, promoNoSponsorLines);

            return BuildBlock(btLine, newMiddle, eLine);
        }

        // Reconstruimos el bloque
        private static Block BuildBlock(string btLine, List<string> middle, string eLine)
        {
            var result = new Block();
            result.Lines.Add(btLine);
            result.Lines.AddRange(middle);
            result.Lines.Add(eLine);

            return result;
        }

        private static string GetTypeMarker(string line)
        {
            var cols = line.Split(',');
            return cols.Length > 1 ? cols[1].Trim('"') : "";
        }

        /// <summary>Джингл влёта (In) или аута (Out), а также метка места влёта.</summary>
        private static bool IsJingle(string line)
        {
            string marker = GetTypeMarker(line);
            return marker == DJinParam.strJingle || marker == DJinParam.strJingleIn || marker == DJinParam.strJingleInPlace;
        }

        /// <summary>Метка места влёта (DJinParam.strJingleInPlace) - не ролик и не джингл.</summary>
        private static bool IsJingleInPlace(string line)
        {
            return GetTypeMarker(line) == DJinParam.strJingleInPlace;
        }

        /// <summary>
        /// Джингл (влёт/аут) или музыкальная добивка - строки, обрамляющие блок.
        /// Рекламные ролики между ними, поэтому политическая часть не должна
        /// оказаться за аутом.
        /// </summary>
        private static bool IsServiceLine(string line)
        {
            string marker = GetTypeMarker(line);
            return marker.StartsWith(DJinParam.strJingle, StringComparison.OrdinalIgnoreCase)
                   || marker == DJinParam.strEtc;
        }

        /// <summary>
        /// Убирает служебные метки политической обвязки и промо со спонсором (8): они
        /// нужны только для сортировки выше. В файл все они пишутся как обычные рекламные
        /// ролики - метки 4/5 не ставим специально, чтобы DJin не принял авто-обвязку за
        /// ручные идентификаторы СМИ. Влёт пишется обычным джинглом.
        /// Метка промо без спонсора (9), как и 4/5, остаётся у станций с добивщиком: по ней добивщик
        /// Европы Плюс не ставит анонс в блок с промо, он же снимает её перед DJin. Так же остаётся
        /// метка места влёта: по ней добивщик ставит анонс и вычищает её (строки fake-in без добивщика
        /// отбрасывает вызывающий). У станции без добивщика 4/5/9 пишутся обычным роликом - как их
        /// оставил бы после себя добивщик.
        /// </summary>
        private static string NormalizeAgitationMarker(string line, bool usesFiller)
        {
            string marker = GetTypeMarker(line);

            if (marker == DJinParam.strJingleIn)
                return ReplaceTypeMarker(line, DJinParam.strJingle);

            // Музыка (тип 10): временная метка -> "m"
            if (marker == DJinParam.strRollerMusicTemp)
                return ReplaceTypeMarker(line, DJinParam.strEtc);

            if (marker == TypeAgitLocalSmi || marker == TypeAgitFederalSmi
                || marker == TypeAgitAnnounce || marker == TypeAgitation
                || marker == TypePromoSponsor)
                return ReplaceTypeMarker(line, DJinParam.strRoller);

            if (!usesFiller && (marker == TypeLocalSmi || marker == TypeFederalSmi || marker == TypePromoNoSponsor))
                return ReplaceTypeMarker(line, DJinParam.strRoller);

            return line;
        }

        private static string ReplaceTypeMarker(string line, string newMarker)
        {
            var cols = line.Split(',');
            if (cols.Length < 2)
                return line;

            cols[1] = string.Format("\"{0}\"", newMarker);
            return string.Join(",", cols);
        }
    }
}
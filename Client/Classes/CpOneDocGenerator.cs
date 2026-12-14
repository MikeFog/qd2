using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Merlin.Classes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Merlin.Cp
{
    // ============================================================
    // 1) ГРУППИРОВКА КП-1 (кластеры по одинаковому Header+RowPattern)
    //    ВАЖНО: "кластеры" могут быть и из 1 снапшота.
    //    Remainder = только НЕ-КП1-совместимые (Rows не одинаковы).
    // ============================================================

    public static class Cp1Grouping
    {
        public static List<Cp1Group> FindCp1Groups(List<CampaignCalcSnapshot> saved)
        {
            if (saved == null || saved.Count == 0) return new List<Cp1Group>();

            var normalized = saved
                .Select(Normalize)
                .Where(x => x != null)
                .ToList();

            return normalized
                .GroupBy(x => new Cp1Key(x.Header, x.RowPattern))
                .Select(g => new Cp1Group
                {
                    Header = g.First().Header,
                    RowPattern = g.First().RowPattern,
                    Snapshots = g.Select(x => x.Source).ToList()
                })
                .ToList();
        }

        /// <summary>
        /// КП-1 совместимость: в одном снапшоте все строки Rows имеют одинаковый "паттерн"
        /// (споты/ролик/позиция одинаковы), и выходы за период делятся на число будних и выходных дней графика без
        /// остатка — сводный блок печатает «в день» и итоги по строкам (К-24); иначе вариант идёт детальным блоком.
        /// </summary>
        public static bool IsCp1Compatible(CampaignCalcSnapshot s)
        {
            return Normalize(s) != null;
        }

        private static Normalized Normalize(CampaignCalcSnapshot s)
        {
            if (s?.Rows == null || s.Rows.Count == 0) return null;

            var p0 = BuildRowPattern(s.Rows[0]);
            for (int i = 1; i < s.Rows.Count; i++)
            {
                var pi = BuildRowPattern(s.Rows[i]);
                if (!p0.Equals(pi))
                    return null;
            }

            CountSelectedDaysByType(s.DateFrom.Date, s.DateTo.Date, s.UseDaysOfWeek, s.EvenDaysSelected, s.DaysOfWeekChecked,
                out int weekdayDays, out int weekendDays);
            if (!DividesByDays(p0.PrimeTotalSpotsWeekday, weekdayDays) || !DividesByDays(p0.NonPrimeTotalSpotsWeekday, weekdayDays)
                || !DividesByDays(p0.PrimeTotalSpotsWeekend, weekendDays) || !DividesByDays(p0.NonPrimeTotalSpotsWeekend, weekendDays))
                return null;

            var h = new Cp1Header
            {
                DateFrom = s.DateFrom.Date,
                DateTo = s.DateTo.Date,
                TotalDays = s.TotalDays,
                WeekdayDays = weekdayDays,
                WeekendDays = weekendDays
            };

            return new Normalized { Source = s, Header = h, RowPattern = p0 };
        }

        // выходов нет — подходит при любом числе дней; есть — только целое число в день
        private static bool DividesByDays(int spots, int days)
        {
            return spots == 0 || (days > 0 && spots % days == 0);
        }

        private static void CountSelectedDaysByType(
            DateTime dateFrom,
            DateTime dateTo,
            bool useDaysOfWeek,
            bool evenDaysSelected,
            bool[] daysOfWeekChecked,
            out int weekdayDaysCount,
            out int weekendDaysCount)
        {
            weekdayDaysCount = 0;
            weekendDaysCount = 0;

            if (dateTo < dateFrom)
            {
                var tmp = dateFrom;
                dateFrom = dateTo;
                dateTo = tmp;
            }

            for (var d = dateFrom.Date; d <= dateTo.Date; d = d.AddDays(1))
            {
                if (!IsDateSelectedBySchedule(d, useDaysOfWeek, evenDaysSelected, daysOfWeekChecked))
                    continue;

                if (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday)
                    weekendDaysCount++;
                else
                    weekdayDaysCount++;
            }
        }

        private static bool IsDateSelectedBySchedule(
            DateTime date,
            bool useDaysOfWeek,
            bool evenDaysSelected,
            bool[] daysOfWeekChecked)
        {
            if (useDaysOfWeek)
            {
                if (daysOfWeekChecked == null || daysOfWeekChecked.Length != 7)
                    return false;

                // Mon=0 .. Sun=6
                int idx = ((int)date.DayOfWeek + 6) % 7;
                return daysOfWeekChecked[idx];
            }

            // true = чётные, false = нечётные
            return evenDaysSelected
                ? date.Day % 2 == 0
                : date.Day % 2 == 1;
        }

        private static Cp1RowPattern BuildRowPattern(CampaignCalcRow r)
        {
            return new Cp1RowPattern
            {
                PrimeTotalSpotsWeekday = r.PrimeTotalSpotsWeekday,
                NonPrimeTotalSpotsWeekday = r.NonPrimeTotalSpotsWeekday,
                PrimeTotalSpotsWeekend = r.PrimeTotalSpotsWeekend,
                NonPrimeTotalSpotsWeekend = r.NonPrimeTotalSpotsWeekend,
                RollerDuration = r.RollerDuration,
                Position = r.Position
            };
        }

        // ===== DTO =====

        public class Cp1Group
        {
            public Cp1Header Header { get; set; }
            public Cp1RowPattern RowPattern { get; set; }
            public List<CampaignCalcSnapshot> Snapshots { get; set; } = new List<CampaignCalcSnapshot>();
        }

        public sealed class Cp1Header : IEquatable<Cp1Header>
        {
            public DateTime DateFrom { get; set; }
            public DateTime DateTo { get; set; }
            public int TotalDays { get; set; }
            /// <summary>Будних и выходных дней в графике варианта — общие для группы: блок печатает их одной строкой (К-24).</summary>
            public int WeekdayDays { get; set; }
            public int WeekendDays { get; set; }

            public bool Equals(Cp1Header o)
            {
                if (o == null) return false;
                // период и число будних и выходных дней: при одном периоде графики могут быть разными (К-24)
                return DateFrom == o.DateFrom && DateTo == o.DateTo && WeekdayDays == o.WeekdayDays && WeekendDays == o.WeekendDays;
            }

            public override bool Equals(object obj) => Equals(obj as Cp1Header);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = 17;
                    h = h * 23 + DateFrom.GetHashCode();
                    h = h * 23 + DateTo.GetHashCode();
                    h = h * 23 + WeekdayDays;
                    h = h * 23 + WeekendDays;
                    return h;
                }
            }
        }

        public sealed class Cp1RowPattern : IEquatable<Cp1RowPattern>
        {
            public int PrimeTotalSpotsWeekday { get; set; }
            public int NonPrimeTotalSpotsWeekday { get; set; }
            public int PrimeTotalSpotsWeekend { get; set; }
            public int NonPrimeTotalSpotsWeekend { get; set; }
            public int RollerDuration { get; set; }
            public int Position { get; set; }

            public bool Equals(Cp1RowPattern o)
            {
                if (o == null) return false;
                return PrimeTotalSpotsWeekday == o.PrimeTotalSpotsWeekday
                       && NonPrimeTotalSpotsWeekday == o.NonPrimeTotalSpotsWeekday
                       && PrimeTotalSpotsWeekend == o.PrimeTotalSpotsWeekend
                       && NonPrimeTotalSpotsWeekend == o.NonPrimeTotalSpotsWeekend
                       && RollerDuration == o.RollerDuration
                       && Position == o.Position;
            }

            public override bool Equals(object obj) => Equals(obj as Cp1RowPattern);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = 17;
                    h = h * 23 + PrimeTotalSpotsWeekday;
                    h = h * 23 + NonPrimeTotalSpotsWeekday;
                    h = h * 23 + PrimeTotalSpotsWeekend;
                    h = h * 23 + NonPrimeTotalSpotsWeekend;
                    h = h * 23 + RollerDuration;
                    h = h * 23 + Position;
                    return h;
                }
            }
        }

        private sealed class Cp1Key : IEquatable<Cp1Key>
        {
            public Cp1Header Header { get; }
            public Cp1RowPattern Pattern { get; }

            public Cp1Key(Cp1Header header, Cp1RowPattern pattern)
            {
                Header = header;
                Pattern = pattern;
            }

            public bool Equals(Cp1Key o) => o != null && Equals(Header, o.Header) && Equals(Pattern, o.Pattern);
            public override bool Equals(object obj) => Equals(obj as Cp1Key);
            public override int GetHashCode()
            {
                unchecked { return (Header.GetHashCode() * 397) ^ Pattern.GetHashCode(); }
            }
        }

        private sealed class Normalized
        {
            public CampaignCalcSnapshot Source { get; set; }
            public Cp1Header Header { get; set; }
            public Cp1RowPattern RowPattern { get; set; }
        }
    }

    // ============================================================
    // 2) РАЗБИЕНИЕ: КП-1 кластеры + детальный остаток
    //    Remainder = ТОЛЬКО те, кто НЕ подходит под КП-1.
    // ============================================================

    public static class Cp1Split
    {
        public sealed class SplitResult
        {
            public List<Cp1Grouping.Cp1Group> Groups { get; set; } = new List<Cp1Grouping.Cp1Group>();
            public List<CampaignCalcSnapshot> Remainder { get; set; } = new List<CampaignCalcSnapshot>();
        }

        public static SplitResult SplitGroupsAndRemainder(List<CampaignCalcSnapshot> saved)
        {
            var res = new SplitResult();
            if (saved == null || saved.Count == 0) return res;

            // КП-1 группы (включая из 1 элемента)
            res.Groups = Cp1Grouping.FindCp1Groups(saved)
                // можно сортировать по размеру группы или оставить как есть
                .OrderByDescending(g => g.Snapshots.Count)
                .ToList();

            // Детальный остаток = только не совместимые с КП-1
            res.Remainder = saved.Where(s => !Cp1Grouping.IsCp1Compatible(s)).ToList();

            return res;
        }
    }

    // ============================================================
    // 3) ГЕНЕРАЦИЯ ОДНОГО DOCX
    //    - не ломаем колонтитулы: НЕ удаляем SectionProperties
    //    - сквозная нумерация блоков
    //    - группы (КП-1) + детальные (только remainder)
    // ============================================================

    public static class CpOneDocGenerator
    {
        private const string fontMediaum = "Montserrat Medium";
        private const string fontNormal = "Montserrat";

        /// <summary>
        /// Тексты и форматы документа. Язык КП — свойство шаблона агентства, не интерфейса (К-27): метка
        /// <c>{{CONTENT}}</c> — по-русски, <c>{{CONTENT_ES}}</c> — по-испански (цены в песо).
        /// </summary>
        private sealed class Texts
        {
            public string Anchor, Str1, Str1ForClient, DateFormat, LinearAdvertising, InCity, ParamsLead, SameForEachStation,
                RollerDurationLabel, Seconds, PeriodFrom, PeriodTo, DaysWeekdays, Weekends, PrimeDaily, NonPrimeDaily,
                TotalSpotsPerStation, TotalTimePerStation, PositionLabel, Stations, Price, TotalTime, Total,
                First, Second, Last, CurrencyPrefix, CurrencySuffix;
            public string[] DetailedHeaders;
            public CultureInfo Culture;
        }

        private static readonly Texts Ru = new Texts
        {
            Anchor = "{{CONTENT}}",
            Str1 = "по проведению рекламной кампании на радио",
            Str1ForClient = "по проведению рекламной кампании на радио для",
            DateFormat = "dd.MM.yyyy",
            LinearAdvertising = "Линейная реклама",
            InCity = " в г. ",
            ParamsLead = "Параметры расчёта ",
            SameForEachStation = "одинаковые для каждой станции:",
            RollerDurationLabel = "Продолжительность ролика: ",
            Seconds = " сек.",
            PeriodFrom = "Период: с ",
            PeriodTo = " до ",
            DaysWeekdays = "Количество дней рекламной акции: будни - ",
            Weekends = ", выходные - ",
            PrimeDaily = "Количество ежедневных выпусков в прайм-тайм: будни - ",
            NonPrimeDaily = "Количество ежедневных выпусков в офф-прайм: будни - ",
            TotalSpotsPerStation = "Суммарное количество выпусков на каждой станции: будни - ",
            TotalTimePerStation = "Суммарный хронометраж эфирного времени на каждой станции: ",
            PositionLabel = "Позиционирование в рекламном блоке: ",
            Stations = "Радиостанции",
            Price = "Стоимость рекламной акции",
            TotalTime = "Суммарный хронометраж эфирного времени: ",
            Total = "Итого: ",
            First = "Первый",
            Second = "Второй",
            Last = "Последний",
            CurrencyPrefix = "",
            CurrencySuffix = "\u00A0руб.",
            DetailedHeaders = new[]
            {
                "Радиостанции",
                "Ролик (сек)",
                "Место в блоке",
                "Кол-во выходов будни прайм",
                "Кол-во выходов будни офф прайм",
                "Кол-во выходов выходные прайм",
                "Кол-во выходов выходные офф прайм",
                "Всего выходов",
                "Стоимость рекламной акции"
            },
            Culture = new CultureInfo("ru-RU")
        };

        private static readonly Texts Es = new Texts
        {
            Anchor = "{{CONTENT_ES}}",
            Str1 = "para una campaña publicitaria en radio",
            Str1ForClient = "para una campaña publicitaria en radio de",
            DateFormat = "dd'/'MM'/'yyyy",
            LinearAdvertising = "Publicidad lineal",
            InCity = " en ",
            ParamsLead = "Parámetros del cálculo ",
            SameForEachStation = "iguales para cada emisora:",
            RollerDurationLabel = "Duración del spot: ",
            Seconds = " seg.",
            PeriodFrom = "Período: del ",
            PeriodTo = " al ",
            DaysWeekdays = "Días de campaña: lunes a viernes - ",
            Weekends = ", fin de semana - ",
            PrimeDaily = "Emisiones diarias en prime time: lunes a viernes - ",
            NonPrimeDaily = "Emisiones diarias fuera de prime: lunes a viernes - ",
            TotalSpotsPerStation = "Total de emisiones en cada emisora: lunes a viernes - ",
            TotalTimePerStation = "Tiempo total al aire en cada emisora: ",
            PositionLabel = "Posición en la tanda: ",
            Stations = "Emisoras",
            Price = "Valor de la campaña",
            TotalTime = "Tiempo total al aire: ",
            Total = "Total: ",
            First = "Primera",
            Second = "Segunda",
            Last = "Última",
            CurrencyPrefix = "$\u00A0",
            CurrencySuffix = "",
            DetailedHeaders = new[]
            {
                "Emisoras",
                "Spot (seg.)",
                "Posición en la tanda",
                "Emisiones prime (lun. a vie.)",
                "Emisiones fuera de prime (lun. a vie.)",
                "Emisiones prime (fin de semana)",
                "Emisiones fuera de prime (fin de semana)",
                "Total de emisiones",
                "Valor de la campaña"
            },
            Culture = new CultureInfo("es-AR")
        };

        private sealed class VariantRow
        {
            public string StationsSet { get; set; }
            public decimal Price { get; set; }
        }

        public static string GenerateOneDoc(
            List<CampaignCalcSnapshot> saved,
            string templatePath,
            string outputPath,
            string clientName,
            DateTime docDate,
            string contactName,
            string contactEmail,
            string contactPhone)
        {
            if (saved == null || saved.Count == 0)
                throw new Exception("Нет данных для формирования КП.");

            File.Copy(templatePath, outputPath, true);

            using (var doc = WordprocessingDocument.Open(outputPath, true))
                Fill(doc, saved, clientName, docDate, contactName, contactEmail, contactPhone);

            return outputPath;
        }

        /// <summary>
        /// То же КП в памяти — для веба (docs/tasks/web-price-calculator.md, К.1): шаблон агентства байтами, документ байтами,
        /// без файлов на сервере. <paramref name="spanish"/> — документ испанский (по шаблону): от этого зависит имя файла.
        /// </summary>
        public static byte[] GenerateOneDoc(
            List<CampaignCalcSnapshot> saved,
            byte[] template,
            string clientName,
            DateTime docDate,
            string contactName,
            string contactEmail,
            string contactPhone,
            out bool spanish)
        {
            if (saved == null || saved.Count == 0)
                throw new Exception("Нет данных для формирования КП.");

            using (var ms = new MemoryStream())
            {
                ms.Write(template, 0, template.Length);
                ms.Position = 0;
                using (var doc = WordprocessingDocument.Open(ms, true))
                    spanish = Fill(doc, saved, clientName, docDate, contactName, contactEmail, contactPhone) == Es;
                return ms.ToArray();
            }
        }

        private static Texts Fill(
            WordprocessingDocument doc,
            List<CampaignCalcSnapshot> saved,
            string clientName,
            DateTime docDate,
            string contactName,
            string contactEmail,
            string contactPhone)
        {
            var split = Cp1Split.SplitGroupsAndRemainder(saved);
            {
                var body = doc.MainDocumentPart.Document.Body;
                var t = FindAnchorParagraph(body, Es.Anchor) != null ? Es : Ru;

                // 0). Подстановка текстовых плейсхолдеров (убрали groupName отсюда)
                ReplaceTextPlaceholdersPreserveStylesEverywhere(doc, new Dictionary<string, string>
                {
                    ["{{CLIENT_NAME}}"] = clientName,
                    ["{{STR1}}"] = string.IsNullOrEmpty(clientName) ? t.Str1 : t.Str1ForClient,
                    ["{{DOC_DATE}}"] = docDate.ToString(t.DateFormat),
                    //["{{CONTACT_NAME}}"] = contactName + " " + contactEmail + " " + contactPhone
                    ["{{CONTACT_NAME}}"] = contactName,
                    ["{{CONTACT_EMAIL}}"] = contactEmail,
                    ["{{CONTACT_PHONE}}"] = contactPhone
                });

                // 1) Ищем абзац-якорь с {{CONTENT}}
                var anchorParagraph = FindAnchorParagraph(body, t.Anchor);
                if (anchorParagraph == null)
                    throw new Exception("Не найден якорь {{CONTENT}} в шаблоне Word: вставьте {{CONTENT}} отдельным абзацем в нужное место.");

                // 2) Генерим контент в список элементов
                var generated = new List<OpenXmlElement>();
                void emit(OpenXmlElement e) => generated.Add(e);

                int blockNo = 1;

                // КП-1 группы
                foreach (var g in split.Groups)
                {
                    if (blockNo > 1) AppendPageBreak(emit);

                    AppendGroupBlock(emit, t, blockNo, g);
                    blockNo++;
                }

                // Детальные
                foreach (var s in split.Remainder)
                {
                    if (blockNo > 1) AppendPageBreak(emit);

                    AppendDetailedBlock(emit, t, blockNo, s);
                    blockNo++;
                }

                // 3) Вклеиваем элементы
                OpenXmlElement cursor = anchorParagraph;
                foreach (var el in generated)
                {
                    cursor.InsertAfterSelf(el);
                    cursor = el;
                }

                // 4) Удаляем якорь
                anchorParagraph.Remove();

                doc.MainDocumentPart.Document.Save();
                return t;
            }
        }

        private static Paragraph FindAnchorParagraph(Body body, string anchorToken)
        {
            // Ищем в тексте (Text) внутри Paragraph
            return body.Descendants<Paragraph>()
                .FirstOrDefault(p => p.Descendants<Text>().Any(t => (t.Text ?? "").Contains(anchorToken)));
        }


        // -------------------- БЛОК: ГРУППА КП-1 --------------------

        private static void AppendGroupBlock(
            Action<OpenXmlElement> emit,
            Texts t,
            int blockNo,
            Cp1Grouping.Cp1Group group)
        {
            string blockGroupName = GetSharedGroupName(group);
            string title = string.IsNullOrWhiteSpace(blockGroupName)
                ? $"{blockNo}) {t.LinearAdvertising}"
                : $"{blockNo}) {t.LinearAdvertising}{t.InCity}{blockGroupName}";

            emit(MakeParagraph(title, bold: true));
            emit(MakeParagraph(string.Empty, bold: false));

            // К-24: дни — общие для группы (ключ), выходы — из строк (у всех строк группы одинаковые), «в день» — выходы на дни
            // (делятся без остатка — иначе вариант детальный); прежде всё бралось из шаблона первого варианта и при ручных
            // количествах противоречило цене
            var p = group.RowPattern;
            int weekdayDays = group.Header.WeekdayDays;
            int weekendDays = group.Header.WeekendDays;
            int totalWeekday = p.PrimeTotalSpotsWeekday + p.NonPrimeTotalSpotsWeekday;
            int totalWeekend = p.PrimeTotalSpotsWeekend + p.NonPrimeTotalSpotsWeekend;

            var rollerSec = p.RollerDuration;
            var positionId = p.Position;

            var durationPerStation = TimeSpan.FromSeconds((long)(totalWeekday + totalWeekend) * rollerSec);

            emit(MakeMixedParagraph(
                (t.ParamsLead, false, fontMediaum),
                (t.SameForEachStation, true, fontNormal)
            ));

            emit(MakeMixedParagraph(
                (t.RollerDurationLabel, false, fontMediaum),
                ($"{rollerSec}{t.Seconds}", true, "Montserrat")
            ));

            emit(MakeMixedParagraph(
                (t.PeriodFrom, false, fontMediaum),
                (group.Header.DateFrom.ToString(t.DateFormat), true, fontNormal),
                (t.PeriodTo, false, fontMediaum),
                (group.Header.DateTo.ToString(t.DateFormat), true, fontNormal)
            ));

            emit(MakeMixedParagraph(
                (t.DaysWeekdays, false, fontMediaum),
                ($"{weekdayDays}", true, fontNormal),
                (t.Weekends, false, fontMediaum),
                ($"{weekendDays}", true, fontNormal)
            ));

            emit(MakeMixedParagraph(
                (t.PrimeDaily, false, fontMediaum),
                ($"{PerDay(p.PrimeTotalSpotsWeekday, weekdayDays)}", true, fontNormal),
                (t.Weekends, false, fontMediaum),
                ($"{PerDay(p.PrimeTotalSpotsWeekend, weekendDays)}", true, fontNormal)
            ));

            emit(MakeMixedParagraph(
                (t.NonPrimeDaily, false, fontMediaum),
                ($"{PerDay(p.NonPrimeTotalSpotsWeekday, weekdayDays)}", true, fontNormal),
                (t.Weekends, false, fontMediaum),
                ($"{PerDay(p.NonPrimeTotalSpotsWeekend, weekendDays)}", true, fontNormal)
            ));

            emit(MakeMixedParagraph(
                (t.TotalSpotsPerStation, false, fontMediaum),
                ($"{totalWeekday}", true, fontNormal),
                (t.Weekends, false, fontMediaum),
                ($"{totalWeekend}", true, fontNormal)
            ));

            emit(MakeMixedParagraph(
                (t.TotalTimePerStation, false, fontMediaum),
                (FormatDuration(durationPerStation), true, fontNormal)
            ));

            // К-27: «Не определен» клиенту не печатается
            string position = MapPosition(t, positionId);
            if (position != null)
                emit(MakeMixedParagraph(
                    (t.PositionLabel, false, fontMediaum),
                    (position, true, fontNormal)
                ));

            emit(MakeParagraph(string.Empty, bold: false));

            bool useShortNamesForGroup = !string.IsNullOrWhiteSpace(blockGroupName);

            var rows = group.Snapshots
                .Select(s => new VariantRow
                {
                    StationsSet = BuildStationsSetText(s, useShortNamesForGroup),
                    Price = s.GrandTotal
                })
                .OrderByDescending(x => x.Price)
                .ToList();

            emit(BuildVariantsTable(t, rows));

            emit(MakeParagraph(string.Empty, bold: false));
        }

        private static Table BuildVariantsTable(Texts t, List<VariantRow> variants)
        {
            var table = new Table();
            // Создаем отступы
            var tblMargins = new TableCellMarginDefault(
                new TopMargin { Width = "100", Type = TableWidthUnitValues.Dxa },
                new BottomMargin { Width = "100", Type = TableWidthUnitValues.Dxa },
                new LeftMargin { Width = "100", Type = TableWidthUnitValues.Dxa },
                new RightMargin { Width = "100", Type = TableWidthUnitValues.Dxa }
            );

            table.AppendChild(new TableProperties(
                new TableStyle { Val = "TableGrid" },
                new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" },
                tblMargins, // Добавляем отступы здесь
                new TableBorders(
                    new TopBorder { Val = BorderValues.Single, Size = 4 },
                    new BottomBorder { Val = BorderValues.Single, Size = 4 },
                    new LeftBorder { Val = BorderValues.Single, Size = 4 },
                    new RightBorder { Val = BorderValues.Single, Size = 4 },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 },
                    new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 }
                )
            ));

            // Заголовок
            var headerRow = new TableRow();
            headerRow.AppendChild(BuildCell(t.Stations, bold: true));
            headerRow.AppendChild(BuildCell(t.Price, bold: true, right: true));
            table.AppendChild(headerRow);

            foreach (var v in variants)
            {
                var row = new TableRow();
                row.AppendChild(BuildCell(v.StationsSet ?? string.Empty, bold: true));
                row.AppendChild(BuildCell(FormatPrice(t, v.Price), bold: true, right: true));
                table.AppendChild(row);
            }

            return table;
        }

        // -------------------- БЛОК: ДЕТАЛЬНЫЙ --------------------

        private static void AppendDetailedBlock(Action<OpenXmlElement> emit, Texts t, int blockNo, CampaignCalcSnapshot s)
        {
            string blockGroupName = GetSharedGroupName(s);
            string title = string.IsNullOrWhiteSpace(blockGroupName)
                ? $"{blockNo}) {t.LinearAdvertising}"
                : $"{blockNo}) {t.LinearAdvertising}{t.InCity}{blockGroupName}";

            emit(MakeParagraph(title, bold: true));
            emit(MakeParagraph(string.Empty, bold: false));

            var schedule = BuildScheduleInfo(s);

            emit(MakeMixedParagraph(
                (t.PeriodFrom, false, fontMediaum),
                (s.DateFrom.ToString(t.DateFormat), true, fontNormal),
                (t.PeriodTo, false, fontMediaum),
                (s.DateTo.ToString(t.DateFormat), true, fontNormal)
            ));

            emit(MakeMixedParagraph(
                (t.DaysWeekdays, false, fontMediaum),
                ($"{schedule.WeekdayDaysCount}", true, fontNormal),
                (t.Weekends, false, fontMediaum),
                ($"{schedule.WeekendDaysCount}", true, fontNormal)
            ));

            var totalDur = TimeSpan.FromSeconds(Math.Max(0, s.TotalDuration));
            emit(MakeMixedParagraph(
                (t.TotalTime, false, fontMediaum),
                (FormatDuration(totalDur), true, fontNormal)
            ));

            emit(MakeParagraph("", bold: false));
            emit(BuildDetailedTable(t, s));
            emit(MakeParagraph("", bold: false));
            emit(MakeRightAlignedParagraph(t.Total + FormatPrice(t, s.GrandTotal), bold: true));
        }

        private static Table BuildDetailedTable(Texts t, CampaignCalcSnapshot s)
        {
            var table = new Table();
            // Создаем отступы
            var tblMargins = new TableCellMarginDefault(
                new TopMargin { Width = "100", Type = TableWidthUnitValues.Dxa },
                new BottomMargin { Width = "100", Type = TableWidthUnitValues.Dxa },
                new LeftMargin { Width = "100", Type = TableWidthUnitValues.Dxa },
                new RightMargin { Width = "100", Type = TableWidthUnitValues.Dxa }
            );
            table.AppendChild(new TableProperties(
                new TableStyle { Val = "TableGrid" },
                new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" },
                tblMargins, // Добавляем отступы здесь
                new TableBorders(
                    new TopBorder { Val = BorderValues.Single, Size = 4 },
                    new BottomBorder { Val = BorderValues.Single, Size = 4 },
                    new LeftBorder { Val = BorderValues.Single, Size = 4 },
                    new RightBorder { Val = BorderValues.Single, Size = 4 },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 },
                    new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 })));

            // ✅ Добавлена колонка "Место\nв блоке" после "Ролик\n(сек)"
            table.AppendChild(BuildHeaderRow(t.DetailedHeaders));

            // Определяем, все ли строки имеют одинаковый GroupName
            var allGroupNames = (s.Rows ?? new List<CampaignCalcRow>())
                .Where(r => !string.IsNullOrWhiteSpace(r.GroupName))
                .Select(r => r.GroupName.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            bool useShortNames = allGroupNames.Count == 1;

            foreach (var r in (s.Rows ?? new List<CampaignCalcRow>()))
            {
                var totalSpots =
                    r.PrimeTotalSpotsWeekday +
                    r.NonPrimeTotalSpotsWeekday +
                    r.PrimeTotalSpotsWeekend +
                    r.NonPrimeTotalSpotsWeekend;

                // Используем ShortName, если все GroupName одинаковые, иначе полное StationName
                string stationName = useShortNames && !string.IsNullOrWhiteSpace(r.ShortName)
                    ? r.ShortName
                    : (r.StationName ?? "");

                // ✅ Добавлено значение позиции MapPosition(r.Position)
                table.AppendChild(BuildDataRow(new[]
                {
                    stationName,
                    r.RollerDuration.ToString(),
                    MapPosition(t, r.Position) ?? "—",
                    r.PrimeTotalSpotsWeekday.ToString(),
                    r.NonPrimeTotalSpotsWeekday.ToString(),
                    r.PrimeTotalSpotsWeekend.ToString(),
                    r.NonPrimeTotalSpotsWeekend.ToString(),
                    totalSpots.ToString(),
                    FormatPrice(t, r.TotalAfterPackage)
                }));
            }

            return table;
        }

        // -------------------- УТИЛИТЫ --------------------

        private static void AppendPageBreak(Action<OpenXmlElement> emit)
        {
            emit(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
        }

        // часы не переносятся в сутки: 25 ч 50 мин — «25:50:00», а не «01:50:00» (К-8, как карточка варианта и Excel)
        private static string FormatDuration(TimeSpan duration)
        {
            return $"{(long)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}";
        }

        private static string GetSharedGroupName(Cp1Grouping.Cp1Group group)
        {
            if (group?.Snapshots == null || group.Snapshots.Count == 0)
                return null;

            // Get all distinct groupNames from all rows in all snapshots
            var allGroupNames = group.Snapshots
                .SelectMany(s => s.Rows ?? new List<CampaignCalcRow>())
                .Where(r => !string.IsNullOrWhiteSpace(r.GroupName))
                .Select(r => r.GroupName.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Return the shared groupName if all rows share exactly one groupName
            return allGroupNames.Count == 1 ? allGroupNames[0] : null;
        }

        // Перегрузка для одного снапшота (для детальных блоков)
        private static string GetSharedGroupName(CampaignCalcSnapshot snapshot)
        {
            if (snapshot?.Rows == null || snapshot.Rows.Count == 0)
                return null;

            var allGroupNames = snapshot.Rows
                .Where(r => !string.IsNullOrWhiteSpace(r.GroupName))
                .Select(r => r.GroupName.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return allGroupNames.Count == 1 ? allGroupNames[0] : null;
        }

        private static string BuildStationsSetText(CampaignCalcSnapshot s, bool useShortNames)
        {
            if (s?.Rows == null || s.Rows.Count == 0)
                return string.Empty;

            IEnumerable<string> names;
            if (useShortNames)
            {
                // Use shortName when instructed
                names = s.Rows
                    .Where(r => !string.IsNullOrWhiteSpace(r.ShortName))
                    .Select(r => r.ShortName.Trim());
            }
            else
            {
                // Use StationName (full name with group)
                names = s.Rows
                    .Where(r => !string.IsNullOrWhiteSpace(r.StationName))
                    .Select(r => r.StationName.Trim());
            }

            return string.Join(" + ", names
                .Distinct(StringComparer.Ordinal)
                .OrderBy(StationSortKey, StringComparer.Ordinal)
                .ThenBy(x => x, StringComparer.Ordinal));
        }

        // Порядок станций в «A + B» не зависит от среды: десктоп (.NET Framework, NLS) при сравнении по культуре пропускает
        // дефис и апостроф, веб (.NET 10, ICU) — нет, и одно КП выходило с разным порядком. Ключ — близко к NLS: заглавные
        // буквы, Ё как Е, без дефиса и апострофа, дальше по коду символа (пробел, прямые кавычки и скобки — раньше цифр и
        // букв, «ёлочки» — между латиницей и кириллицей); для обычных названий порядок прежний.
        private static string StationSortKey(string name)
        {
            var key = new System.Text.StringBuilder(name.Length);
            foreach (char c in name.ToUpperInvariant())
            {
                if (c == '-' || c == '\'')
                    continue;
                key.Append(c == 'Ё' ? 'Е' : c);
            }
            return key.ToString();
        }

        // К-27: подписи позиций — на языке шаблона КП, а не интерфейса (через Tr.T документ в испанском
        // интерфейсе становился двуязычным); без позиции — null: «Не определен» клиенту не печатается
        private static string MapPosition(Texts t, int position)
        {
            switch ((RollerPositions)position)
            {
                case RollerPositions.First: return t.First;
                case RollerPositions.Second: return t.Second;
                case RollerPositions.Last: return t.Last;
                default: return null;
            }
        }

        private static int PerDay(int spots, int days)
        {
            return days > 0 ? spots / days : 0;
        }

        private static string FormatPrice(Texts t, decimal price)
        {
            return t.CurrencyPrefix + string.Format(t.Culture, "{0:N0}", price) + t.CurrencySuffix;
        }

        private static Paragraph MakeParagraph(string text, bool bold, string fontSize = null)
        {
            var runProps = new RunProperties();
            if (bold) runProps.AppendChild(new Bold());
            if (!string.IsNullOrWhiteSpace(fontSize))
                runProps.AppendChild(new FontSize { Val = fontSize });

            var run = new Run(runProps, new Text(text ?? "") { Space = SpaceProcessingModeValues.Preserve });
            return new Paragraph(run);
        }

        private static Paragraph MakeRightAlignedParagraph(string text, bool bold)
        {
            var p = MakeParagraph(text, bold);
            p.ParagraphProperties = new ParagraphProperties(new Justification { Val = JustificationValues.Right });
            return p;
        }

        private static TableRow BuildHeaderRow(string[] headers)
        {
            var row = new TableRow();
            foreach (var h in headers)
            {
                var runProps = new RunProperties(
                    new RunFonts { Ascii = fontNormal, HighAnsi = fontNormal, ComplexScript = fontNormal },
                    new Bold(),
                    new FontSize { Val = "16" } // 8pt
                );

                var run = new Run(runProps, new Text(h ?? "") { Space = SpaceProcessingModeValues.Preserve });
                var p = new Paragraph(run);
                p.ParagraphProperties = new ParagraphProperties(new Justification { Val = JustificationValues.Center });

                var cell = new TableCell(p);
                cell.AppendChild(new TableCellProperties(new TableCellVerticalAlignment { Val = TableVerticalAlignmentValues.Center }));

                row.AppendChild(cell);
            }
            return row;
        }

        private static TableRow BuildDataRow(string[] values)
        {
            var row = new TableRow();
            for (int i = 0; i < values.Length; i++)
            {
                bool center = i != 0 && i != values.Length - 1;
                bool right = i == values.Length - 1;
                // Передаем bold: true для всех ячеек
                row.AppendChild(BuildCell(values[i], bold: true, center: center, right: right));
            }
            return row;
        }

        private static TableCell BuildCell(string text, bool bold, bool center = false, bool right = false)
        {
            // Создаем свойства текста: Montserrat, 8pt, Bold
            var runProps = new RunProperties(
                new RunFonts { Ascii = fontNormal, HighAnsi = fontNormal, ComplexScript = fontNormal },
                new FontSize { Val = "16" }
            );

            if (bold) runProps.AppendChild(new Bold());

            var run = new Run(runProps, new Text(text ?? "") { Space = SpaceProcessingModeValues.Preserve });
            var p = new Paragraph(run);

            // Настройка выравнивания
            p.ParagraphProperties = new ParagraphProperties();
            if (center)
                p.ParagraphProperties.AppendChild(new Justification { Val = JustificationValues.Center });
            else if (right)
                p.ParagraphProperties.AppendChild(new Justification { Val = JustificationValues.Right });

            var cell = new TableCell(p);
            cell.AppendChild(new TableCellProperties(new TableCellVerticalAlignment { Val = TableVerticalAlignmentValues.Center }));

            return cell;
        }

        private static void ReplaceTextPlaceholdersPreserveStylesEverywhere(
            WordprocessingDocument doc,
            Dictionary<string, string> map)
        {
            // Основной документ
            ReplaceInRootPreserveStyles(doc.MainDocumentPart.Document, map);
            doc.MainDocumentPart.Document.Save();

            // Колонтитулы (если есть)
            foreach (var hp in doc.MainDocumentPart.HeaderParts)
            {
                ReplaceInRootPreserveStyles(hp.Header, map);
                hp.Header.Save();
            }

            foreach (var fp in doc.MainDocumentPart.FooterParts)
            {
                ReplaceInRootPreserveStyles(fp.Footer, map);
                fp.Footer.Save();
            }
        }

        private sealed class TextSpan
        {
            public Text TextNode { get; set; }
            public int Start { get; set; }   // start index in paragraph full string
            public int Length { get; set; }
        }

        private sealed class CampaignScheduleInfo
        {
            public int WeekdayDaysCount { get; set; }
            public int WeekendDaysCount { get; set; }
        }

        private static CampaignScheduleInfo BuildScheduleInfo(CampaignCalcSnapshot snapshot)
        {
            var info = new CampaignScheduleInfo();
            if (snapshot == null)
                return info;

            CountSelectedDaysByType(
                snapshot.DateFrom.Date,
                snapshot.DateTo.Date,
                snapshot.UseDaysOfWeek,
                snapshot.EvenDaysSelected,
                snapshot.DaysOfWeekChecked,
                out int weekdayDaysCount,
                out int weekendDaysCount);

            info.WeekdayDaysCount = weekdayDaysCount;
            info.WeekendDaysCount = weekendDaysCount;

            return info;
        }

        private static void CountSelectedDaysByType(
            DateTime dateFrom,
            DateTime dateTo,
            bool useDaysOfWeek,
            bool evenDaysSelected,
            bool[] daysOfWeekChecked,
            out int weekdayDaysCount,
            out int weekendDaysCount)
        {
            weekdayDaysCount = 0;
            weekendDaysCount = 0;

            if (dateTo < dateFrom)
            {
                var tmp = dateFrom;
                dateFrom = dateTo;
                dateTo = tmp;
            }

            for (var d = dateFrom.Date; d <= dateTo.Date; d = d.AddDays(1))
            {
                if (!IsDateSelectedBySchedule(d, useDaysOfWeek, evenDaysSelected, daysOfWeekChecked))
                    continue;

                if (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday)
                    weekendDaysCount++;
                else
                    weekdayDaysCount++;
            }
        }

        private static bool IsDateSelectedBySchedule(
            DateTime date,
            bool useDaysOfWeek,
            bool evenDaysSelected,
            bool[] daysOfWeekChecked)
        {
            if (useDaysOfWeek)
            {
                if (daysOfWeekChecked == null || daysOfWeekChecked.Length != 7)
                    return false;

                // Mon=0 .. Sun=6
                int idx = ((int)date.DayOfWeek + 6) % 7;
                return daysOfWeekChecked[idx];
            }

            // true = чётные, false = нечётные
            return evenDaysSelected
                ? date.Day % 2 == 0
                : date.Day % 2 == 1;
        }

        private static void ReplaceInRootPreserveStyles(OpenXmlElement root, Dictionary<string, string> map)
        {
            var paragraphs = root.Descendants<Paragraph>().ToList();
            foreach (var p in paragraphs)
                ReplaceInParagraphPreserveStyles(p, map);
        }

        private static void ReplaceInParagraphPreserveStyles(Paragraph p, Dictionary<string, string> map)
        {
            var texts = p.Descendants<Text>().ToList();
            if (texts.Count == 0) return;

            // Для каждого токена ищем ВСЕ вхождения и заменяем с конца (чтобы индексы не "плыли")
            foreach (var kv in map)
            {
                var token = kv.Key;
                var replacement = kv.Value ?? string.Empty;

                // строка абзаца и карта "индексы -> Text-ноды" — заново на каждый токен: замена предыдущего меняет длину
                // текста, и по старой карте метки, стоящие в абзаце подряд ({{CONTACT_NAME}}{{CONTACT_EMAIL}}{{CONTACT_PHONE}}
                // в шаблонах агентств), заменялись со сдвигом — телефон оставался меткой, у почты появлялась «{» (К-34)
                var spans = new List<TextSpan>(texts.Count);
                int pos = 0;
                foreach (var t in texts)
                {
                    var s = t.Text ?? string.Empty;
                    spans.Add(new TextSpan { TextNode = t, Start = pos, Length = s.Length });
                    pos += s.Length;
                }

                string full = string.Concat(texts.Select(t => t.Text ?? string.Empty));
                if (full.Length == 0) return;

                // find all occurrences
                var occ = new List<int>();
                int idx = 0;
                while (true)
                {
                    idx = full.IndexOf(token, idx, StringComparison.Ordinal);
                    if (idx < 0) break;
                    occ.Add(idx);
                    idx += token.Length;
                }

                if (occ.Count == 0) continue;

                // replace from end to start
                for (int k = occ.Count - 1; k >= 0; k--)
                {
                    int start = occ[k];
                    int end = start + token.Length;

                    // find first and last TextSpan that overlap [start, end)
                    var first = spans.LastOrDefault(s => s.Start <= start && (s.Start + s.Length) >= start);
                    var last = spans.LastOrDefault(s => s.Start < end && (s.Start + s.Length) >= end);

                    if (first == null || last == null)
                        continue; // что-то экзотическое, пропустим

                    int firstLocal = start - first.Start;
                    int lastLocalEnd = end - last.Start;

                    // Берём prefix из first text, suffix из last text
                    var firstText = first.TextNode.Text ?? string.Empty;
                    var lastText = last.TextNode.Text ?? string.Empty;

                    string prefix = firstLocal > 0 ? firstText.Substring(0, firstLocal) : string.Empty;
                    string suffix = lastLocalEnd < lastText.Length ? lastText.Substring(lastLocalEnd) : string.Empty;

                    // Вписываем replacement в первый Text
                    first.TextNode.Text = prefix + replacement + suffix;

                    // Обнуляем все Text между first и last (включая last, если это другой)
                    bool inRange = false;
                    foreach (var s in spans)
                    {
                        if (ReferenceEquals(s, first)) inRange = true;

                        if (inRange)
                        {
                            if (!ReferenceEquals(s, first))
                                s.TextNode.Text = string.Empty;
                        }

                        if (ReferenceEquals(s, last)) break;
                    }

                    // Обновляем full (только чтобы последующие токены искались корректно внутри этого абзаца)
                    // безопасно, т.к. замены идут с конца
                    full = full.Substring(0, start) + replacement + full.Substring(end);
                }
            }
        }

        private static Paragraph MakeMixedParagraph(params (string text, bool bold, string fontName)[] parts)
        {
            var p = new Paragraph();
            foreach (var (text, bold, fontName) in parts)
            {
                var runProps = new RunProperties();

                // Устанавливаем шрифт индивидуально для каждого Run
                if (!string.IsNullOrEmpty(fontName))
                {
                    runProps.AppendChild(new RunFonts()
                    {
                        Ascii = fontName,
                        HighAnsi = fontName,
                        ComplexScript = fontName
                    });
                }

                if (bold) runProps.AppendChild(new Bold());

                var run = new Run(runProps, new Text(text) { Space = SpaceProcessingModeValues.Preserve });
                p.AppendChild(run);
            }
            return p;
        }
    }
}
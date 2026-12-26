-- Веб, статистика (продолжение 126): испанские подписи тепловой карты «% заполнения» и пояснений на месте диаграммы,
-- когда построить её нельзя.
--
-- Только переводы (iTranslation): процедуры, метаданные и данные не меняются. Без скрипта эти подписи в испанском
-- интерфейсе останутся на русском. Идемпотентен. Клиент не нужен; после наката перезапустить веб.
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 127_stat-chart-notes-es.sql

SET NOCOUNT ON;
GO

MERGE dbo.iTranslation AS dst
USING (VALUES
        (N'Чтобы увидеть диаграмму, отметьте разбивку в отборе.', N'Para ver el gráfico, marque un desglose en el filtro.'),
        (N'Диаграмма строится только по одной разбивке.', N'El gráfico se construye con un solo desglose.'),
        (N'Для диаграммы нужны продажи хотя бы в двух месяцах.', N'Para el gráfico se necesitan ventas en al menos dos meses.'),
        (N'Диаграмма не строится: в отчёте есть отрицательные суммы.', N'El gráfico no se construye: hay importes negativos en el informe.'),
        (N'Для диаграммы нужно хотя бы две ненулевые строки.', N'Para el gráfico se necesitan al menos dos filas distintas de cero.'),
        (N'Для диаграммы нужно хотя бы два модуля с ненулевой суммой.', N'Para el gráfico se necesitan al menos dos módulos con importe distinto de cero.'),
        (N'С разбивкой по типу оплаты или типу кампаний тепловая карта не строится.', N'El mapa de calor no se construye con desglose por tipo de pago o tipo de pauta.'),
        (N'Чтобы увидеть тепловую карту, отметьте в отборе разбивку по дням.', N'Para ver el mapa de calor, marque en el filtro el desglose por días.'),
        (N'Тепловая карта по рекламным окнам строится для одной радиостанции: выберите её в отборе.', N'El mapa de calor por tandas se construye para una sola emisora: selecciónela en el filtro.'),
        (N'Тепловая карта строится за период не больше двух месяцев.', N'El mapa de calor se construye para un período de hasta dos meses.'),
        (N'{0} % и больше', N'{0} % o más'),
        (N'в отчёте нет строки', N'sin fila en el informe'),
        (N'Показать цифры в клетках', N'Mostrar cifras en las celdas'),
        (N'ч', N'h')
) AS src ([source], [text])
   ON dst.lang = 'es' AND dst.context = ''
  AND dst.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', src.[source]))
WHEN NOT MATCHED BY TARGET THEN
    INSERT (lang, context, [source], [text]) VALUES ('es', '', src.[source], src.[text]);
GO

PRINT N'ГОТОВО: переводы подписей и пояснений к диаграммам.';
GO

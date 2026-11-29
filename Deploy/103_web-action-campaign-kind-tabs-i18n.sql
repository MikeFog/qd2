-- Веб, страница акции (29.11.2026): вкладки размещения названы по виду кампании, во множественном числе — как виды
-- в справочнике и колонке «Тип»: «Рекламные окна» → «Линейные», «Модули» → «Модульные», «Спонсорство» → «Спонсорские»,
-- «Пакетные модули» → «Пакетные». Испанские переводы четырёх новых подписей.
-- Только строки интерфейса: процедуры, таблицы и метаданные не меняются.
--
-- Без этого скрипта у пользователей с испанским языком всё работает, но вкладки подписаны по-русски
-- (ключ перевода — русский текст). Идемпотентен: повторный запуск ничего не меняет.
-- После наката перезапустить веб (переводы читаются при старте).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 103_web-action-campaign-kind-tabs-i18n.sql
SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO

IF OBJECT_ID('dbo.iTranslation') IS NULL
    PRINT N'103: таблицы iTranslation нет (многоязычность — Deploy/08), переводы не нужны.';
ELSE
    MERGE dbo.iTranslation AS dst
    USING (VALUES
        (N'Линейные', N'Lineales'),
        (N'Модульные', N'Modulares'),
        (N'Спонсорские', N'De patrocinio'),
        (N'Пакетные', N'De paquete')
        ) AS src ([source], [text])
       ON dst.lang = 'es' AND dst.context = ''
      AND dst.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', src.[source]))
    WHEN MATCHED AND dst.[text] <> src.[text] COLLATE Latin1_General_BIN THEN
        UPDATE SET [text] = src.[text]
    WHEN NOT MATCHED BY TARGET THEN
        INSERT (lang, context, [source], [text]) VALUES ('es', '', src.[source], src.[text]);
GO

IF OBJECT_ID('dbo.iTranslation') IS NOT NULL
BEGIN
    DECLARE @missing int = (SELECT COUNT(*) FROM (VALUES
        (N'Линейные'),
        (N'Модульные'),
        (N'Спонсорские'),
        (N'Пакетные')
    ) AS v ([source]) WHERE NOT EXISTS
        (SELECT 1 FROM dbo.iTranslation t WHERE t.lang = 'es' AND t.context = ''
            AND t.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', v.[source]))));
    IF @missing = 0
        PRINT N'ГОТОВО: переводы вкладок по виду кампании (es) на месте.';
    ELSE
        RAISERROR(N'103: часть переводов вкладок по виду кампании не записана.', 16, 1);
END
GO

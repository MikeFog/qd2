-- Веб: пункт меню «Текст для отчётов» называется «Шаблоны документов», подсказки экрана шаблонов
-- говорят, что «Текст отчётов» находится в qd2 (12.12.2026). Испанские переводы двух изменённых подсказок
-- и названия «Шаблоны документов» (оно было только в сиде, которого на проде может не быть). Только строки интерфейса: процедуры, таблицы и iMenu не меняются.
--
-- Без этого скрипта у пользователей с испанским языком всё работает, но название пункта и две подсказки показываются по-русски
-- (ключ перевода — русский текст). Идемпотентен: повторный запуск ничего не меняет.
-- После наката перезапустить веб (переводы читаются при старте).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 114_web-document-templates-i18n.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO

IF OBJECT_ID('dbo.iTranslation') IS NULL
    PRINT N'114: таблицы iTranslation нет (многоязычность — Deploy/08), переводы не нужны.';
ELSE
    MERGE dbo.iTranslation AS dst
    USING (VALUES
        (N'Шаблоны документов', N'Plantillas de documentos'),
        (N'Документ печатается по шаблону, который действует на дату документа. Пока шаблон вида не загружен, печатается начальный — из «Текста отчётов» в qd2, тем же текстом, что и там.', N'El documento se imprime con la plantilla vigente en la fecha del documento. Mientras no se cargue una plantilla del tipo, se imprime la inicial, a partir del «Texto para informes» de qd2, con el mismo texto que allí.'),
        (N'Шаблон не загружен — печатается начальный из «Текста отчётов» в qd2', N'No hay plantilla cargada: se imprime la inicial a partir del «Texto para informes» de qd2')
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
        (N'Шаблоны документов'),
        (N'Документ печатается по шаблону, который действует на дату документа. Пока шаблон вида не загружен, печатается начальный — из «Текста отчётов» в qd2, тем же текстом, что и там.'),
        (N'Шаблон не загружен — печатается начальный из «Текста отчётов» в qd2')
    ) AS v ([source]) WHERE NOT EXISTS
        (SELECT 1 FROM dbo.iTranslation t WHERE t.lang = 'es' AND t.context = ''
            AND t.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', v.[source]))));
    IF @missing = 0
        PRINT N'ГОТОВО: переводы экрана «Шаблоны документов» (es) на месте.';
    ELSE
        RAISERROR(N'114: часть переводов экрана шаблонов не записана.', 16, 1);
END
GO
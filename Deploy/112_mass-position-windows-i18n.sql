-- Десктоп и веб, сетка размещения линейной кампании и веер: «Изменить позиционирование» выпусков в выделенных окнах
-- (11.12.2026, список заказчика; docs/mass-window-operations.md). Испанские переводы 7 надписей веба: подсказка кнопки,
-- отказ без права, «нечего менять», чек-лист роликов, вопрос, итог и итог с отказами. Пункты «Сделать первым» … «Убрать порядок»
-- и название «Изменить позиционирование» переведены раньше (действия выпуска и кампании). Только строки интерфейса:
-- процедуры, таблицы и метаданные не меняются; запись — та же IssueIUD, права — существующее действие ChangePositions.
--
-- Без этого скрипта у пользователей с испанским языком всё работает, но новые надписи показываются по-русски
-- (ключ перевода — русский текст). Идемпотентен: повторный запуск ничего не меняет.
-- После наката перезапустить веб (переводы читаются при старте).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 112_mass-position-windows-i18n.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO

IF OBJECT_ID('dbo.iTranslation') IS NULL
    PRINT N'112: таблицы iTranslation нет (многоязычность — Deploy/08), переводы не нужны.';
ELSE
    MERGE dbo.iTranslation AS dst
    USING (VALUES
        (N'Изменить позиционирование выпусков в выделенных окнах', N'Modificar el posicionamiento de las emisiones en las ventanas seleccionadas'),
        (N'Нет права «Изменить позиционирование» у рекламной кампании.', N'No tiene el permiso «Modificar posicionamiento» para la pauta.'),
        (N'В выделенных окнах нечего менять.', N'En las ventanas seleccionadas no hay nada que modificar.'),
        (N'Каким роликам изменить позиционирование в выделенных окнах («{0}»)?', N'¿A qué spots modificar el posicionamiento en las ventanas seleccionadas («{0}»)?'),
        (N'Изменить позиционирование в выделенных окнах («{0}»)? ({1} шт.)', N'¿Modificar el posicionamiento en las ventanas seleccionadas («{0}»)? ({1} uds.)'),
        (N'Изменено выпусков: {0}, не изменено: {1}', N'Emisiones modificadas: {0}, no modificadas: {1}'),
        (N'Изменено выпусков: {0}.', N'Emisiones modificadas: {0}.')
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
        (N'Изменить позиционирование выпусков в выделенных окнах'),
        (N'Нет права «Изменить позиционирование» у рекламной кампании.'),
        (N'В выделенных окнах нечего менять.'),
        (N'Каким роликам изменить позиционирование в выделенных окнах («{0}»)?'),
        (N'Изменить позиционирование в выделенных окнах («{0}»)? ({1} шт.)'),
        (N'Изменено выпусков: {0}, не изменено: {1}'),
        (N'Изменено выпусков: {0}.')
    ) AS v ([source]) WHERE NOT EXISTS
        (SELECT 1 FROM dbo.iTranslation t WHERE t.lang = 'es' AND t.context = ''
            AND t.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', v.[source]))));
    IF @missing = 0
        PRINT N'ГОТОВО: переводы «Изменить позиционирование» в выделенных окнах (es) на месте.';
    ELSE
        RAISERROR(N'112: часть переводов «Изменить позиционирование» в выделенных окнах не записана.', 16, 1);
END
GO

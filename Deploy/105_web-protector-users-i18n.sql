-- Веб, перенос Protector (10.12.2026, docs/tasks/web-protector.md), этапы П.0–П.1: пункт «Пользователи» в меню
-- «Администрация» (только администраторам), отказ не администратору и подсказка «Введён» в поле пароля.
-- Испанские переводы трёх новых надписей. Только строки интерфейса: процедуры, таблицы и метаданные не меняются.
--
-- Без этого скрипта у пользователей с испанским языком всё работает, но новые надписи показываются по-русски
-- (ключ перевода — русский текст). Идемпотентен: повторный запуск ничего не меняет.
-- После наката перезапустить веб (переводы читаются при старте).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 105_web-protector-users-i18n.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO

IF OBJECT_ID('dbo.iTranslation') IS NULL
    PRINT N'105: таблицы iTranslation нет (многоязычность — Deploy/08), переводы не нужны.';
ELSE
    MERGE dbo.iTranslation AS dst
    USING (VALUES
        (N'Пользователи', N'Usuarios'),
        (N'Введён', N'Ingresada'),
        (N'Недостаточно прав: пользователи, группы и права доступны только администратору.', N'Permisos insuficientes: los usuarios, grupos y permisos solo están disponibles para el administrador.')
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
        (N'Пользователи'),
        (N'Введён'),
        (N'Недостаточно прав: пользователи, группы и права доступны только администратору.')
    ) AS v ([source]) WHERE NOT EXISTS
        (SELECT 1 FROM dbo.iTranslation t WHERE t.lang = 'es' AND t.context = ''
            AND t.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', v.[source]))));
    IF @missing = 0
        PRINT N'ГОТОВО: переводы экрана «Пользователи» (es) на месте.';
    ELSE
        RAISERROR(N'105: часть переводов экрана «Пользователи» не записана.', 16, 1);
END
GO

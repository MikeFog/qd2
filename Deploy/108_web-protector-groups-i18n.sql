-- Веб, перенос Protector (docs/tasks/web-protector.md), этап П.3: экран «Группы пользователей» в «Администрации».
-- Испанские переводы 6 надписей: пункт меню и корень дерева, пункт «Создать новую группу», заголовки окон выбора
-- пользователя, пунктов меню и прав группы, вопрос «Удалить из группы». Действия, сущности и колонки групп переведены
-- раньше. Только строки интерфейса: процедуры, таблицы и метаданные не меняются.
--
-- Без этого скрипта у пользователей с испанским языком всё работает, но новые надписи показываются по-русски
-- (ключ перевода — русский текст). Идемпотентен: повторный запуск ничего не меняет.
-- После наката перезапустить веб (переводы читаются при старте).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 108_web-protector-groups-i18n.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO

IF OBJECT_ID('dbo.iTranslation') IS NULL
    PRINT N'108: таблицы iTranslation нет (многоязычность — Deploy/08), переводы не нужны.';
ELSE
    MERGE dbo.iTranslation AS dst
    USING (VALUES
        (N'Группы пользователей', N'Grupos de usuarios'),
        (N'Создать новую группу', N'Crear grupo nuevo'),
        (N'Добавить в группу: {0}', N'Agregar al grupo: {0}'),
        (N'Пункты меню группы: {0}', N'Elementos de menú del grupo: {0}'),
        (N'Права для группы: {0}', N'Permisos del grupo: {0}'),
        (N'Удалить пользователя ''{0}'' из состава группы?', N'¿Eliminar al usuario ''{0}'' del grupo?')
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
        (N'Группы пользователей'),
        (N'Создать новую группу'),
        (N'Добавить в группу: {0}'),
        (N'Пункты меню группы: {0}'),
        (N'Права для группы: {0}'),
        (N'Удалить пользователя ''{0}'' из состава группы?')
    ) AS v ([source]) WHERE NOT EXISTS
        (SELECT 1 FROM dbo.iTranslation t WHERE t.lang = 'es' AND t.context = ''
            AND t.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', v.[source]))));
    IF @missing = 0
        PRINT N'ГОТОВО: переводы экрана «Группы пользователей» (es) на месте.';
    ELSE
        RAISERROR(N'108: часть переводов экрана «Группы пользователей» не записана.', 16, 1);
END
GO

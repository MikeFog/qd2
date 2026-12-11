-- Веб, перенос Protector (docs/tasks/web-protector.md), этап П.2: права, пункты меню, группы и коэффициенты пользователя
-- в строке журнала «Пользователи». Испанские переводы 14 надписей: заголовки окон, пояснения, поиск в окне прав,
-- подпись «Коэфициент» карточки коэффициента и название действия «Добавить прайс-лист» в списке прав.
-- Только строки интерфейса: процедуры, таблицы и метаданные не меняются.
--
-- Без этого скрипта у пользователей с испанским языком всё работает, но новые надписи показываются по-русски
-- (ключ перевода — русский текст). Идемпотентен: повторный запуск ничего не меняет.
-- После наката перезапустить веб (переводы читаются при старте).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 107_web-protector-user-settings-i18n.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO

IF OBJECT_ID('dbo.iTranslation') IS NULL
    PRINT N'107: таблицы iTranslation нет (многоязычность — Deploy/08), переводы не нужны.';
ELSE
    MERGE dbo.iTranslation AS dst
    USING (VALUES
        (N'Права для пользователя: {0}', N'Permisos del usuario: {0}'),
        (N'Пункты меню пользователя: {0}', N'Elementos de menú del usuario: {0}'),
        (N'Группы пользователя: {0}', N'Grupos del usuario: {0}'),
        (N'Коэффициенты пользователя: {0}', N'Coeficientes del usuario: {0}'),
        (N'Администратору доступны все права, изменить их нельзя.', N'El administrador tiene todos los permisos; no se pueden modificar.'),
        (N'Администратору доступны все пункты меню, изменить их нельзя.', N'El administrador tiene acceso a todos los elementos del menú; no se pueden modificar.'),
        (N'— личная настройка пользователя (разрешение или запрет); без значка — права от групп.', N'— configuración personal del usuario (permiso o denegación); sin icono — permisos heredados de los grupos.'),
        (N'— личная настройка пользователя (разрешение или запрет); без значка — пункты от групп.', N'— configuración personal del usuario (permiso o denegación); sin icono — elementos heredados de los grupos.'),
        (N'Поиск по сущности или действию', N'Buscar por entidad o acción'),
        (N'Отмечено: {0} из {1}', N'Marcados: {0} de {1}'),
        (N'Личная настройка пользователя', N'Configuración personal del usuario'),
        (N'Ничего не найдено', N'No se encontró nada'),
        (N'Коэфициент', N'Coeficiente'),
        (N'Добавить прайс-лист', N'Agregar lista de precios')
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
        (N'Права для пользователя: {0}'),
        (N'Пункты меню пользователя: {0}'),
        (N'Группы пользователя: {0}'),
        (N'Коэффициенты пользователя: {0}'),
        (N'Администратору доступны все права, изменить их нельзя.'),
        (N'Администратору доступны все пункты меню, изменить их нельзя.'),
        (N'— личная настройка пользователя (разрешение или запрет); без значка — права от групп.'),
        (N'— личная настройка пользователя (разрешение или запрет); без значка — пункты от групп.'),
        (N'Поиск по сущности или действию'),
        (N'Отмечено: {0} из {1}'),
        (N'Личная настройка пользователя'),
        (N'Ничего не найдено'),
        (N'Коэфициент'),
        (N'Добавить прайс-лист')
    ) AS v ([source]) WHERE NOT EXISTS
        (SELECT 1 FROM dbo.iTranslation t WHERE t.lang = 'es' AND t.context = ''
            AND t.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', v.[source]))));
    IF @missing = 0
        PRINT N'ГОТОВО: переводы экрана «Пользователи» (es) на месте.';
    ELSE
        RAISERROR(N'107: часть переводов экрана «Пользователи» не записана.', 16, 1);
END
GO

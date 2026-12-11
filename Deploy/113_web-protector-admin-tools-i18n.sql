-- Веб, перенос Protector (docs/tasks/web-protector.md), этап П.4: пункты «Администрации» «Установить пользовательский
-- коэффициент», «Сменить пароль пользователя 'admin'», «Пересчитать остатки в окнах» и «Системные настройки».
-- Испанские переводы 13 надписей: три пункта меню, подпись, подсказка и сообщения окна коэффициента, сообщения окна
-- пароля, вопрос перед пересчётом, отказ не администратору. «Системные настройки», поля карточки и итог пересчёта переведены раньше. Только строки
-- интерфейса: процедуры, таблицы и метаданные не меняются.
--
-- Без этого скрипта у пользователей с испанским языком всё работает, но новые надписи показываются по-русски
-- (ключ перевода — русский текст). Идемпотентен: повторный запуск ничего не меняет.
-- После наката перезапустить веб (переводы читаются при старте).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 113_web-protector-admin-tools-i18n.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO

IF OBJECT_ID('dbo.iTranslation') IS NULL
    PRINT N'113: таблицы iTranslation нет (многоязычность — Deploy/08), переводы не нужны.';
ELSE
    MERGE dbo.iTranslation AS dst
    USING (VALUES
        (N'Установить пользовательский коэффициент', N'Establecer coeficiente de usuario'),
        (N'Сменить пароль пользователя ''admin''', N'Cambiar la contraseña del usuario ''admin'''),
        (N'Пересчитать остатки в окнах', N'Recalcular remanentes en las ventanas'),
        (N'Отметьте пользователей, которым нужно установить коэффициент.', N'Marque los usuarios a los que se debe establecer el coeficiente.'),
        (N'Коэффициент должен быть от 0 до 100.', N'El coeficiente debe estar entre 0 y 100.'),
        (N'Выберите хотя бы одного пользователя.', N'Seleccione al menos un usuario.'),
        (N'Коэффициент установлен пользователям: {0}', N'Coeficiente establecido a usuarios: {0}'),
        (N'Коэффициент:', N'Coeficiente:'),
        (N'Недостаточно прав: этот пункт доступен только администратору.', N'Permisos insuficientes: este elemento solo está disponible para el administrador.'),
        (N'Введите новый пароль.', N'Ingrese la nueva contraseña.'),
        (N'Пароль пользователя ''admin'' изменён.', N'Se cambió la contraseña del usuario ''admin''.'),
        (N'Пересчитать остатки во всех рекламных окнах?', N'¿Recalcular los remanentes en todas las ventanas publicitarias?'),
        (N'Пока идёт пересчёт, размещение рекламы у всех пользователей ждёт его окончания. Заодно удаляются акции без кампаний и история старше срока хранения из «Системных настроек».', N'Mientras dura el recálculo, la colocación de publicidad de todos los usuarios espera a que termine. Además se eliminan las campañas sin pautas y el historial más antiguo que el plazo de conservación de la «Configuración del sistema».')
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
        (N'Установить пользовательский коэффициент'),
        (N'Сменить пароль пользователя ''admin'''),
        (N'Пересчитать остатки в окнах'),
        (N'Отметьте пользователей, которым нужно установить коэффициент.'),
        (N'Коэффициент должен быть от 0 до 100.'),
        (N'Выберите хотя бы одного пользователя.'),
        (N'Коэффициент установлен пользователям: {0}'),
        (N'Коэффициент:'),
        (N'Недостаточно прав: этот пункт доступен только администратору.'),
        (N'Введите новый пароль.'),
        (N'Пароль пользователя ''admin'' изменён.'),
        (N'Пересчитать остатки во всех рекламных окнах?'),
        (N'Пока идёт пересчёт, размещение рекламы у всех пользователей ждёт его окончания. Заодно удаляются акции без кампаний и история старше срока хранения из «Системных настроек».')
    ) AS v ([source]) WHERE NOT EXISTS
        (SELECT 1 FROM dbo.iTranslation t WHERE t.lang = 'es' AND t.context = ''
            AND t.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', v.[source]))));
    IF @missing = 0
        PRINT N'ГОТОВО: переводы пунктов администратора П.4 (es) на месте.';
    ELSE
        RAISERROR(N'113: часть переводов пунктов администратора П.4 не записана.', 16, 1);
END
GO

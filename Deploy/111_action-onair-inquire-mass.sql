-- «Эфирные справки» у рекламной акции (11.12.2026, список заказчика): эфирные справки сразу по всем кампаниям акции.
-- Месяцы (объединение месяцев кампаний) и «Включать цену» спрашиваются один раз; справка каждой кампании — как одиночная
-- «Эфирная справка» (шаблон и подпись по агентству и станции кампании, у пакетной — по каждой станции пакета), за месяц
-- без выходов у кампании справки нет. Десктоп — окна справок подряд, веб — один zip-архив со всеми файлами.
-- В акцию входят кампании, у которых одиночная «Эфирная справка» доступна. Серверных объектов не добавляется.
--
--   1. Действие PrintOnAirInquireMass «Эфирные справки» у сущности 77 (рекламная акция), позиция 125 — после
--      «График размещения» (120), в блоке документов.
--   2. Права — объединение прав на «Эфирную справку» кампаний (сущности 91 линейная, 92 модульная, 93 спонсорская,
--      171 пакетная): группа, у которой право есть хотя бы у одного вида кампании; пользователю с личной настройкой
--      (UserAdditionRight) хотя бы по одному виду — личная настройка с его действующим правом (dbo.IsActionEnabled):
--      разрешение, если он может печатать справку хоть одного вида, иначе запрет. Проверка в конце сверяет право
--      на новое действие с правом на одиночную справку у каждого пользователя.
--   3. Испанский: название действия, сообщения и имя архива.
--
-- В любое время, на Artvis и Tumen. Нужны новые qd2 и веб: старый клиент пункт меню покажет, но на щелчок не отзовётся.
-- После наката перезапустить qd2 и веб (метаданные и переводы читаются при старте). Одна транзакция, сразу COMMIT.
-- Идемпотентен до правки прав нового действия в Протекторе: повтор снова выдаст группам снятое право. Ожидается «ГОТОВО».
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 111_action-onair-inquire-mass.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO
SET XACT_ABORT ON;
GO

IF NOT EXISTS (SELECT 1 FROM dbo.iEntity WHERE entityID = 77 AND tableName = 'Action')
   OR (SELECT COUNT(*) FROM dbo.iEntityAction WHERE entityID IN (91, 92, 93, 171) AND name = 'PrintOnAirInquire') <> 4
BEGIN
    RAISERROR(N'111: нет сущности 77 (акция) или действия PrintOnAirInquire у одной из сущностей 91, 92, 93, 171. Ничего не изменено.', 16, 1);
    SET NOEXEC ON;
END
GO
IF EXISTS (SELECT 1 FROM dbo.iEntityAction WHERE entityID = 77 AND ordinal_position = 125 AND ISNULL(name, '') <> 'PrintOnAirInquireMass')
BEGIN
    RAISERROR(N'111: позиция 125 у сущности 77 занята другим действием. Ничего не изменено.', 16, 1);
    SET NOEXEC ON;
END
GO

BEGIN TRANSACTION;

DECLARE @entAction INT = 77;    -- Рекламная акция (Merlin.Classes.ActionOnMassmedia)

-- 1. Действие
IF NOT EXISTS (SELECT 1 FROM dbo.iEntityAction WHERE entityID = @entAction AND name = 'PrintOnAirInquireMass')
    INSERT INTO dbo.iEntityAction (entityID, alias, name, ordinal_position, isHidden, isGrantingAllowed, imgResourceName, parentID)
    VALUES (@entAction, N'Эфирные справки', 'PrintOnAirInquireMass', 125, 0, 1, NULL, NULL);

UPDATE dbo.iEntityAction
SET alias = N'Эфирные справки'
WHERE entityID = @entAction AND name = 'PrintOnAirInquireMass' AND alias <> N'Эфирные справки';

DECLARE @newActionID SMALLINT =
    (SELECT entityActionID FROM dbo.iEntityAction WHERE entityID = @entAction AND name = 'PrintOnAirInquireMass');
DECLARE @campaignActions TABLE (entityActionID SMALLINT PRIMARY KEY);
INSERT INTO @campaignActions (entityActionID)
SELECT entityActionID FROM dbo.iEntityAction WHERE entityID IN (91, 92, 93, 171) AND name = 'PrintOnAirInquire';

-- 2. Права: группы и личные настройки — объединение по «Эфирной справке» кампаний
INSERT INTO dbo.GroupRight (groupID, entityActionID)
SELECT DISTINCT gr.groupID, @newActionID
FROM dbo.GroupRight gr
WHERE gr.entityActionID IN (SELECT entityActionID FROM @campaignActions)
    AND NOT EXISTS (SELECT 1 FROM dbo.GroupRight x WHERE x.groupID = gr.groupID AND x.entityActionID = @newActionID);

INSERT INTO dbo.UserAdditionRight (userID, entityActionID, isGrant)
SELECT u.userID, @newActionID, CAST(MAX(CAST(dbo.IsActionEnabled(u.userID, ca.entityActionID) AS INT)) AS BIT)
FROM (SELECT DISTINCT ur.userID FROM dbo.UserAdditionRight ur
      WHERE ur.entityActionID IN (SELECT entityActionID FROM @campaignActions)) u
CROSS JOIN @campaignActions ca
WHERE NOT EXISTS (SELECT 1 FROM dbo.UserAdditionRight x WHERE x.userID = u.userID AND x.entityActionID = @newActionID)
GROUP BY u.userID;

-- 3. Испанский
IF OBJECT_ID('dbo.iTranslation') IS NOT NULL
    MERGE dbo.iTranslation AS dst
    USING (VALUES
        (N'Эфирные справки', N'Certificados de emisión'),
        (N'Невозможно распечатать эфирную справку, потому что период не закрыт трафик-менеджером.', N'No se puede imprimir el certificado de emisión porque el período no ha sido cerrado por el gestor de tráfico.'),
        (N'Архив готов, справок в нём: {0}. Выберите, куда сохранить архив.', N'El archivo comprimido está listo, certificados incluidos: {0}. Elija dónde guardarlo.'),
        (N'{0} к акции {1} для {2}', N'{0} de la campaña {1} para {2}')
        ) AS src ([source], [text])
       ON dst.lang = 'es' AND dst.context = ''
      AND dst.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', src.[source]))
    WHEN MATCHED AND dst.[text] <> src.[text] COLLATE Latin1_General_BIN THEN
        UPDATE SET [text] = src.[text]
    WHEN NOT MATCHED BY TARGET THEN
        INSERT (lang, context, [source], [text]) VALUES ('es', '', src.[source], src.[text]);

COMMIT TRANSACTION;
GO

-- Проверка
DECLARE @newActionID SMALLINT =
    (SELECT entityActionID FROM dbo.iEntityAction WHERE entityID = 77 AND name = 'PrintOnAirInquireMass');
DECLARE @campaignActions TABLE (entityActionID SMALLINT PRIMARY KEY);
INSERT INTO @campaignActions (entityActionID)
SELECT entityActionID FROM dbo.iEntityAction WHERE entityID IN (91, 92, 93, 171) AND name = 'PrintOnAirInquire';
DECLARE @groupsMissing INT = (SELECT COUNT(DISTINCT g.groupID) FROM dbo.GroupRight g
    WHERE g.entityActionID IN (SELECT entityActionID FROM @campaignActions)
    AND NOT EXISTS (SELECT 1 FROM dbo.GroupRight x WHERE x.groupID = g.groupID AND x.entityActionID = @newActionID));
DECLARE @usersMissing INT = (SELECT COUNT(DISTINCT u.userID) FROM dbo.UserAdditionRight u
    WHERE u.entityActionID IN (SELECT entityActionID FROM @campaignActions)
    AND NOT EXISTS (SELECT 1 FROM dbo.UserAdditionRight x WHERE x.userID = u.userID AND x.entityActionID = @newActionID));
-- Действующее право на новое действие = право хотя бы на одну одиночную справку, у каждого пользователя
DECLARE @rightsDiffer INT = (SELECT COUNT(*) FROM
    (SELECT u.userID, MAX(CAST(dbo.IsActionEnabled(u.userID, ca.entityActionID) AS INT)) AS anyCampaign
     FROM dbo.[User] u CROSS JOIN @campaignActions ca GROUP BY u.userID) r
    WHERE CAST(dbo.IsActionEnabled(r.userID, @newActionID) AS INT) <> r.anyCampaign);
DECLARE @translationsMissing INT = 0;
IF OBJECT_ID('dbo.iTranslation') IS NOT NULL
    SET @translationsMissing = (SELECT COUNT(*) FROM (VALUES
        (N'Эфирные справки'),
        (N'Невозможно распечатать эфирную справку, потому что период не закрыт трафик-менеджером.'),
        (N'Архив готов, справок в нём: {0}. Выберите, куда сохранить архив.'),
        (N'{0} к акции {1} для {2}')
    ) AS v ([source]) WHERE NOT EXISTS
        (SELECT 1 FROM dbo.iTranslation t WHERE t.lang = 'es' AND t.context = ''
            AND t.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', v.[source]))));

IF @newActionID IS NOT NULL AND @groupsMissing = 0 AND @usersMissing = 0 AND @rightsDiffer = 0 AND @translationsMissing = 0
    PRINT N'ГОТОВО: «Эфирные справки» у акции, права и переводы на месте.';
ELSE
    RAISERROR(N'111: не всё на месте (действие %d, групп без права %d, личных настроек без копии %d, пользователей с другим правом %d, переводов нет %d).',
        16, 1, @newActionID, @groupsMissing, @usersMissing, @rightsDiffer, @translationsMissing);
GO
SET NOEXEC OFF;
GO

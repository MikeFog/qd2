-- «Сменить рекламное агентство» у рекламной акции (11.12.2026, список заказчика, п. 3): массовая смена агентства для
-- нескольких кампаний акции разом — по образцу массовой «Сменить тип оплаты» (mass-change-payment-type-seed.sql).
-- Десктоп (ChangeAgencyMassForm) и веб (AgencyMassForm): кампании акции галочками, агентство из подходящих всем
-- отмеченным, применение по одной кампании через существующий CampaignIUD (ActionOnMassmedia.ApplyAgencyChangeMass).
-- Серверных объектов не добавляется: правила одиночной смены (CannotChangeAgency_PaymentExists в CampaignIUD) уже на месте.
--
--   1. Действие ChangeAgencyMass «Сменить рекламное агентство» у сущности 77 (рекламная акция), позиция 188 — сразу после
--      «Сменить тип оплаты» (187).
--   2. Права — те же, что у «Сменить рекламное агентство» линейной кампании (сущность 91): группы (GroupRight) и
--      личные разрешения и запреты пользователей (UserAdditionRight).
--   3. Селектор атрибутов 5 сущности 91 — колонки списка кампаний в окне: «Радиостанция», «Группа», «Тип»,
--      «Агентство», «Начало», «Окончание».
--   4. Испанский: 6 надписей окна и итога.
--
-- В любое время, на Artvis и Tumen. Нужны новые qd2 и веб: старый клиент пункт меню покажет, но на щелчок не отзовётся.
-- После наката перезапустить qd2 и веб (метаданные и переводы читаются при старте). Одна транзакция, сразу COMMIT.
-- Идемпотентен до правки прав нового действия в Протекторе: повтор снова выдаст группам снятое право. Ожидается «ГОТОВО».
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 109_action-change-agency-mass.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO
SET XACT_ABORT ON;
GO

IF NOT EXISTS (SELECT 1 FROM dbo.iEntity WHERE entityID = 77 AND tableName = 'Action')
   OR NOT EXISTS (SELECT 1 FROM dbo.iEntity WHERE entityID = 91 AND tableName = 'Campaign')
   OR NOT EXISTS (SELECT 1 FROM dbo.iEntityAction WHERE entityID = 91 AND name = 'ChangeAgency')
BEGIN
    RAISERROR(N'109: нет сущностей 77 (акция), 91 (кампания) или действия ChangeAgency у 91. Ничего не изменено.', 16, 1);
    SET NOEXEC ON;
END
GO
IF EXISTS (SELECT 1 FROM dbo.iEntityAction WHERE entityID = 77 AND ordinal_position = 188 AND name <> 'ChangeAgencyMass')
BEGIN
    RAISERROR(N'109: позиция 188 у сущности 77 занята другим действием. Ничего не изменено.', 16, 1);
    SET NOEXEC ON;
END
GO

BEGIN TRANSACTION;

DECLARE @entAction INT = 77;    -- Рекламная акция (Merlin.Classes.ActionOnMassmedia)
DECLARE @entCampaign INT = 91;  -- Линейная рекламная кампания (базовая сущность списка)

-- 1. Действие
IF NOT EXISTS (SELECT 1 FROM dbo.iEntityAction WHERE entityID = @entAction AND name = 'ChangeAgencyMass')
    INSERT INTO dbo.iEntityAction (entityID, alias, name, ordinal_position, isHidden, isGrantingAllowed, imgResourceName, parentID)
    VALUES (@entAction, N'Сменить рекламное агентство', 'ChangeAgencyMass', 188, 0, 1, NULL, NULL);

UPDATE dbo.iEntityAction
SET alias = N'Сменить рекламное агентство'
WHERE entityID = @entAction AND name = 'ChangeAgencyMass' AND alias <> N'Сменить рекламное агентство';

DECLARE @newActionID SMALLINT =
    (SELECT entityActionID FROM dbo.iEntityAction WHERE entityID = @entAction AND name = 'ChangeAgencyMass');
DECLARE @campaignActionID SMALLINT =
    (SELECT entityActionID FROM dbo.iEntityAction WHERE entityID = @entCampaign AND name = 'ChangeAgency');

-- 2. Права: группы и личные настройки — как у одиночной смены агентства линейной кампании
INSERT INTO dbo.GroupRight (groupID, entityActionID)
SELECT gr.groupID, @newActionID
FROM dbo.GroupRight gr
WHERE gr.entityActionID = @campaignActionID
    AND NOT EXISTS (SELECT 1 FROM dbo.GroupRight x WHERE x.groupID = gr.groupID AND x.entityActionID = @newActionID);

INSERT INTO dbo.UserAdditionRight (userID, entityActionID, isGrant)
SELECT ur.userID, @newActionID, ur.isGrant
FROM dbo.UserAdditionRight ur
WHERE ur.entityActionID = @campaignActionID
    AND NOT EXISTS (SELECT 1 FROM dbo.UserAdditionRight x WHERE x.userID = ur.userID AND x.entityActionID = @newActionID);

-- 3. Селектор атрибутов 5 сущности 91 — колонки списка кампаний (галочки SmartGrid добавляет сам)
MERGE dbo.iEntityAttribute AS t
USING (VALUES
    (@entCampaign, 5,  1, N'Радиостанция', 'massmediaName'),
    (@entCampaign, 5,  2, N'Группа',       'groupname'),
    (@entCampaign, 5,  3, N'Тип',          'campaignTypeName'),
    (@entCampaign, 5,  4, N'Агентство',    'agencyName'),
    (@entCampaign, 5, 20, N'Начало',       'startDate'),
    (@entCampaign, 5, 70, N'Окончание',    'finishDate')
) AS s (entityID, selector, ordinal_position, alias, name)
    ON t.entityID = s.entityID AND t.selector = s.selector AND t.ordinal_position = s.ordinal_position
WHEN MATCHED AND (t.alias <> s.alias OR t.name <> s.name) THEN
    UPDATE SET alias = s.alias, name = s.name
WHEN NOT MATCHED BY TARGET THEN
    INSERT (entityID, alias, name, ordinal_position, selector)
    VALUES (s.entityID, s.alias, s.name, s.ordinal_position, s.selector);

-- 4. Испанский
IF OBJECT_ID('dbo.iTranslation') IS NOT NULL
    MERGE dbo.iTranslation AS dst
    USING (VALUES
        (N'Отметьте кампании, у которых нужно сменить рекламное агентство.', N'Marque las pautas cuya agencia publicitaria desea cambiar.'),
        (N'Новое рекламное агентство', N'Nueva agencia publicitaria'),
        (N'У отмеченных кампаний нет общих рекламных агентств.', N'Las pautas marcadas no tienen agencias publicitarias en común.'),
        (N'Выберите рекламное агентство.', N'Seleccione la agencia publicitaria.'),
        (N'Изменено кампаний: {0}', N'Pautas modificadas: {0}'),
        (N'Изменено кампаний: {0}, не изменено: {1}', N'Pautas modificadas: {0}, no modificadas: {1}')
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
    (SELECT entityActionID FROM dbo.iEntityAction WHERE entityID = 77 AND name = 'ChangeAgencyMass');
DECLARE @campaignActionID SMALLINT =
    (SELECT entityActionID FROM dbo.iEntityAction WHERE entityID = 91 AND name = 'ChangeAgency');
DECLARE @groupsMissing INT = (SELECT COUNT(*) FROM dbo.GroupRight g WHERE g.entityActionID = @campaignActionID
    AND NOT EXISTS (SELECT 1 FROM dbo.GroupRight x WHERE x.groupID = g.groupID AND x.entityActionID = @newActionID));
DECLARE @usersMissing INT = (SELECT COUNT(*) FROM dbo.UserAdditionRight u WHERE u.entityActionID = @campaignActionID
    AND NOT EXISTS (SELECT 1 FROM dbo.UserAdditionRight x WHERE x.userID = u.userID AND x.entityActionID = @newActionID
        AND x.isGrant = u.isGrant));
DECLARE @attributes INT = (SELECT COUNT(*) FROM dbo.iEntityAttribute WHERE entityID = 91 AND selector = 5);
DECLARE @translationsMissing INT = 0;
IF OBJECT_ID('dbo.iTranslation') IS NOT NULL
    SET @translationsMissing = (SELECT COUNT(*) FROM (VALUES
        (N'Отметьте кампании, у которых нужно сменить рекламное агентство.'),
        (N'Новое рекламное агентство'),
        (N'У отмеченных кампаний нет общих рекламных агентств.'),
        (N'Выберите рекламное агентство.'),
        (N'Изменено кампаний: {0}'),
        (N'Изменено кампаний: {0}, не изменено: {1}')
    ) AS v ([source]) WHERE NOT EXISTS
        (SELECT 1 FROM dbo.iTranslation t WHERE t.lang = 'es' AND t.context = ''
            AND t.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', v.[source]))));

IF @newActionID IS NOT NULL AND @groupsMissing = 0 AND @usersMissing = 0 AND @attributes = 6 AND @translationsMissing = 0
    PRINT N'ГОТОВО: «Сменить рекламное агентство» у акции, права, колонки списка кампаний и переводы на месте.';
ELSE
    RAISERROR(N'109: не всё на месте (действие %d, групп без права %d, личных настроек без копии %d, колонок %d из 6, переводов нет %d).',
        16, 1, @newActionID, @groupsMissing, @usersMissing, @attributes, @translationsMissing);
GO
SET NOEXEC OFF;
GO

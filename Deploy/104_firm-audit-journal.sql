-- «Создание и изменение фирм» (10.12.2026, просьба Миши: менеджеры заводят лишние фирмы, меняя пару букв в названии).
-- Кто и когда создал и последним изменил фирму (Deploy/101) видно в отдельном журнале для контроля и, как раньше, в журнале
-- «Фирмы-заказчики», но не в карточке фирмы. Десктоп и веб.
--
--   1. Процедура FirmAuditJournal: фирмы, созданные и/или последний раз изменённые в периоде (текст —
--      ArtvisDB/dbo/Stored Procedures/FirmAuditJournal.sql).
--   2. Сущность 1273 FirmAudit (только просмотр, карточки нет): колонки «Имя», «ИНН», «КПП», «Группа компаний»,
--      «Идентификатор», «Дата создания», «Создатель», «Дата изменения», «Изменил»; отбор — «Начало интервала»
--      (по умолчанию месяц назад), «Окончание интервала» (сегодня), «Показывать созданные», «Показывать изменённые»
--      (обе включены). Порядок — по последнему событию, новые сверху.
--   3. Пункт меню miFirmAudit «Администрация → Создание и изменение фирм» перед «Менеджерскими скидками» и «Причинами
--      выдачи менеджерской скидки» (11.12.2026, Миша: над этими двумя пунктами).
--      Группам не выдаётся: видят только администраторы; кому ещё — дать в Протекторе.
--   4. Журнал «Фирмы-заказчики» (набор колонок 1, Deploy/100–101): колонки «Дата создания», «Создатель», «Дата изменения»,
--      «Изменил» остаются (11.12.2026, Миша: это и была просьба заказчика); если их нет — добавляются в конец, как в 101.
--   5. Карточка фирмы (паспорт сущности 16): блок «Создана / Создатель / Изменена / Изменил» с разделителем над ним убран.
--      Запись аудита (FirmIUD) не меняется.
--   6. Испанский: недостающие подписи и iMenu.name_es.
--
-- После 101. В любое время, на Artvis и Tumen. Нужны новые qd2 и веб (ветка miFirmAudit, маршрут): старый клиент на пункт
-- меню не отзовётся, карточка у него без этих полей — без ошибок. После наката перезапустить qd2 и веб
-- (метаданные читаются при старте). Идемпотентен. После 104 не перезапускать 101 (вернёт поля в карточку);
-- если перезапустили — повторить 104. Ожидается «ГОТОВО».
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 104_firm-audit-journal.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO
IF COL_LENGTH(N'dbo.Firm', N'modUserID') IS NULL
   OR NOT EXISTS (SELECT 1 FROM dbo.iMenu WHERE codeName = 'miManagerDiscountHistory')
BEGIN
    RAISERROR(N'104: сначала 101 (аудит фирм); нужен пункт меню miManagerDiscountHistory. Ничего не изменено.', 16, 1);
    SET NOEXEC ON;
END
GO
IF EXISTS (SELECT 1 FROM dbo.iEntity WHERE entityID = 1273 AND codeName <> 'FirmAudit')
BEGIN
    RAISERROR(N'104: сущность 1273 уже занята другой сущностью. Ничего не изменено.', 16, 1);
    SET NOEXEC ON;
END
GO

-- =====================================================================
-- 1. FirmAuditJournal
-- =====================================================================
-- =============================================================================
-- «Создание и изменение фирм» (Администрация, сущность 1273 FirmAudit, Deploy/104): для контроля — какие фирмы-заказчики
-- созданы и какие изменены за период и кем. Данные — Firm.createDate/createUserID/modDate/modUserID (пишет FirmIUD,
-- Deploy/101): у фирм, созданных до наката 101, пусто; хранится только ПОСЛЕДНЕЕ изменение — фирма, которую в периоде
-- меняли, а потом ещё раз после него, по «изменённым» в этот период не попадёт.
--
-- Фирма попадает, если в периоде её создали (@showCreated) или последний раз изменили (@showModified). Граница периода
-- не задана — не ограничивает; «по» — включительно, до конца дня. Обе галочки сняты — пусто.
-- Порядок — по самому позднему событию фирмы, попавшему в отбор, новые сверху.
-- Права — пунктом меню miFirmAudit (по умолчанию только администраторам); фирмы видны все, без отбора по менеджеру.
-- =============================================================================
CREATE OR ALTER PROCEDURE [dbo].[FirmAuditJournal]
(
	@startOfInterval datetime = NULL,
	@endOfInterval datetime = NULL,
	@showCreated bit = 1,
	@showModified bit = 1
)
WITH EXECUTE AS OWNER
AS
BEGIN
	SET NOCOUNT ON;

	DECLARE @from datetime = @startOfInterval,
		@to datetime = CASE WHEN @endOfInterval IS NULL THEN NULL ELSE DATEADD(day, 1, CAST(CAST(@endOfInterval AS date) AS datetime)) END;

	SELECT
		f.firmID,
		f.name,
		f.inn,
		f.kpp,
		hc.name AS headCompanyName,
		f.createDate,
		cu.userName AS creator,
		f.modDate,
		mu.userName AS modifier
	FROM Firm f
		CROSS APPLY (
			SELECT
				CASE WHEN @showCreated = 1 AND f.createDate >= ISNULL(@from, f.createDate) AND (@to IS NULL OR f.createDate < @to)
					THEN f.createDate END AS created,
				CASE WHEN @showModified = 1 AND f.modDate >= ISNULL(@from, f.modDate) AND (@to IS NULL OR f.modDate < @to)
					THEN f.modDate END AS modified
		) ev
		LEFT JOIN HeadCompany hc ON hc.headCompanyID = f.headCompanyID
		LEFT JOIN [User] cu ON cu.userID = f.createUserID
		LEFT JOIN [User] mu ON mu.userID = f.modUserID
	WHERE ev.created IS NOT NULL OR ev.modified IS NOT NULL
	ORDER BY CASE WHEN ev.modified > ev.created OR ev.created IS NULL THEN ev.modified ELSE ev.created END DESC, f.name
	OPTION (RECOMPILE);
END
GO

-- =====================================================================
-- 2. Сущность 1273, колонки, процедура в модуле журнала
-- =====================================================================
DECLARE @entity int = 1273;
DECLARE @moduleSimpleJournal int = 118, @actionLoad int = 4;
DECLARE @filter nvarchar(max) = N'<filter>
	<page caption="Общие">
		<field caption="Начало интервала: " name="startOfInterval" type="df_date" value="LAST_MONTH"/>
		<field caption="Окончание интервала: " name="endOfInterval" type="df_date" value="TODAY"/>
		<separator/>
		<field caption="Показывать созданные" name="showCreated" type="boolean" value="true"/>
		<field caption="Показывать изменённые" name="showModified" type="boolean" value="true"/>
	</page>
</filter>';

SET IDENTITY_INSERT dbo.iEntity ON;
IF NOT EXISTS (SELECT 1 FROM dbo.iEntity WHERE entityID = @entity)
    INSERT INTO dbo.iEntity (entityID, name, passport, tableName, className, assemblyName, pkColumn, codeName, filter,
                             isGrantingAllowed, iconName, entityClassName, parentId, isObsolete, isMassDeleteAllowed)
    VALUES (@entity, N'Создание и изменение фирм', NULL, 'Firm', 'FogSoft.WinForm.Classes.PresentationObject', NULL,
            'firmID', 'FirmAudit', @filter, 0, 'Firm.png', NULL, NULL, 0, 0);
SET IDENTITY_INSERT dbo.iEntity OFF;

-- фильтр обновляем всегда: это единственное место его хранения
UPDATE dbo.iEntity SET filter = @filter
WHERE entityID = @entity AND CAST(filter AS nvarchar(max)) <> @filter;

MERGE dbo.iEntityAttribute AS dst
USING (VALUES (1, N'Имя',             'name',            NULL),
              (2, N'ИНН',             'inn',             NULL),
              (3, N'КПП',             'kpp',             NULL),
              (4, N'Группа компаний', 'headCompanyName', NULL),
              (5, N'Идентификатор',   'firmID',          NULL),
              (6, N'Дата создания',   'createDate',      'datetime'),
              (7, N'Создатель',       'creator',         NULL),
              (8, N'Дата изменения',  'modDate',         'datetime'),
              (9, N'Изменил',         'modifier',        NULL))
      AS src (ordinal_position, alias, name, dataType)
   ON dst.entityID = @entity AND dst.name = src.name AND dst.selector = 0
 WHEN MATCHED AND (dst.alias <> src.alias OR dst.ordinal_position <> src.ordinal_position
                   OR ISNULL(dst.dataType, '') <> ISNULL(src.dataType, '')) THEN
    UPDATE SET alias = src.alias, ordinal_position = src.ordinal_position, dataType = src.dataType
 WHEN NOT MATCHED BY TARGET THEN
    INSERT (entityID, alias, name, ordinal_position, selector, dataType)
    VALUES (@entity, src.alias, src.name, src.ordinal_position, 0, src.dataType);

IF NOT EXISTS (SELECT 1 FROM dbo.iStoredProcedure WHERE name = 'FirmAuditJournal')
    INSERT INTO dbo.iStoredProcedure (name, procedureType, isTransactionRequired, cachingTime)
    VALUES ('FirmAuditJournal', 'RECORDSET', 0, 5);
DECLARE @spData int = (SELECT storedProcedureID FROM dbo.iStoredProcedure WHERE name = 'FirmAuditJournal');
IF NOT EXISTS (SELECT 1 FROM dbo.iModuleProcedure WHERE entityID = @entity AND moduleID = @moduleSimpleJournal AND actionNameID = @actionLoad)
    INSERT INTO dbo.iModuleProcedure (storedProcedureID, entityID, moduleID, actionNameID, connectionTimeout)
    VALUES (@spData, @entity, @moduleSimpleJournal, @actionLoad, 60);
GO

-- =====================================================================
-- 3. Пункт меню: Администрация, сразу перед «Менеджерскими скидками» (за ними «Причины выдачи менеджерской скидки»).
--    Групп нет — только администраторы. Где пункт уже заведён (ArtvisDev, 10.12.2026 — после «Причин»), переставляется.
-- =====================================================================
DECLARE @menuParent smallint, @menuPosition int;
SELECT @menuParent = parentID, @menuPosition = position - 1 FROM dbo.iMenu WHERE codeName = 'miManagerDiscountHistory';
IF NOT EXISTS (SELECT 1 FROM dbo.iMenu WHERE codeName = 'miFirmAudit')
    INSERT INTO dbo.iMenu (name, parentID, position, codeName, align, isPublic, isObsolete, name_es)
    VALUES (N'Создание и изменение фирм', @menuParent, @menuPosition, 'miFirmAudit', 'Left', 0, 0, N'Altas y cambios de empresas');
ELSE
    UPDATE dbo.iMenu SET parentID = @menuParent, position = @menuPosition
    WHERE codeName = 'miFirmAudit' AND (parentID <> @menuParent OR position <> @menuPosition);
GO

-- =====================================================================
-- 4. Журнал «Фирмы-заказчики» (набор 1): колонки аудита остаются (на базе, где их уже убрали, — вернуть, как в 101)
-- =====================================================================
INSERT INTO dbo.iEntityAttribute (entityID, alias, name, ordinal_position, selector, dataType)
SELECT 16, v.alias, v.name, v.pos, 1, NULL
FROM (VALUES (N'Дата создания', 'createDate', 35), (N'Создатель', 'creator', 40),
             (N'Дата изменения', 'modDate', 45), (N'Изменил', 'modifier', 50)) v (alias, name, pos)
WHERE NOT EXISTS (SELECT 1 FROM dbo.iEntityAttribute a WHERE a.entityID = 16 AND a.selector = 1 AND a.name = v.name);
GO

-- =====================================================================
-- 5. Карточка фирмы: без блока «Создана / Создатель / Изменена / Изменил» (его вставил 101 сразу за «Активным объектом»)
-- =====================================================================
-- ровно то, что вставил 101 (перевод строки перед блоком, без перевода строки после) — не зависит от того, что идёт за блоком
DECLARE @block nvarchar(max) =
      NCHAR(13) + NCHAR(10) + NCHAR(9) + NCHAR(9) + N'<separator />'
    + NCHAR(13) + NCHAR(10) + NCHAR(9) + NCHAR(9) + N'<label caption="Создана:" name="createDate" type="df_datetime" />'
    + NCHAR(13) + NCHAR(10) + NCHAR(9) + NCHAR(9) + N'<label caption="Создатель:" name="creator" />'
    + NCHAR(13) + NCHAR(10) + NCHAR(9) + NCHAR(9) + N'<label caption="Изменена:" name="modDate" type="df_datetime" />'
    + NCHAR(13) + NCHAR(10) + NCHAR(9) + NCHAR(9) + N'<label caption="Изменил:" name="modifier" />';
UPDATE dbo.iEntity
SET passport = REPLACE(CAST(passport AS nvarchar(max)), @block, N'')
WHERE entityID = 16 AND CHARINDEX(@block, CAST(passport AS nvarchar(max))) > 0;
IF EXISTS (SELECT 1 FROM dbo.iEntity WHERE entityID = 16 AND CAST(passport AS nvarchar(max)) LIKE N'%name="creator"%')
    RAISERROR(N'104: в карточке фирмы блок «Создана / Изменил» не такой, как его вставил 101 (карточку правили?) — убрать вручную.', 16, 1);
GO

-- =====================================================================
-- 6. Испанский — только недостающие
-- =====================================================================
IF OBJECT_ID('dbo.iTranslation') IS NOT NULL
    MERGE dbo.iTranslation AS dst
    USING (VALUES
        (N'Создание и изменение фирм', N'Altas y cambios de empresas'),
        (N'Начало интервала: ', N'Inicio del intervalo: '),
        (N'Окончание интервала: ', N'Fin del intervalo: '),
        (N'Показывать созданные', N'Mostrar creadas'),
        (N'Показывать изменённые', N'Mostrar modificadas'),
        (N'Дата создания', N'Fecha de creación'),
        (N'Создатель', N'Creador'),
        (N'Дата изменения', N'Fecha de modificación'),
        (N'Изменил', N'Modificado por')
        ) AS src ([source], [text])
       ON dst.lang = 'es' AND dst.context = ''
      AND dst.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', src.[source]))
    WHEN NOT MATCHED BY TARGET THEN
        INSERT (lang, context, [source], [text]) VALUES ('es', '', src.[source], src.[text]);
GO

-- =====================================================================
-- Проверка
-- =====================================================================
SELECT ordinal_position, name, alias, dataType FROM dbo.iEntityAttribute WHERE entityID = 1273 ORDER BY ordinal_position;
IF OBJECT_ID(N'dbo.FirmAuditJournal') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.iEntity WHERE entityID = 1273 AND codeName = 'FirmAudit')
   AND (SELECT COUNT(*) FROM dbo.iEntityAttribute WHERE entityID = 1273 AND selector = 0) = 9
   AND EXISTS (SELECT 1 FROM dbo.iModuleProcedure mp JOIN dbo.iStoredProcedure sp ON sp.storedProcedureID = mp.storedProcedureID
               WHERE mp.entityID = 1273 AND mp.moduleID = 118 AND mp.actionNameID = 4 AND sp.name = 'FirmAuditJournal')
   AND EXISTS (SELECT 1 FROM dbo.iMenu fa JOIN dbo.iMenu h ON h.codeName = 'miManagerDiscountHistory'
               WHERE fa.codeName = 'miFirmAudit' AND fa.parentID = h.parentID AND fa.position < h.position)
   AND NOT EXISTS (SELECT 1 FROM dbo.iMenu fa JOIN dbo.iMenu r ON r.codeName = 'miManagerDiscountReason'
                   WHERE fa.codeName = 'miFirmAudit' AND fa.parentID = r.parentID AND fa.position >= r.position)
   AND NOT EXISTS (SELECT 1 FROM dbo.iMenu fa JOIN dbo.iMenu o ON o.parentID = fa.parentID AND o.position = fa.position
                   WHERE fa.codeName = 'miFirmAudit' AND o.menuID <> fa.menuID)
   AND (SELECT COUNT(*) FROM dbo.iEntityAttribute WHERE entityID = 16 AND selector = 1 AND name IN ('createDate', 'creator', 'modDate', 'modifier')) = 4
   AND NOT EXISTS (SELECT 1 FROM dbo.iEntityAttribute WHERE entityID = 16 AND selector <> 1 AND name IN ('createDate', 'creator', 'modDate', 'modifier'))
   AND NOT EXISTS (SELECT 1 FROM dbo.iEntity WHERE entityID = 16 AND CAST(passport AS nvarchar(max)) LIKE N'%name="creator"%')
    PRINT N'ГОТОВО: журнал «Создание и изменение фирм» (Администрация, сущность 1273); в журнале фирм поля аудита есть, в карточке нет.';
ELSE
    RAISERROR(N'104: проверка не прошла — см. выборку выше.', 16, 1);
GO
SET NOEXEC OFF;
GO

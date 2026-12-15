-- Журнал рекламных роликов: фильтр «Тип ролика» (15.12.2026).
-- Колонку типа в журнал не добавляем (решение заказчика) — только отбор, десктоп (AudioJournalForm) и веб (/rollers):
-- фильтр сущности «Рекламный ролик» (iEntity 20) общий для обоих.
--   1. Rollers: параметр @rolActionTypeID tinyint = NULL (NULL — все типы); отбор по Roller.rolActionTypeID.
--      Остальные вызовы процедуры (RollerIUD, объектные выборки роликов, медиаплан) параметр не передают — не меняются.
--   2. RollerFilter: третья таблица — типы роликов из iRollerActionType (id, name); алиас таблицы 'rolActionType' (iTableAlias).
--      Те же имя и формат, что у списка в паспорте ролика (RollerPassport, 4-я таблица).
--   3. iEntity 20 (filter): строка <lookup caption="Тип ролика:" name="rolActionTypeID" source="rolActionType"/> после «Предмет рекламы».
--      Подпись «Тип ролика:» уже переведена на испанский (Tipo de spot:), новых строк перевода нет.
-- В любое время. Новые qd2 и веб не нужны: фильтр строится из метаданных. Метаданные читаются при входе/запуске: открытым окнам
-- qd2 перезайти; уже запущенному вебу, если поле не появилось, — перезапуск службы (на ArtvisDev проверен только запуск веба заново).
-- Идемпотентен. У Rollers добавлен только необязательный последний параметр, прежние вызовы не меняются; права (EXECUTE для PUBLIC) при CREATE OR ALTER сохраняются.
SET NOCOUNT ON;
GO
IF OBJECT_ID(N'dbo.iRollerActionType') IS NULL OR OBJECT_ID(N'dbo.RollerFilter') IS NULL OR OBJECT_ID(N'dbo.Rollers') IS NULL
BEGIN
	RAISERROR(N'119: нет iRollerActionType, RollerFilter или Rollers. Ничего не изменено.', 16, 1);
	SET NOEXEC ON;
END
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROC [dbo].[Rollers]
(
@firmID smallint = NULL,
@rollerID int = NULL,
@createDateStart DATETIME = null,
@createDateFinish DATETIME = null,
@rollerName NVARCHAR(32) = NULL,
@rollerCheckName NVARCHAR(32) = NULL,
@ShowActive BIT = 1,
@ShowInactive BIT = 0,
@isCommonOnly BIT = 0,
@showSimpleRollers BIT = 1,
@withoutID int = null,
@showUsed BIT = 1,
@showUnused BIT = 1,
@advertTypeID smallint = NULL,
@showMuteRollers bit = 1,
@rolActionTypeID tinyint = NULL
)
WITH EXECUTE AS OWNER
AS
SET NOCOUNT ON
CREATE TABLE #Roller(rollerID int)

If @rollerID Is Not Null
	INSERT INTO #Roller Values(@rollerID)
Else
	Begin
	if @showUnused != 0 or @showUsed != 0
	begin
		INSERT INTO #Roller
		SELECT 
			r.rollerID 
		FROM 
			[Roller] r
			LEFT JOIN Firm f ON f.firmID = r.firmID
			LEFT JOIN AdvertType advt on advt.advertTypeID = r.advertTypeID
		where
			r.rollerID = Coalesce(@rollerID, r.rollerID) AND
			((@ShowActive = 1 AND r.[isEnabled] = 1) OR (@ShowInactive = 1 AND r.[isEnabled] = 0)) and
			r.[createDate] >= COALESCE(@createDateStart, r.[createDate]) AND
			r.[createDate] <= DATEADD(DAY, 1, COALESCE(@createDateFinish, r.[createDate])) and
			r.NAME LIKE ISNULL(@rollerName, '%') + '%' AND 
			r.NAME LIKE '%' + ISNULL(@rollerCheckName, '%') + '%'
			And (@firmID IS NULL OR (r.[firmID] = @firmID))
			AND (@isCommonOnly = 0 OR r.[isCommon] = 1)
			AND (@showSimpleRollers = 1 OR r.[rolActionTypeID] <> 1)
			AND (@rolActionTypeID IS NULL OR r.[rolActionTypeID] = @rolActionTypeID)
			and (@withoutID is null or (r.rollerID <> @withoutID))
			And (@advertTypeID IS NULL OR (r.advertTypeID = @advertTypeID OR advt.parentID = @advertTypeID))
			And r.parentID Is Null
		ORDER BY 
			r.name
	end

	if @showUsed = 1 and @showUnused = 0
		begin
			delete from r
			from #Roller r
				left join (
					select distinct i.rollerId from Issue i where i.rollerID is not null
					union 
					select distinct mi.rollerId from ModuleIssue mi where mi.rollerID is not null
					union 
					select distinct mpl.rollerId from ModulePriceList mpl where mpl.rollerID is not null
					union 
					select distinct pmi.rollerId from PackModuleIssue pmi where pmi.rollerID is not null
					union 
					select distinct pmpl.rollerId from PackModulePriceList pmpl where pmpl.rollerID is not null
				) as x on r.rollerID = x.rollerID
			where x.rollerID is null 
		end
	else if @showUsed = 0 and @showUnused = 1
		begin
			delete from r
			from #Roller r
				left join (
					select distinct i.rollerId from Issue i where i.rollerID is not null
					union 
					select distinct mi.rollerId from ModuleIssue mi where mi.rollerID is not null
					union 
					select distinct mpl.rollerId from ModulePriceList mpl where mpl.rollerID is not null
					union 
					select distinct pmi.rollerId from PackModuleIssue pmi where pmi.rollerID is not null
					union 
					select distinct pmpl.rollerId from PackModulePriceList pmpl where pmpl.rollerID is not null
				) as x on r.rollerID = x.rollerID
			where x.rollerID is not null
		end
	End
/*
declare @showMuteRollers bit 
set @showMuteRollers = case when @rollerID is not null then 1 else 0 end 
*/
EXEC sl_Rollers @showMuteRollers = @showMuteRollers
GO

CREATE OR ALTER PROC [dbo].[RollerFilter]
WITH EXECUTE AS OWNER
AS
Set Nocount ON

-- 1. Roller types
SELECT [rolTypeID] as id, [name] FROM [iRolType] ORDER BY [name]

-- 2. Firm
CREATE TABLE #Firm(firmID int)
INSERT INTO #Firm(firmID)
SELECT DISTINCT firmID FROM roller

Exec sl_Firms

-- 3. Roller action types (фильтр «Тип ролика»; формат id/name, как в паспорте ролика)
SELECT rat.rolActionTypeID AS id, rat.name FROM dbo.iRollerActionType rat ORDER BY rat.name
GO

-- Алиас третьей таблицы RollerFilter (имена таблиц набора задаются позиционно через iTableAlias).
DECLARE @spID int = (SELECT TOP 1 storedProcedureID FROM iStoredProcedure WHERE name = N'RollerFilter');
IF @spID IS NULL
	RAISERROR(N'119: RollerFilter не найдена в iStoredProcedure. Алиас не добавлен.', 16, 1);
ELSE IF NOT EXISTS (SELECT 1 FROM iTableAlias WHERE storedProcedureID = @spID AND position = 3)
BEGIN
	INSERT INTO iTableAlias (storedProcedureID, position, name) VALUES (@spID, 3, N'rolActionType');
	PRINT N'iTableAlias: RollerFilter, таблица 3 = rolActionType.';
END
ELSE IF NOT EXISTS (SELECT 1 FROM iTableAlias WHERE storedProcedureID = @spID AND position = 3 AND name = N'rolActionType')
	RAISERROR(N'119: у RollerFilter таблица 3 уже названа иначе — проверьте iTableAlias вручную.', 16, 1);
GO

-- Строка фильтра в метаданных сущности «Рекламный ролик».
DECLARE @filter nvarchar(max) = (SELECT CAST([filter] AS nvarchar(max)) FROM iEntity WHERE entityID = 20 AND tableName = N'roller');
DECLARE @anchor nvarchar(200) = N'name="advertTypeID" entity="adverttype" relationScenario="Предметы рекламы"/>';
IF @filter IS NULL
	RAISERROR(N'119: iEntity 20 (Roller) не найдена. Фильтр не изменён.', 16, 1);
ELSE IF CHARINDEX(N'rolActionTypeID', @filter) > 0
	PRINT N'Фильтр «Тип ролика» уже есть — ничего не делаем.';
ELSE IF CHARINDEX(@anchor, @filter) = 0
	RAISERROR(N'119: в фильтре iEntity 20 нет строки «Предмет рекламы» — фильтр не изменён, добавьте строку вручную.', 16, 1);
ELSE
BEGIN
	SET @filter = REPLACE(@filter, @anchor, @anchor + NCHAR(13) + NCHAR(10) + NCHAR(9) + NCHAR(9)
		+ N'<lookup caption="Тип ролика:" name="rolActionTypeID" source="rolActionType"/>');
	UPDATE iEntity SET [filter] = @filter WHERE entityID = 20 AND tableName = N'roller';
	PRINT N'Фильтр «Тип ролика» добавлен.';
END
GO

IF CHARINDEX(N'@rolActionTypeID', ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.Rollers')), N'')) > 0
	AND CHARINDEX(N'iRollerActionType', ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.RollerFilter')), N'')) > 0
	AND EXISTS (SELECT 1 FROM iTableAlias a JOIN iStoredProcedure p ON p.storedProcedureID = a.storedProcedureID
				WHERE p.name = N'RollerFilter' AND a.position = 3 AND a.name = N'rolActionType')
	AND EXISTS (SELECT 1 FROM iEntity WHERE entityID = 20 AND CAST([filter] AS nvarchar(max)) LIKE N'%name="rolActionTypeID"%')
	PRINT N'ГОТОВО: фильтр «Тип ролика» в журнале роликов.';
ELSE
	RAISERROR(N'119: не всё применено — см. сообщения выше.', 16, 1);
GO
-- Снять режим «не выполнять», если его включила защита в начале.
SET NOEXEC OFF;
GO

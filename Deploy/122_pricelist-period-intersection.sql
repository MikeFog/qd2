-- Проверка пересечения периодов прайс-листов: прайс, целиком накрывающий существующий, больше не проходит (20.12.2026).
-- Было: (@startDate between startDate and finishDate Or @finishDate between startDate and finishDate) - проверялись только
-- начало и конец нового периода, поэтому новый период 01.01-31.01 поверх существующего 10.01-20.01 сохранялся, и на одни
-- дни получалось два прайс-листа. Стало: startDate <= @finishDate and finishDate >= @startDate (общий случай пересечения).
-- Меняется во всех трёх процедурах с одинаковой проверкой (отказ тот же - PLPeriodIntersection):
--   PricelistIUD            - прайс-листы радиостанции (AddItem, UpdateItem, Clone);
--   PackModulePricelistIUD  - прайс-листы пакетного модуля;
--   sponsorPLIUD            - прайс-листы спонсорской программы.
-- Данные не меняются. Существующих пересечений на копиях Artvis, Tumen и ArtvisDev нет (проверено 20.12.2026),
-- поэтому правка ничего не блокирует; если на проде они есть, откажет только изменение или клон такого прайс-листа.
-- Остальной текст процедур - актуальный из ArtvisDB/dbo/Stored Procedures (сверен с копией прода Artvis 20.12.2026). Идемпотентен (CREATE OR ALTER).
-- Не перезапускать после него старые скрипты, несущие эти процедуры (pricelist-clone-modes-deploy.sql, pricelist-clone-per-weekday-deploy.sql,
-- tariff-clone-full-attributes-deploy.sql, Deploy/30_sponsor-pricelist-save.sql).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 122_pricelist-period-intersection.sql

SET NOCOUNT ON;
GO
IF OBJECT_ID(N'dbo.PricelistIUD') IS NULL OR OBJECT_ID(N'dbo.PackModulePricelistIUD') IS NULL OR OBJECT_ID(N'dbo.sponsorPLIUD') IS NULL
BEGIN
	RAISERROR(N'122: нет одной из процедур PricelistIUD, PackModulePricelistIUD, sponsorPLIUD. Ничего не изменено.', 16, 1);
	SET NOEXEC ON;
END
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO
CREATE OR ALTER PROCEDURE [dbo].[PricelistIUD]
(
@pricelistID smallint OUT,
@massmediaID smallint = NULL, -- в случае Clone тут будет ID радиостанции куда надо клонировать выбранный прайслист
@startDate datetime = NULL,
@finishDate datetime = NULL,
@broadcastStart smalldatetime = '19000101',
@extraChargeFirstRoller tinyint = NULL,
@extraChargeSecondRoller tinyint = NULL,
@extraChargeLastRoller tinyint = NULL,
@actionName varchar(32),
@cloneMode tinyint = 2 -- только для Clone: 1 — тарифы один в один, 2 — с учётом правок рекламных окон, 3 — гибрид: тарифы «только для модулей» один в один, остальные как в 2
)
WITH EXECUTE AS OWNER
AS
SET NOCOUNT ON
IF @actionName IN('AddItem', 'UpdateItem', 'Clone') BEGIN
	IF @startDate > @finishDate BEGIN
		RAISERROR('StartFinishDateError', 16, 1)
		RETURN
		end

--	IF (@actionName <> 'UpdateItem')
--	BEGIN 
	IF EXISTS(
		SELECT * FROM Pricelist	
		WHERE 
			startDate <= @finishDate and finishDate >= @startDate and
			massmediaID = @massmediaID and 
			( @actionName IN('AddItem', 'Clone') or @pricelistID <> pricelistID)
		) BEGIN
		RAISERROR('PLPeriodIntersection', 16, 1)
		RETURN
		END
	END
--	END

IF @actionName = 'Clone' AND ISNULL(@cloneMode, 0) NOT IN (1, 2, 3) BEGIN
	RAISERROR('InternalError', 16, 1)
	RETURN
END

IF @actionName In ('AddItem', 'Clone') BEGIN
	INSERT INTO [Pricelist](massmediaID, startDate, finishDate, broadcastStart, [extraChargeFirstRoller], [extraChargeSecondRoller], [extraChargeLastRoller])
	VALUES(@massmediaID, @startDate, @finishDate, @broadcastStart, @extraChargeFirstRoller, @extraChargeSecondRoller, @extraChargeLastRoller)

	Declare @oldPricelistId smallint
	Set @oldPricelistId = @PricelistID

	if @@rowcount <> 1
	begin
		raiserror('InternalError', 16, 1)
		return 
	end 

	SET @PricelistID = SCOPE_IDENTITY()

	If @actionName = 'Clone' Begin
		-- Соответствие исходный тариф -> тариф-клон (нужно для клонирования
		-- TariffUnion). Один исходный тариф может дать несколько клонов (см. ниже),
		-- mask — набор дней недели клона: бит 0 = понедельник ... бит 6 = воскресенье.
		DECLARE @tariffMap TABLE (oldTariffID int NOT NULL, newTariffID int PRIMARY KEY, mask int NOT NULL)

		-- Состояние каждого тарифа по каждому дню недели, на который он действует:
		-- время выхода, цена, длительность из ПОСЛЕДНЕГО сгенерированного окна ЭТОГО
		-- дня недели (день недели — по dayOriginal, то есть по эфирным суткам).
		-- Смотрим на 4 недели назад от последнего окна тарифа: этого хватает, чтобы
		-- нашлось окно на каждый день недели, а поиск остаётся индексным.
		-- isDisabled не учитывается — отключённое окно всё равно выходит в эфир.
		-- Если окон на этот день нет вовсе — значения берутся из самого тарифа.
		-- Режим клонирования (@cloneMode):
		--   1 — тарифы один в один: окна не читаются, значения берутся из самих тарифов;
		--   2 — с учётом правок окон (описано выше);
		--   3 — гибрид: тарифы «только для модулей» (isForModuleOnly = 1) — как в режиме 1,
		--       все остальные — как в режиме 2. Клонируются все тарифы.
		-- rootID — начало цепочки TariffUnion (тариф вне цепочки — сам себе корень).
		DECLARE @tariffDay TABLE (
			oldTariffID int NOT NULL, dow tinyint NOT NULL, rootID int NOT NULL,
			[time] smalldatetime NOT NULL, price decimal(18, 2) NOT NULL,
			duration [dbo].[timeDuration] NOT NULL, duration_total [dbo].[timeDuration] NOT NULL,
			PRIMARY KEY (oldTariffID, dow))

		;WITH chain AS (
			SELECT t.tariffID, t.tariffID AS rootID
			FROM [Tariff] t
			WHERE t.pricelistID = @oldPricelistId
				AND NOT EXISTS (SELECT 1 FROM TariffUnion u WHERE u.tariffUnionID = t.tariffID)
			UNION ALL
			SELECT u.tariffUnionID, c.rootID
			FROM chain c
				JOIN TariffUnion u ON u.tariffID = c.tariffID
		)
		INSERT INTO @tariffDay (oldTariffID, dow, rootID, [time], price, duration, duration_total)
		SELECT t.tariffID, d.dow, c.rootID,
			COALESCE(CONVERT(smalldatetime, CONVERT(varchar(8), lw.windowDateActual, 108)), t.[time]),
			COALESCE(lw.price, t.[price]),
			COALESCE(lw.duration, t.[duration]),
			COALESCE(lw.duration_total, t.duration_total)
		FROM [Tariff] t
			JOIN chain c ON c.tariffID = t.tariffID
			CROSS APPLY (VALUES (0, t.[monday]), (1, t.[tuesday]), (2, t.[wednesday]), (3, t.[thursday]),
				(4, t.[friday]), (5, t.[saturday]), (6, t.[sunday])) d(dow, isOn)
			LEFT JOIN (
				SELECT w.tariffId, w.dow, w.windowDateActual, w.price, w.duration, w.duration_total
				FROM (
					SELECT tw.tariffId, DATEDIFF(DAY, '19000101', tw.dayOriginal) % 7 AS dow, -- 01.01.1900 — понедельник
						tw.windowDateActual, tw.price, tw.duration, tw.duration_total,
						ROW_NUMBER() OVER (PARTITION BY tw.tariffId, DATEDIFF(DAY, '19000101', tw.dayOriginal) % 7
							ORDER BY tw.dayOriginal DESC, tw.windowDateOriginal DESC) AS rn
					FROM [Tariff] t2
						CROSS APPLY (SELECT MAX(x.dayOriginal) AS lastDay FROM [TariffWindow] x WHERE x.tariffId = t2.tariffID) ld
						JOIN [TariffWindow] tw ON tw.tariffId = t2.tariffID AND tw.dayOriginal >= DATEADD(DAY, -27, ld.lastDay)
					WHERE t2.pricelistID = @oldPricelistId AND @cloneMode <> 1
						AND NOT (@cloneMode = 3 AND t2.isForModuleOnly = 1)
				) w
				WHERE w.rn = 1
			) lw ON lw.tariffId = t.tariffID AND lw.dow = d.dow
		WHERE t.pricelistID = @oldPricelistId AND d.isOn = 1

		-- Клонируем тарифы. Дни недели одного тарифа, у которых состояние совпало,
		-- образуют ОДИН тариф-клон; если состояние различается — тариф делится на
		-- несколько клонов с непересекающимися наборами дней.
		-- Тарифы, связанные через TariffUnion, должны иметь одинаковые наборы дней
		-- (инвариант цепочки), поэтому день различается для всей цепочки сразу:
		-- сигнатура дня (sig) склеена из состояний всех тарифов цепочки. Так, если
		-- разделился тариф, разделяется и его продолжение — и клоны сопоставляются 1:1.
		MERGE INTO [Tariff] AS tgt
		USING (
			SELECT
				g.oldTariffID, g.[time], g.mask, g.[price], g.[duration], g.duration_total,
				t.[comment], t.[isForModuleOnly], t.[maxCapacity],
				t.needExt, t.needInJingle, t.needOutJingle, t.suffix,
					t.blockTypeID, t.notEarly, t.notLater, t.openBlock, t.openPhonogram
			FROM (
				SELECT s.oldTariffID, s.sig,
					MAX(s.[time]) AS [time], MAX(s.price) AS price,
					MAX(s.duration) AS duration, MAX(s.duration_total) AS duration_total,
					SUM(POWER(2, s.dow)) AS mask
				FROM (
					SELECT td.*,
						(SELECT CONCAT(x.oldTariffID, '/', CONVERT(varchar(8), x.[time], 108), '/', x.price, '/', x.duration, '/', x.duration_total, ';')
						 FROM @tariffDay x
						 WHERE x.rootID = td.rootID AND x.dow = td.dow
						 ORDER BY x.oldTariffID
						 FOR XML PATH('')) AS sig
					FROM @tariffDay td
				) s
				GROUP BY s.oldTariffID, s.sig
			) g
				JOIN [Tariff] t ON t.tariffID = g.oldTariffID
		) AS src
		ON 1 = 0
		WHEN NOT MATCHED THEN
			INSERT ([pricelistID], [time], [monday], [tuesday], [wednesday], [thursday], [friday], [saturday], [sunday], [price], [duration], [comment], [isForModuleOnly], [maxCapacity], needExt, needInJingle, needOutJingle, suffix, duration_total, blockTypeID, notEarly, notLater, openBlock, openPhonogram)
			VALUES (@PricelistID, src.[time],
				CASE WHEN src.mask & 1 <> 0 THEN 1 ELSE 0 END, CASE WHEN src.mask & 2 <> 0 THEN 1 ELSE 0 END,
				CASE WHEN src.mask & 4 <> 0 THEN 1 ELSE 0 END, CASE WHEN src.mask & 8 <> 0 THEN 1 ELSE 0 END,
				CASE WHEN src.mask & 16 <> 0 THEN 1 ELSE 0 END, CASE WHEN src.mask & 32 <> 0 THEN 1 ELSE 0 END,
				CASE WHEN src.mask & 64 <> 0 THEN 1 ELSE 0 END,
				src.[price], src.[duration], src.[comment], src.[isForModuleOnly], src.[maxCapacity], src.needExt, src.needInJingle, src.needOutJingle, src.suffix, src.duration_total,
					src.blockTypeID, src.notEarly, src.notLater, src.openBlock, src.openPhonogram)
		OUTPUT src.oldTariffID, inserted.tariffID, src.mask INTO @tariffMap (oldTariffID, newTariffID, mask);

		-- Продолжения переносим между клонами с одинаковым набором дней.
		INSERT INTO TariffUnion (tariffID, tariffUnionID)
		SELECT m1.newTariffID, m2.newTariffID
		FROM TariffUnion tu
			JOIN @tariffMap m1 ON m1.oldTariffID = tu.tariffID
			JOIN @tariffMap m2 ON m2.oldTariffID = tu.tariffUnionID AND m2.mask = m1.mask
	End
	
	Exec Pricelists @pricelistID = @pricelistID
END
ELSE IF @actionName = 'DeleteItem' 
	DELETE FROM [Pricelist] WHERE PricelistID = @PricelistID
ELSE IF @actionName = 'UpdateItem' BEGIN
	DECLARE @tariffWindowStart DATETIME,
		@tariffWindowEnd DATETIME,
		@broadcastOld SMALLDATETIME

	SELECT @broadcastOld = [broadcastStart] FROM [Pricelist] WHERE [pricelistID] = @pricelistID

	IF EXISTS(SELECT * 
		FROM [Tariff] t 
			INNER JOIN [TariffWindow] tw ON tw.[tariffId] = t.tariffID
		WHERE t.pricelistID = @pricelistID
			AND ((t.TIME < @broadcastOld AND t.TIME >= @broadcastStart) 
				OR (t.TIME > @broadcastOld AND t.TIME < @broadcastStart)))
	BEGIN
		RAISERROR ('UpdatePriceListBroadcastFaild', 16, 1)
		RETURN
	END

	SELECT @tariffWindowStart = MIN([TariffWindow].dayOriginal), @tariffWindowEnd = MAX([TariffWindow].dayOriginal) 
		FROM 
			[TariffWindow]
		INNER JOIN [Tariff] ON [TariffWindow].[tariffId] = [Tariff].[tariffID]
			AND tariff.[pricelistID] = @pricelistID 
		
	IF ((@startDate BETWEEN @tariffWindowStart AND @tariffWindowEnd AND @startDate <> @tariffWindowStart) OR 
			(DATEADD(DAY, 1, @finishDate) BETWEEN @tariffWindowStart AND @tariffWindowEnd AND @finishDate <> @tariffWindowEnd))
	BEGIN
		RAISERROR ('UpdateTariffWindowFaild', 16, 1)
		RETURN
	END
	
	if exists(select * from ModulePriceList mpl where mpl.priceListID = @pricelistID and (mpl.startDate < @startDate or mpl.finishDate > @finishDate))
	begin 
		RAISERROR ('CannoChangePriceListDatesUsesInModule', 16, 1)
		RETURN
	end 
	
	UPDATE	
		[Pricelist]
	SET			
		startDate = @startDate, 
		finishDate = @finishDate,
		broadcastStart = @broadcastStart,
		extraChargeFirstRoller = @extraChargeFirstRoller,
		extraChargeSecondRoller = @extraChargeSecondRoller,
		extraChargeLastRoller = @extraChargeLastRoller
	WHERE		
		pricelistID = @pricelistID

	Exec Pricelists @pricelistID = @pricelistID
END
GO





CREATE OR ALTER PROCEDURE [dbo].[PackModulePricelistIUD]
(
@pricelistID smallint OUT,
@sourcePricelistID SMALLINT = NULL,
@packModuleID smallint = NULL,
@startDate datetime = NULL,
@finishDate datetime = NULL,
@price decimal(18,2) = NULL,
@extraChargeFirstRoller TINYINT,
@extraChargeSecondRoller TINYINT,
@extraChargeLastRoller TINYINT,
@rollerID INT = NULL, 
@actionName varchar(32)
)
WITH EXECUTE AS OWNER
AS
SET NOCOUNT ON

DECLARE @msg Varchar(4000)

IF @actionName IN('AddItem', 'UpdateItem', 'Clone') BEGIN
	IF @startDate > @finishDate BEGIN
		RAISERROR('StartFinishDateError', 16, 1)
		RETURN
	END

	IF EXISTS(
		SELECT * FROM PackModulePricelist	
		WHERE 
			startDate <= @finishDate and finishDate >= @startDate and
			(IsNull(@pricelistID, 0) <> pricelistID OR @actionName <> 'UpdateItem') and
			packModuleID = @packModuleID
		) BEGIN
		RAISERROR('PLPeriodIntersection', 16, 1)
		RETURN
	END
END

if @actionName = 'Clone'
begin 
	declare @sourceCount int, @cloneCount int 
	select @sourceCount = count(*) from PackModuleContent where pricelistID = @sourcePricelistID
		
	SELECT @cloneCount = count(*)
	FROM
		[PackModuleContent] pmc
		inner join ModulePriceList mpl on pmc.moduleID = mpl.moduleID
			and mpl.startDate <= @startDate and mpl.finishDate >= @finishDate
	WHERE 
		pmc.[pricelistID] = @sourcePricelistID
	
	if @sourceCount <> @cloneCount
	begin 
		RAISERROR('CannotClonePackModulePriceList', 16, 1)
		RETURN
	end 
end 

IF @actionName IN('AddItem', 'Clone') BEGIN
	INSERT INTO [PackModulePricelist]
		(packModuleID, startDate, finishDate, [price], [extraChargeFirstRoller],
			[extraChargeSecondRoller],[extraChargeLastRoller], [rollerID])
	VALUES(@packModuleID, @startDate, @finishDate, @price, @extraChargeFirstRoller,
			@extraChargeSecondRoller, @extraChargeLastRoller, @rollerID)

	if @@rowcount <> 1
	begin
		raiserror('InternalError', 16, 1)
		return 
	end 

	SET @pricelistID = SCOPE_IDENTITY()
	
	if (@actionName = 'Clone') begin
		INSERT INTO [PackModuleContent] ([pricelistID],[moduleID],[modulePriceListID]) 
		SELECT @pricelistID, pmc.[moduleID], mpl.modulePriceListID
		FROM
			[PackModuleContent] pmc
			inner join ModulePriceList mpl on pmc.moduleID = mpl.moduleID
				and mpl.startDate <= @startDate and mpl.finishDate >= @finishDate
		WHERE 
			pmc.[pricelistID] = @sourcePricelistID
	end
	
	EXEC PackModulePricelists @pricelistID = @pricelistID 
END
ELSE IF @actionName = 'DeleteItem' 
	DELETE FROM [PackModulePricelist] WHERE pricelistID = @pricelistID
ELSE IF @actionName = 'UpdateItem' BEGIN
	IF EXISTS(SELECT 1 FROM [dbo].[PackModuleIssue] WHERE pricelistID = @pricelistID) BEGIN
		-- Если прайс-лист используется в рекламной кампании, то менять можно только дату окончания
		Declare 
			@priceCurrent decimal(18,2),
			@extraChargeFirstRollerCurrent TINYINT,
			@extraChargeSecondRollerCurrent TINYINT,
			@extraChargeLastRollerCurrent TINYINT,
			@rollerIDCurrent INT

		Select 
			@priceCurrent = price,
			@extraChargeFirstRollerCurrent = extraChargeFirstRoller,
			@extraChargeSecondRollerCurrent = extraChargeSecondRoller,
			@extraChargeLastRollerCurrent = extraChargeLastRoller,
			@rollerIDCurrent = rollerID
		From 
			[PackModulePricelist]
		WHERE		
			pricelistID = @pricelistID

		If	@priceCurrent != @price Or
			@extraChargeFirstRollerCurrent != @extraChargeFirstRoller Or
			@extraChargeSecondRollerCurrent != @extraChargeSecondRoller Or
			@extraChargeLastRollerCurrent != @extraChargeLastRoller Or
			IsNull(@rollerIDCurrent, 0) != IsNull(@rollerID, 0) Or
			exists(select * 
					from PackModuleIssue mi 
					where mi.pricelistID = @priceListID
						and (mi.issueDate < @startDate or mi.issueDate > @finishDate) )
	begin
		raiserror('PackModulePriceListInUse', 16, 1)
		return
	end
	END

	UPDATE	
		[PackModulePricelist]
	SET			
		startDate = @startDate, 
		finishDate = @finishDate,
		[price] = @price,
		[extraChargeFirstRoller] = @extraChargeFirstRoller,
		[extraChargeSecondRoller] = @extraChargeSecondRoller,			
		[extraChargeLastRoller] = @extraChargeLastRoller,
		[rollerID] = @rollerID
	WHERE		
		pricelistID = @pricelistID

	EXEC PackModulePricelists @pricelistID = @pricelistID 
END
GO












/*
Parameters:
@basePricelistID
Tariff table for new pricelist will be populated base on tariffs from @basePricelistID
Modified by: Denis Gladkikh (dgladkikh@fogsoft.ru) 17.09.2008
*/

CREATE OR ALTER PROCEDURE [dbo].[sponsorPLIUD]
(
@pricelistID smallint = NULL,
@sponsorProgramID smallint = NULL,
@startDate datetime = NULL,
@finishDate datetime = NULL,
@broadcastStart smalldatetime = null, -- не используется: колонку не пишем (broadcastStart, docs/broadcast-start.md [SQL-BS-02])
@bonus smallint = NULL,
@isStandAlone BIT = 0,
@actionName varchar(32)
)
WITH EXECUTE AS OWNER
AS
SET NOCOUNT ON
IF @actionName IN('AddItem', 'UpdateItem', 'Clone') BEGIN
	IF @startDate > @finishDate BEGIN
		RAISERROR('StartFinishDateError', 16, 1)
		RETURN
		END

	IF EXISTS(
		SELECT * 
			FROM SponsorProgramPricelist	
		WHERE 
			startDate <= @finishDate and finishDate >= @startDate and
			(IsNull(@pricelistID, 0) <> pricelistID Or @actionName <> 'UpdateItem') and
			sponsorProgramID = @sponsorProgramID
		) BEGIN
		RAISERROR('PLPeriodIntersection', 16, 1)
		RETURN
		END
	END

IF @actionName In ('AddItem', 'Clone') BEGIN
	Declare @basePricelistID smallint
	SET @basePricelistID = @pricelistID

	INSERT INTO [SponsorProgramPricelist] WITH (TABLOCKX) 
	(sponsorProgramID, startDate, finishDate, bonus, isStandAlone)
	VALUES(@sponsorProgramID, @startDate, @finishDate, @bonus, @isStandAlone)

	if @@rowcount <> 1
	begin
		raiserror('InternalError', 16, 1)
		return 
	end 

	SET @pricelistID = SCOPE_IDENTITY()
	
	IF @actionName = 'Clone' Begin
		-- Clone tariff list
		INSERT INTO [SponsorTariff]([pricelistID], [time], [monday], [tuesday], [wednesday], [thursday], [friday], [saturday], [sunday], [price], [duration], [comment], [isAlive], [path], [suffix], [needExt], [needInJingle], [needOutJingle])
		SELECT @pricelistID, [time], [monday], [tuesday], [wednesday], [thursday], [friday], [saturday], [sunday], [price], [duration], [comment], [isAlive], [path], [suffix], [needExt], [needInJingle], [needOutJingle]
		FROM [SponsorTariff]
		WHERE pricelistID = @basePricelistID

		End

	EXEC SponsorPricelists @pricelistID = @pricelistID
	END
ELSE IF @actionName = 'DeleteItem'
	DELETE FROM [SponsorProgramPricelist] WHERE pricelistID = @pricelistID
ELSE IF @actionName = 'UpdateItem' BEGIN
	Declare @oldStartDate datetime, @oldFinishDate datetime
	SELECT @oldStartDate = startDate, @oldFinishDate = finishDate FROM [SponsorProgramPricelist] WHERE pricelistID = @pricelistID

	-- если поменяли даты, то они не должны уходить за границы созданных рекламных кампаний
	if (@oldStartDate <> @startDate or @oldFinishDate <> @finishDate)
		and exists(select * from [dbo].[ProgramIssue] pi INNER JOIN [SponsorTariff] t On t.tariffID = pi.tariffID
					where t.pricelistID = @pricelistID
						and (pi.issueDate < @startDate or pi.issueDate >= DateAdd(DAY, 1, @finishDate)) )
	begin 
		raiserror('SponsorPricelistInUse', 16, 1)
		return
	end 

	UPDATE	
		[SponsorProgramPricelist]
	SET			
		sponsorProgramID = @sponsorProgramID, 
		startDate = @startDate, 
		finishDate = @finishDate, 
		bonus = @bonus,
		isStandAlone = @isStandAlone
	WHERE		
		pricelistID = @pricelistID

	EXEC SponsorPricelists @pricelistID = @pricelistID
	END
GO

SET NOEXEC OFF;
GO
IF (SELECT COUNT(*) FROM sys.sql_modules WHERE object_id IN (OBJECT_ID(N'dbo.PricelistIUD'), OBJECT_ID(N'dbo.PackModulePricelistIUD'), OBJECT_ID(N'dbo.sponsorPLIUD')) AND definition LIKE N'%startDate <= @finishDate and finishDate >= @startDate%') <> 3
	RAISERROR(N'122: новая проверка пересечения не найдена в одной из процедур.', 16, 1);
GO
PRINT N'ГОТОВО: проверка пересечения периодов прайс-листов: PricelistIUD, PackModulePricelistIUD, sponsorPLIUD';
GO

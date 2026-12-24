-- Веб, статистика: диаграммы над таблицей (кольцо в «Сводном», столбцы в «За период (с разбивкой по месяцам)»).
-- stat_VolumeOfRealizationByMonth3 дополнительно отдаёт год и номер месяца (periodYear, periodMonth): «Период» — готовая
-- подпись, даты в ней нет. Суммы, строки и отбор прежние. Колонок нет в iEntityAttribute, поэтому в таблице веба и
-- десктопа они не видны. Испанские подписи диаграмм — в iTranslation.
--
-- Идемпотентен. Накатить до веб-сборки с диаграммами: без него столбцов по месяцам не будет, всё остальное работает.
-- Клиент не нужен; после наката перезапустить веб (переводы читаются при старте).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 126_stat-charts.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE [dbo].[stat_VolumeOfRealizationByMonth3]
(
    @StartDay DATETIME = NULL,
    @FinishDay DATETIME = NULL,
    @FirmID smallint = NULL, 
    @headCompanyID smallint = NULL, 
    @MassmediaID smallint = NULL, 
    @PaymentTypeID smallint = NULL,
    @CampaignTypeID tinyint = NULL,
    @ManagerID smallint = NULL,
    @AgencyID smallint = NULL, 
    @massmediaGroupID int = NULL,
    @advertTypeID smallint = NULL,
    @IsGroupByMassmedia bit = 0,
    @IsGroupByPaymentType bit = 0,
    @IsGroupByCampaignType bit = 0,
    @IsGroupByManager bit = 0,
    @IsGroupByAgency bit = 0,
    @IsGroupByFirm bit = 0,
    @IsGroupByHeadCompany bit = 0, 
    @IsGroupByMassmediaGroupType bit = 0,
    @IsGroupByAdvertType bit = 0,
    @IsGroupByAdvertTypeTop bit = 0,
    @ShowWhite bit = 1,
    @ShowBlack bit = 1,
    @loggedUserID smallint,
    @languageCode VARCHAR(10) = 'ru' -- язык интерфейса веба (docs/tasks/web-i18n.md); десктоп не передаёт
)
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    -- «Январь 2026 г.»: месяц — данные (iMonthName), шаблон подписи — перевод.
    DECLARE @tPeriod NVARCHAR(200) = dbo.fn_Translate(@languageCode, N'{0} {1} г.');

    IF @IsGroupByHeadCompany = 1 SET @IsGroupByFirm = 0;

    IF @StartDay IS NULL OR @FinishDay IS NULL
    BEGIN
        RAISERROR('FilterStartFinishDays', 16, 1);
        RETURN;
    END

    SET @StartDay  = dbo.ToShortDate(@StartDay);
    SET @FinishDay = dbo.ToShortDate(@FinishDay);

    --------------------------------------------------------------------
    -- Источник данных: 1:1 с fn_statGetPriceByMonth
    --------------------------------------------------------------------
    CREATE TABLE #Campaign
    (
        y smallint NOT NULL,
        m tinyint NOT NULL,
        campaignID int NOT NULL, 
        advertTypeID smallint NULL,
        actionID int NOT NULL, 
        massmediaID smallint NOT NULL, 
        paymentTypeID smallint NOT NULL, 
        campaignTypeID tinyint NOT NULL, 
        agencyID smallint NULL,
        startDate datetime NOT NULL,
        finishDate datetime NOT NULL,
        finalPrice decimal(18,2) NULL,
        userID smallint NOT NULL,
        firmID smallint NOT NULL,
        discount decimal(9,4) NULL,
        massmediaGroupID int NULL,
        price decimal(18,2) NOT NULL
    );

    INSERT INTO #Campaign
    EXEC dbo.stat_GetPriceByMonth_proc
         @StartDay,
         @FinishDay,
         @loggedUserID;

    CREATE UNIQUE CLUSTERED INDEX IX_Campaign
        ON #Campaign (y, m, campaignID, massmediaID, advertTypeID);

    --------------------------------------------------------------------
    -- output ---------------------------------------------------------
    --------------------------------------------------------------------
    DECLARE @SQLString NVARCHAR(MAX), @IsStarted int;

    SET @SQLString = N'
DECLARE @Summa decimal(18,2);
SET @Summa = 0;

SELECT @Summa = ISNULL(SUM(d.price), 0)
FROM #Campaign d
INNER JOIN Firm f ON f.firmId = d.firmId
';

    IF @ShowWhite = 0 OR @ShowBlack = 0
        SET @SQLString += N'INNER JOIN Paymenttype pt ON d.PaymentTypeID = pt.PaymenttypeID
';

    IF @advertTypeID IS NOT NULL OR @IsGroupByAdvertTypeTop <> 0
        SET @SQLString += N'LEFT JOIN AdvertType at ON at.advertTypeID = d.advertTypeID
';

    SET @SQLString += N'WHERE 1=1
';

    IF @ShowWhite = 0 AND @ShowBlack <> 0 SET @SQLString += N' AND pt.isHidden <> 0
';
    IF @ShowBlack = 0 AND @ShowWhite <> 0 SET @SQLString += N' AND pt.isHidden = 0
';
    IF @FirmID IS NOT NULL SET @SQLString += N' AND d.firmID = @FirmID
';
    IF @headCompanyID IS NOT NULL SET @SQLString += N' AND f.headCompanyID = @headCompanyID
';
    IF @MassmediaID IS NOT NULL SET @SQLString += N' AND d.massmediaID = @MassmediaID
';
    IF @PaymentTypeID IS NOT NULL SET @SQLString += N' AND d.paymentTypeID = @PaymentTypeID
';
    IF @CampaignTypeID IS NOT NULL SET @SQLString += N' AND d.campaignTypeID = @CampaignTypeID
';
    IF @ManagerID IS NOT NULL SET @SQLString += N' AND d.userID = @ManagerID
';
    IF @AgencyID IS NOT NULL SET @SQLString += N' AND d.agencyID = @AgencyID
';
    IF @massmediaGroupID IS NOT NULL SET @SQLString += N' AND d.massmediaGroupID = @massmediaGroupID
';
    IF @advertTypeID IS NOT NULL SET @SQLString += N' AND @advertTypeID IN(at.parentID, d.advertTypeID)
';

    --------------------------------------------------------------------
    -- SELECT часть
    --------------------------------------------------------------------
    SET @SQLString += N'
SELECT
    ROW_NUMBER() OVER(ORDER BY d.y, d.m) AS RowNum,
    REPLACE(REPLACE(@tPeriod, N''{0}'', MAX(iMonthName.name)), N''{1}'', CAST(d.[y] AS varchar)) AS [period],
    -- период числами — для диаграммы веба (StatChart); в iEntityAttribute колонок нет, таблица их не показывает
    d.y AS periodYear, d.m AS periodMonth,
';

    IF @IsGroupByMassmedia <> 0
        SET @SQLString += N'vMassMedia.NameWithGroup as mmName,  ';
    IF @IsGroupByFirm <> 0
        SET @SQLString += N'f.Name as firmName,';
    IF @IsGroupByHeadCompany <> 0
        SET @SQLString += N'hc.Name as head_company,';
    IF @IsGroupByManager <> 0
        SET @SQLString += N'COALESCE(u.LastName, '''') + COALESCE(SPACE(1) + u.FirstName, '''') as manager,';
    IF @IsGroupByAgency <> 0
        SET @SQLString += N'ag.Name as agencyName,';
    IF @IsGroupByPaymentType <> 0
        SET @SQLString += N'pt.Name as payment_type,';
    IF @IsGroupByCampaignType <> 0
        SET @SQLString += N'ct.Name as campaign_type,';
    IF @IsGroupByMassmediaGroupType <> 0
        SET @SQLString += N'mg.Name as massmedia_group,';
    IF @IsGroupByAdvertType <> 0
        SET @SQLString += N'adt.Name as adverttype,';
    IF @IsGroupByAdvertTypeTop <> 0
        SET @SQLString += N'atTop.Name as topAdverttype,';

    SET @SQLString += N'
    ISNULL(SUM(d.price), 0) as price,
    COUNT(DISTINCT d.actionID) as action_cnt,
    COUNT(DISTINCT f.headCompanyID) as headcompany_cnt,
	ISNULL(SUM(d.price), 0) / COUNT(DISTINCT d.actionID) as average_bill_action,
	ISNULL(SUM(d.price), 0) / COUNT(DISTINCT f.headCompanyID) as average_bill_head_company
FROM #Campaign d
INNER JOIN iMonthName ON d.m = iMonthName.number
INNER JOIN Firm f ON f.firmId = d.firmId
';

    -- JOIN’ы только при необходимости колонок/групп
    IF @IsGroupByMassmediaGroupType <> 0
        SET @SQLString += N'INNER JOIN MassmediaGroup mg ON d.massmediaGroupID = mg.massmediaGroupID
';
    IF @IsGroupByPaymentType <> 0 OR @ShowWhite = 0 OR @ShowBlack = 0
        SET @SQLString += N'INNER JOIN Paymenttype pt ON d.paymentTypeID = pt.paymentTypeID
';
    IF @IsGroupByCampaignType <> 0
        SET @SQLString += N'INNER JOIN iCampaignType ct ON d.campaignTypeID = ct.CampaignTypeID
';
    IF @IsGroupByMassmedia <> 0
        SET @SQLString += N'INNER JOIN vMassMedia ON d.massmediaID = vMassMedia.massmediaID
';
    IF @IsGroupByManager <> 0
        SET @SQLString += N'INNER JOIN [User] u ON d.userID = u.UserID
';
    IF @IsGroupByAgency <> 0
        SET @SQLString += N'INNER JOIN Agency ag ON d.AgencyID = ag.AgencyID
';
    IF @IsGroupByHeadCompany <> 0
        SET @SQLString += N'INNER JOIN HeadCompany hc ON f.headCompanyID = hc.headCompanyID
';
    IF @IsGroupByAdvertType <> 0
        SET @SQLString += N'LEFT JOIN AdvertType adt ON d.advertTypeID = adt.AdvertTypeID
';
    IF @IsGroupByAdvertTypeTop <> 0
        SET @SQLString += N'LEFT JOIN AdvertType adt2 ON d.advertTypeID = adt2.AdvertTypeID
LEFT JOIN AdvertType atTop ON adt2.parentID = atTop.AdvertTypeID
';

    -- фильтр "price <> 0" как у тебя
    SET @SQLString += N'WHERE d.price <> 0
';


	-- ===== APPLY SAME FILTERS AS FOR @Summa =====

	-- White/Black (используем pt, т.к. join pt у тебя уже добавляется когда надо)
	IF @ShowWhite = 0 AND @ShowBlack <> 0
		SET @SQLString += N' AND pt.isHidden <> 0
	';
	IF @ShowBlack = 0 AND @ShowWhite <> 0
		SET @SQLString += N' AND pt.isHidden = 0
	';
	IF @ShowWhite = 0 AND @ShowBlack = 0
		SET @SQLString += N' AND 1=0
	';

	IF @FirmID IS NOT NULL
		SET @SQLString += N' AND d.firmID = @FirmID
	';

	IF @headCompanyID IS NOT NULL
		SET @SQLString += N' AND f.headCompanyID = @headCompanyID
	';

	IF @MassmediaID IS NOT NULL
		SET @SQLString += N' AND d.massmediaID = @MassmediaID
	';

	IF @PaymentTypeID IS NOT NULL
		SET @SQLString += N' AND d.paymentTypeID = @PaymentTypeID
	';

	IF @CampaignTypeID IS NOT NULL
		SET @SQLString += N' AND d.campaignTypeID = @CampaignTypeID
	';

	IF @ManagerID IS NOT NULL
		SET @SQLString += N' AND d.userID = @ManagerID
	';

	IF @AgencyID IS NOT NULL
		SET @SQLString += N' AND d.agencyID = @AgencyID
	';

	IF @massmediaGroupID IS NOT NULL
		SET @SQLString += N' AND d.massmediaGroupID = @massmediaGroupID
	';

	IF @advertTypeID IS NOT NULL
	BEGIN
		-- у тебя в part 2 нет join at/atFilter; есть только adt/adt2/atTop для группировок.
		-- поэтому фильтр по parentID делаем через EXISTS (без доп. join'ов)
		SET @SQLString += N'
	 AND EXISTS (
		 SELECT 1
		 FROM AdvertType a
		 WHERE a.advertTypeID = d.advertTypeID
		   AND (a.advertTypeID = @advertTypeID OR a.parentID = @advertTypeID)
	 )
	';
	END

    -- Group by
    SET @SQLString += N'GROUP BY d.y, d.m';

    IF @IsGroupByMassmediaGroupType <> 0 SET @SQLString += N', mg.Name';
    IF @IsGroupByPaymentType <> 0 SET @SQLString += N', pt.Name';
    IF @IsGroupByCampaignType <> 0 SET @SQLString += N', ct.Name';
    IF @IsGroupByMassmedia <> 0 SET @SQLString += N', vMassMedia.NameWithGroup';
    IF @IsGroupByFirm <> 0 SET @SQLString += N', f.Name';
    IF @IsGroupByHeadCompany <> 0 SET @SQLString += N', hc.Name';
    IF @IsGroupByManager <> 0 SET @SQLString += N', u.lastName, u.firstName';
    IF @IsGroupByAgency <> 0 SET @SQLString += N', ag.Name';
    IF @IsGroupByAdvertType <> 0 SET @SQLString += N', adt.Name';
    IF @IsGroupByAdvertTypeTop <> 0 SET @SQLString += N', atTop.Name';

    EXECUTE sp_executesql @SQLString,
        N'@startDate datetime, @finishDate datetime, @loggedUserID smallint,
          @FirmID smallint, @MassmediaID smallint, @PaymentTypeID smallint, @CampaignTypeID tinyint,
          @ManagerID smallint, @AgencyID smallint, @massmediaGroupID int, @advertTypeID smallint, @headCompanyID smallint,
		  @ShowWhite bit, @ShowBlack bit, @tPeriod nvarchar(200)',
        @startDate = @StartDay, 
        @finishDate = @FinishDay, 
        @loggedUserID = @loggedUserID, 
        @FirmID = @FirmID,
        @MassmediaID = @MassmediaID,
        @PaymentTypeID = @PaymentTypeID,
        @CampaignTypeID = @CampaignTypeID,
        @ManagerID = @ManagerID,
        @AgencyID = @AgencyID,
        @massmediaGroupID = @massmediaGroupID,
        @advertTypeID = @advertTypeID,
        @headCompanyID = @headCompanyID,
		@ShowWhite = @ShowWhite,
		@ShowBlack = @ShowBlack,
		@tPeriod = @tPeriod;
END
GO

IF OBJECT_ID('dbo.iTranslation') IS NOT NULL
    MERGE dbo.iTranslation AS dst
    USING (VALUES
        (N'Диаграмма', N'Gráfico'),
        (N'Показать диаграмму', N'Mostrar gráfico'),
        (N'Скрыть диаграмму', N'Ocultar gráfico'),
        (N'Остальные', N'Otros'),
        (N'Не указано', N'Sin especificar'),
        (N'млн', N'M'),
        (N'тыс.', N'mil'),
        (N'Светлее — месяц, который ещё не закончился или вошёл в период не целиком', N'Más claro: mes que aún no terminó o que entró solo en parte en el período')) AS src ([source], [text])
       ON dst.lang = 'es' AND dst.context = ''
      AND dst.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', src.[source]))
    WHEN NOT MATCHED BY TARGET THEN
        INSERT (lang, context, [source], [text]) VALUES ('es', '', src.[source], src.[text]);
GO

IF CHARINDEX(N'AS periodYear', ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.stat_VolumeOfRealizationByMonth3')), N'')) > 0
    PRINT N'ГОТОВО: отчёт по месяцам отдаёт год и номер месяца.';
ELSE
    RAISERROR(N'126: stat_VolumeOfRealizationByMonth3 не обновлена.', 16, 1);
GO

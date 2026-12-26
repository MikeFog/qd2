-- Статистика «Объём реализации по месяцам»: 18,9 с за 19.10.2024–26.12.2025 (веб-лог 26.12.2026), из них 16 с —
-- один запрос stat_GetPriceByMonth_proc по линейным кампаниям: он перечитывал все выпуски на каждый месяц периода.
-- Теперь выпуски сворачиваются один раз, месяц берётся из дня окна выхода. Параметры, колонки, строки, суммы
-- и права — прежние. Сама stat_VolumeOfRealizationByMonth3 не меняется.
-- Несёт текст процедуры из 29 и 33: накатывать после них; 29 и 33 после 131 не перезапускать.
--
-- Идемпотентен. Клиент не нужен, перезапускать qd2 и веб не нужно.
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 131_stat-by-month-speed.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO
CREATE OR ALTER PROC [dbo].[stat_GetPriceByMonth_proc]
(
    @startDate datetime,
    @finishDate datetime,
    @loggedUserID smallint
)
AS
BEGIN
    SET NOCOUNT ON;

    ------------------------------------------------------------
    -- права доступа — считаем ОДИН раз
    ------------------------------------------------------------
    DECLARE @canForeign bit = dbo.fn_IsRightToViewForeignActions(@loggedUserID);
    DECLARE @canGroup   bit = dbo.fn_IsRightToViewGroupActions(@loggedUserID);

    ------------------------------------------------------------
    -- Пакетные цены по месяцам (campaignTypeID = 4)
    ------------------------------------------------------------
    CREATE TABLE #moduleMassmediaPrice
    (
        y smallint NOT NULL,
        m tinyint NOT NULL,
        campaignID int NOT NULL,
        massmediaID smallint NOT NULL,
        moduleMassmediaPrice decimal(18,2) NOT NULL,
        PRIMARY KEY (y, m, campaignID, massmediaID)
    );

    CREATE TABLE #modulePrice
    (
        y smallint NOT NULL,
        m tinyint NOT NULL,
        campaignID int NOT NULL,
        modulePrice decimal(18,2) NOT NULL,
        PRIMARY KEY (y, m, campaignID)
    );

    CREATE TABLE #Result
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
        discount decimal(18,10) NULL,
        massmediaGroupID int NULL,
        price decimal(18,2) NOT NULL
    );

    CREATE UNIQUE CLUSTERED INDEX IX_Result
        ON #Result (y, m, campaignID, massmediaID, advertTypeID);

    ------------------------------------------------------------
    -- moduleMassmediaPrice (type 4) по mn
    ------------------------------------------------------------
    INSERT INTO #moduleMassmediaPrice (y, m, campaignID, massmediaID, moduleMassmediaPrice)
    SELECT
        mn.y,
        mn.m,
        i.campaignID,
        m.massmediaID,
        SUM(mpl.price) AS moduleMassmediaPrice
    FROM PackModuleIssue i
        JOIN Campaign c ON c.campaignID = i.campaignID AND c.campaignTypeID = 4
        JOIN PackModuleContent pmc ON i.priceListID = pmc.pricelistID
        JOIN ModulePriceList mpl ON pmc.modulePriceListID = mpl.modulePriceListID
        JOIN Module m ON mpl.moduleID = m.moduleID
        JOIN dbo.f_months(@startDate, @finishDate) mn
            ON i.issueDate BETWEEN mn.startDate AND mn.finishDate
    WHERE i.issueDate BETWEEN @startDate AND @finishDate
    GROUP BY mn.y, mn.m, i.campaignID, m.massmediaID;

    INSERT INTO #modulePrice (y, m, campaignID, modulePrice)
    SELECT y, m, campaignID, SUM(moduleMassmediaPrice)
    FROM #moduleMassmediaPrice
    GROUP BY y, m, campaignID;

    ------------------------------------------------------------
    -- 1) Линейная (campaignTypeID=1) — 1:1 как в fn_statGetPriceByMonth
    --    Сначала сворачиваем выпуски по узкому ключу, реквизиты кампании присоединяем к итогу.
    --    Месяц берём из дня окна: join с f_months + EXISTS по TariffWindow заставлял сервер
    --    перечитывать все выпуски на каждый месяц периода (16 с из 19 на 15 месяцах).
    ------------------------------------------------------------
    CREATE TABLE #linearPrice
    (
        y smallint NOT NULL,
        m tinyint NOT NULL,
        campaignID int NOT NULL,
        rollerID int NOT NULL,
        price decimal(38,12) NOT NULL -- без округления: округляем итог по предмету рекламы
    );

    INSERT INTO #linearPrice (y, m, campaignID, rollerID, price)
    SELECT
        YEAR(tw.dayOriginal),
        MONTH(tw.dayOriginal),
        i.campaignID,
        i.rollerID,
        SUM(i.tariffPrice * i.ratio)
    FROM Campaign c
        JOIN Action a
            ON a.actionID = c.actionID
           AND a.isConfirmed = 1
           AND a.isSpecial = 0
        JOIN Issue i ON i.campaignID = c.campaignID
        JOIN TariffWindow tw
            ON tw.windowId = i.actualWindowID
           AND tw.dayOriginal BETWEEN @startDate AND @finishDate
    WHERE c.campaignTypeID = 1
      AND c.startDate <= @finishDate
      AND c.finishDate >= @startDate
    GROUP BY
        YEAR(tw.dayOriginal), MONTH(tw.dayOriginal),
        i.campaignID,
        i.rollerID
    OPTION (RECOMPILE); -- план для одного дня и для года разный

    INSERT INTO #Result
    (
        y, m,
        campaignID, advertTypeID, actionID, massmediaID, paymentTypeID, campaignTypeID, agencyID,
        startDate, finishDate, finalPrice, userID, firmID, discount, massmediaGroupID, price
    )
    SELECT
        lp.y,
        lp.m,
        c.campaignID,
        r.advertTypeID,
        c.actionID,
        c.massmediaID,
        c.paymentTypeID,
        c.campaignTypeID,
        c.agencyID,
        c.startDate,
        c.finishDate,
        c.finalPrice,
        a.userID,
        a.firmID,
        a.discount,
        m.massmediaGroupID,
        CAST(ROUND(SUM(lp.price), 2) AS decimal(18,2)) AS price
    FROM #linearPrice lp
        JOIN Campaign c ON c.campaignID = lp.campaignID
        JOIN Action a ON a.actionID = c.actionID
        JOIN MassMedia m ON m.massmediaID = c.massmediaID
        JOIN Roller r ON r.rollerID = lp.rollerID
    GROUP BY
        lp.y, lp.m,
        c.campaignID,
        r.advertTypeID,
        c.actionID, c.massmediaID, c.paymentTypeID, c.campaignTypeID, c.agencyID,
        c.startDate, c.finishDate, c.finalPrice,
        a.userID, a.firmID, a.discount,
        m.massmediaGroupID;

    ------------------------------------------------------------
    -- 2) Спонсорская (campaignTypeID=2) — по дню выпуска (сдвиг broadcastStart снят 10.10.2026, docs/broadcast-start.md §7)
    ------------------------------------------------------------
    INSERT INTO #Result
    (
        y, m,
        campaignID, advertTypeID, actionID, massmediaID, paymentTypeID, campaignTypeID, agencyID,
        startDate, finishDate, finalPrice, userID, firmID, discount, massmediaGroupID, price
    )
    SELECT
        mn.y,
        mn.m,
        c.campaignID,
        pi.advertTypeID,
        c.actionID,
        c.massmediaID,
        c.paymentTypeID,
        c.campaignTypeID,
        c.agencyID,
        c.startDate,
        c.finishDate,
        c.finalPrice,
        a.userID,
        a.firmID,
        a.discount,
        mm.massmediaGroupID,
        CAST(ROUND(SUM(pi.tariffPrice * pi.ratio), 2) AS decimal(18,2)) AS price
    FROM Campaign c
        JOIN Action a
            ON a.actionID = c.actionID
           AND a.isConfirmed = 1
           AND a.isSpecial = 0
        JOIN MassMedia mm ON mm.massmediaID = c.massmediaID
        JOIN ProgramIssue pi ON pi.campaignID = c.campaignID
        JOIN SponsorTariff st ON pi.tariffID = st.tariffID
        JOIN SponsorProgramPriceList pl ON st.priceListID = pl.priceListID
        JOIN dbo.f_months(@startDate, @finishDate) mn
            ON CONVERT(datetime,
                    CONVERT(varchar(8),
                        pi.issueDate,
                        112
                    ),
                    112
               ) BETWEEN mn.startDate AND mn.finishDate
    WHERE c.campaignTypeID = 2
      AND c.startDate <= @finishDate
      AND c.finishDate >= @startDate
    GROUP BY
        mn.y, mn.m,
        c.campaignID,
        pi.advertTypeID,
        c.actionID, c.massmediaID, c.paymentTypeID, c.campaignTypeID, c.agencyID,
        c.startDate, c.finishDate, c.finalPrice,
        a.userID, a.firmID, a.discount,
        mm.massmediaGroupID;

    ------------------------------------------------------------
    -- 3) Модульная (campaignTypeID=3) — 1:1 как fn_statGetPriceByMonth
    ------------------------------------------------------------
    INSERT INTO #Result
    (
        y, m,
        campaignID, advertTypeID, actionID, massmediaID, paymentTypeID, campaignTypeID, agencyID,
        startDate, finishDate, finalPrice, userID, firmID, discount, massmediaGroupID, price
    )
    SELECT
        mn.y,
        mn.m,
        c.campaignID,
        r.advertTypeID,
        c.actionID,
        c.massmediaID,
        c.paymentTypeID,
        c.campaignTypeID,
        c.agencyID,
        c.startDate,
        c.finishDate,
        c.finalPrice,
        a.userID,
        a.firmID,
        a.discount,
        m.massmediaGroupID,
        CAST(ROUND(SUM(mi.tariffPrice * mi.ratio), 2) AS decimal(18,2)) AS price
    FROM Campaign c
        JOIN Action a
            ON a.actionID = c.actionID
           AND a.isConfirmed = 1
           AND a.isSpecial = 0
        JOIN MassMedia m ON m.massmediaID = c.massmediaID
        JOIN ModuleIssue mi ON mi.campaignID = c.campaignID
        JOIN dbo.f_months(@startDate, @finishDate) mn
            ON mi.issueDate BETWEEN mn.startDate AND mn.finishDate
        JOIN Roller r ON r.rollerID = mi.rollerID
    WHERE c.campaignTypeID = 3
      AND c.startDate <= @finishDate
      AND c.finishDate >= @startDate
    GROUP BY
        mn.y, mn.m,
        c.campaignID,
        r.advertTypeID,
        c.actionID, c.massmediaID, c.paymentTypeID, c.campaignTypeID, c.agencyID,
        c.startDate, c.finishDate, c.finalPrice,
        a.userID, a.firmID, a.discount,
        m.massmediaGroupID;

    ------------------------------------------------------------
    -- 4) Пакетная (campaignTypeID=4) — 1:1 как fn_statGetPriceByMonth
    ------------------------------------------------------------
    INSERT INTO #Result
    (
        y, m,
        campaignID, advertTypeID, actionID, massmediaID, paymentTypeID, campaignTypeID, agencyID,
        startDate, finishDate, finalPrice, userID, firmID, discount, massmediaGroupID, price
    )
    SELECT
        mn.y,
        mn.m,
        c.campaignID,
        r.advertTypeID,
        c.actionID,
        mmp.massmediaID,
        c.paymentTypeID,
        c.campaignTypeID,
        c.agencyID,
        c.startDate,
        c.finishDate,
        c.finalPrice,
        a.userID,
        a.firmID,
        a.discount,
        mm.massmediaGroupID,
        CAST(ROUND(SUM(pmi.tariffPrice * pmi.ratio * mmp.moduleMassmediaPrice / mp.modulePrice), 2) AS decimal(18,2)) AS price
    FROM Campaign c
        JOIN Action a
            ON a.actionID = c.actionID
           AND a.isConfirmed = 1
           AND a.isSpecial = 0
        JOIN PackModuleIssue pmi ON pmi.campaignID = c.campaignID
        JOIN dbo.f_months(@startDate, @finishDate) mn
            ON pmi.issueDate BETWEEN mn.startDate AND mn.finishDate
        JOIN Roller r ON r.rollerID = pmi.rollerID
        JOIN #moduleMassmediaPrice mmp
            ON mmp.y = mn.y AND mmp.m = mn.m AND mmp.campaignID = c.campaignID
        JOIN #modulePrice mp
            ON mp.y = mn.y AND mp.m = mn.m AND mp.campaignID = c.campaignID
        JOIN MassMedia mm
            ON mm.massmediaID = mmp.massmediaID
    WHERE c.campaignTypeID = 4
      AND c.startDate <= @finishDate
      AND c.finishDate >= @startDate
    GROUP BY
        mn.y, mn.m,
        c.campaignID,
        mmp.massmediaID,
        r.advertTypeID,
        c.actionID, c.paymentTypeID, c.campaignTypeID, c.agencyID,
        c.startDate, c.finishDate, c.finalPrice,
        a.userID, a.firmID, a.discount,
        mm.massmediaGroupID;

    ------------------------------------------------------------
    -- Права доступа + вывод (как в твоей исходной fn_* версии)
    ------------------------------------------------------------
    SELECT r.*
    FROM #Result r
    WHERE EXISTS
    (
        SELECT 1
        FROM fn_GetMassmediasForUser(@loggedUserID) mmu
        WHERE mmu.massmediaID = r.massmediaID
          AND (
                (r.userID = @loggedUserID AND mmu.myMassmedia = 1)
             OR (r.userID <> @loggedUserID AND mmu.foreignMassmedia = 1)
          )
    )
    AND
    (
           r.userID = @loggedUserID
        OR @canForeign = 1
        OR (
                @canGroup = 1
            AND EXISTS
            (
                SELECT 1
                FROM GroupMember gm
                JOIN fn_GetUserGroups(@loggedUserID) ug ON ug.id = gm.groupID
                WHERE gm.userID = r.userID
            )
        )
    );
END
GO

IF CHARINDEX(N'#linearPrice', ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.stat_GetPriceByMonth_proc')), N'')) > 0
    PRINT N'ГОТОВО: выпуски линейных кампаний сворачиваются за один проход.';
ELSE
    RAISERROR(N'131: stat_GetPriceByMonth_proc не обновлена.', 16, 1);
GO
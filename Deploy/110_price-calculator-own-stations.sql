-- Калькулятор цены: только «Свои радиостанции» пользователя (решение Миши 11.12.2026).
--
-- Калькулятор цены («Рекламный отдел -> Калькулятор цены» qd2 и «Расчёты» веба) показывал все активные станции с
-- прайс-листом на период: пользователь с правами только на станции Ярославля видел цены всех станций. Теперь
-- не-администратору — только станции, отмеченные у него в Protector как «Свои радиостанции» (UserMassmedia.canAdd = 1);
-- «Чужие» (canWork) станцию калькулятору не дают. Администратор (f_IsAdmin) видит все станции, как раньше.
--
-- pc_GetStationsPriceModel — два новых необязательных параметра:
--   @loggedUserID — вошедший пользователь (DataAccessor подставляет его в каждый вызов сам);
--   @checkCanAdd  — 1: отбор по fn_GetMassmediasForUser(@loggedUserID).myMassmedia, как massmediaList с @checkCanAdd = 1;
--                   0 (по умолчанию): без отбора. Флаг передают только калькуляторы qd2 и веба; оценка цены Шаблона №3
--                   его не передаёт — она считает станции редактируемой кампании, в том числе чужой акции по праву на
--                   чужие акции, и не должна их терять.
-- Станции нет в первой выборке — нет и её сегментов: строк, Excel, сохранённых вариантов и КП с ней не будет.
--
-- Совместимость: старый клиент с новой процедурой флаг не передаёт — видит все станции, как раньше; новый клиент со
-- старой процедурой — параметры молча отбрасываются (кэш параметров DataAccessor), тоже все станции. Отбор работает,
-- когда накатан скрипт и запущены новые qd2 и веб; после наката перезапустить qd2 и веб (кэш параметров процедуры).
--
-- После 53 (несёт прежний текст процедуры). Не перезапускать 53 после 110 — вернёт калькулятор без отбора станций; если
-- перезапустили — повторить 110. В любое время, на Artvis и Tumen. Идемпотентен (CREATE OR ALTER).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 110_price-calculator-own-stations.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE [dbo].[pc_GetStationsPriceModel]
(
    @MassmediaGroupID  int = null,
    @DateFrom          date,
    @DateTo            date,
    @userID            int = null,  -- чьи периоды коэффициента отдать третьей выборкой; NULL — всех, как раньше
    @loggedUserID      int = null,  -- вошедший пользователь, подставляет DataAccessor
    @checkCanAdd       bit = 0      -- 1 — калькулятор цены: только станции, отмеченные у вошедшего «Свои» (UserMassmedia.canAdd),
                                    -- администратору все; 0 — без отбора (оценка цены Шаблона №3 по станциям своей кампании)
)
AS
BEGIN
    SET NOCOUNT ON;

    -- «Чужие» (canWork) станцию калькулятору не дают — решение 11.12.2026; без вошедшего — ни одной станции
    DECLARE @ownMassmedia TABLE (massmediaID smallint PRIMARY KEY);
    IF @checkCanAdd = 1
        INSERT INTO @ownMassmedia (massmediaID)
        SELECT u.massmediaID FROM dbo.fn_GetMassmediasForUser(@loggedUserID) u WHERE u.myMassmedia = 1;

    IF OBJECT_ID('tempdb..#Segments') IS NOT NULL DROP TABLE #Segments;
    IF OBJECT_ID('tempdb..#SegPrices') IS NOT NULL DROP TABLE #SegPrices;

    CREATE TABLE #Segments
    (
        massmediaID   smallint     NOT NULL,
        [name]        nvarchar(317) NOT NULL,   -- как vMassmedia.nameWithGroup: varchar терял символы вне cp1251
        pricelistID   smallint     NOT NULL,
        SegmentStart  date         NOT NULL,
        SegmentEnd    date         NOT NULL,
		extraChargeFirstRoller tinyint NOT NULL,
		extraChargeSecondRoller tinyint NOT NULL,
		extraChargeLastRoller tinyint NOT NULL
    );

    CREATE TABLE #SegPrices
    (
        massmediaID                  smallint     NOT NULL,
        [name]                       nvarchar(317) NOT NULL,
        pricelistID                  smallint     NOT NULL,
        SegmentStart                 date         NOT NULL,
        SegmentEnd                   date         NOT NULL,

        PrimePricePerSecWeekday      decimal(18,2)        NOT NULL,
        NonPrimePricePerSecWeekday   decimal(18,2)        NOT NULL,
        PrimePricePerSecWeekend      decimal(18,2)        NOT NULL,
        NonPrimePricePerSecWeekend   decimal(18,2)        NOT NULL,
		extraChargeFirstRoller tinyint NOT NULL,
		extraChargeSecondRoller tinyint NOT NULL,
		extraChargeLastRoller tinyint NOT NULL
    );

    ;WITH Stations AS
    (
        SELECT m.massmediaID, m.nameWithGroup as [name]
        FROM dbo.vMassmedia m
        WHERE m.isActive = 1
          AND m.massmediaGroupID = IsNull(@MassmediaGroupID, m.massmediaGroupID)
          AND (@checkCanAdd = 0 OR EXISTS (SELECT 1 FROM @ownMassmedia o WHERE o.massmediaID = m.massmediaID))
    )
    INSERT INTO #Segments(massmediaID, [name], pricelistID, SegmentStart, SegmentEnd, extraChargeFirstRoller, extraChargeSecondRoller, extraChargeLastRoller)
    SELECT
        s.massmediaID,
        s.[name],
        p.pricelistID,
        SegmentStart = CASE WHEN CONVERT(date, p.startDate)  < @DateFrom THEN @DateFrom ELSE CONVERT(date, p.startDate) END,
        SegmentEnd   = CASE WHEN CONVERT(date, p.finishDate) > @DateTo   THEN @DateTo   ELSE CONVERT(date, p.finishDate) END,
		p.extraChargeFirstRoller,
		p.extraChargeSecondRoller,
		p.extraChargeLastRoller
    FROM Stations s
    JOIN dbo.Pricelist p ON p.massmediaID = s.massmediaID
    WHERE p.finishDate >= @DateFrom
      AND p.startDate  <= @DateTo
      AND (CASE WHEN CONVERT(date, p.startDate)  < @DateFrom THEN @DateFrom ELSE CONVERT(date, p.startDate) END)
        <=
          (CASE WHEN CONVERT(date, p.finishDate) > @DateTo   THEN @DateTo   ELSE CONVERT(date, p.finishDate) END);

    ;WITH TariffCats AS
    (
        -- Размножаем тариф в 2 “категории”, если он подходит и туда и туда
        SELECT
            t.pricelistID,
            t.price,
            cat = v.cat
        FROM dbo.Tariff t
        CROSS APPLY (VALUES
            (CASE WHEN (t.monday=1 OR t.tuesday=1 OR t.wednesday=1 OR t.thursday=1 OR t.friday=1) THEN 'WD' END),
            (CASE WHEN (t.saturday=1 OR t.sunday=1) THEN 'WE' END)
        ) v(cat)
        WHERE v.cat IS NOT NULL
          -- если нужно исключить “служебные” тарифы:
          -- AND ISNULL(t.isForModuleOnly, 0) = 0
          -- если нужно убрать нулевые цены:
          -- AND t.price > 0
    ),
    PriceRanks AS
    (
        SELECT
            pricelistID,
            cat,
            price,
            dr = DENSE_RANK() OVER (PARTITION BY pricelistID, cat ORDER BY price DESC)
        FROM TariffCats
    ),
    PLPrices AS
    (
        SELECT
            pricelistID,

            PrimePricePerSecWeekday    = MAX(CASE WHEN cat='WD' AND dr=1 THEN price END),
            NonPrimePricePerSecWeekday = MAX(CASE WHEN cat='WD' AND dr=2 THEN price END),

            PrimePricePerSecWeekend    = MAX(CASE WHEN cat='WE' AND dr=1 THEN price END),
            NonPrimePricePerSecWeekend = MAX(CASE WHEN cat='WE' AND dr=2 THEN price END)
        FROM PriceRanks
        WHERE dr IN (1,2)
        GROUP BY pricelistID
    )
    INSERT INTO #SegPrices
    (
        massmediaID, [name], pricelistID, SegmentStart, SegmentEnd,
        PrimePricePerSecWeekday, NonPrimePricePerSecWeekday,
        PrimePricePerSecWeekend, NonPrimePricePerSecWeekend,
		extraChargeFirstRoller, extraChargeSecondRoller, extraChargeLastRoller
    )
    SELECT
        s.massmediaID,
        s.[name],
        s.pricelistID,
        s.SegmentStart,
        s.SegmentEnd,

        -- если в категории “не-прайм” нет 2-й цены — приравниваем к прайму
        PrimePricePerSecWeekday =
            COALESCE(NULLIF(p.PrimePricePerSecWeekday, 0), NULLIF(p.PrimePricePerSecWeekend, 0), 0),

        NonPrimePricePerSecWeekday =
            COALESCE(NULLIF(p.NonPrimePricePerSecWeekday, 0),
                     NULLIF(p.PrimePricePerSecWeekday, 0),
                     NULLIF(p.PrimePricePerSecWeekend, 0),
                     0),

        PrimePricePerSecWeekend =
            COALESCE(NULLIF(p.PrimePricePerSecWeekend, 0), NULLIF(p.PrimePricePerSecWeekday, 0), 0),

        NonPrimePricePerSecWeekend =
            COALESCE(NULLIF(p.NonPrimePricePerSecWeekend, 0),
                     NULLIF(p.PrimePricePerSecWeekend, 0),
                     NULLIF(p.PrimePricePerSecWeekday, 0),
                     0),

		s.extraChargeFirstRoller, s.extraChargeSecondRoller, s.extraChargeLastRoller
    FROM #Segments s
    JOIN PLPrices p ON p.pricelistID = s.pricelistID;

    -- Resultset #1: 1 строка на станцию (для грида)
    SELECT
        s.massmediaID,
        s.[name],
        m.groupName,
        m.name as shortName,
        PrimePricePerSecWeekday    = MAX(PrimePricePerSecWeekday),
        NonPrimePricePerSecWeekday = MAX(NonPrimePricePerSecWeekday),

        PrimePricePerSecWeekend    = MAX(PrimePricePerSecWeekend),
        NonPrimePricePerSecWeekend = MAX(NonPrimePricePerSecWeekend)
    FROM #SegPrices s
        INNER JOIN vMassMedia m ON m.massmediaID = s.massmediaID
    GROUP BY s.massmediaID, s.[name], m.groupName, m.name
    ORDER BY [name];

    -- Resultset #2: по сегментам прайслистов
    SELECT
        massmediaID,
        [name],
        pricelistID,
        SegmentStart,
        SegmentEnd,

        PrimePricePerSecWeekday,
        NonPrimePricePerSecWeekday,
        PrimePricePerSecWeekend,
        NonPrimePricePerSecWeekend,
		extraChargeFirstRoller,
		extraChargeSecondRoller,
		extraChargeLastRoller
    FROM #SegPrices
    ORDER BY [name], SegmentStart;

    -- Resultset #3: информация о менеджерском коэффициенте
    SELECT * FROM UserDiscount WHERE @userID IS NULL OR userID = @userID
END
GO

-- =====================================================================
-- Проверка
-- =====================================================================
IF EXISTS (SELECT 1 FROM sys.parameters WHERE object_id = OBJECT_ID(N'dbo.pc_GetStationsPriceModel') AND name = N'@checkCanAdd')
   AND EXISTS (SELECT 1 FROM sys.parameters WHERE object_id = OBJECT_ID(N'dbo.pc_GetStationsPriceModel') AND name = N'@loggedUserID')
   AND OBJECT_DEFINITION(OBJECT_ID(N'dbo.pc_GetStationsPriceModel')) LIKE N'%fn_GetMassmediasForUser%'
   AND (SELECT uses_quoted_identifier FROM sys.sql_modules WHERE object_id = OBJECT_ID(N'dbo.pc_GetStationsPriceModel')) = 1
    PRINT N'ГОТОВО: калькулятор цены — только свои станции пользователя (pc_GetStationsPriceModel).';
ELSE
    RAISERROR(N'110: применено не полностью (pc_GetStationsPriceModel).', 16, 1);
GO

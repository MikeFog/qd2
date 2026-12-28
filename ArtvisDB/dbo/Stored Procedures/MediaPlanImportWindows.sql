CREATE PROCEDURE [dbo].[MediaPlanImportWindows]
(
@massmediaID smallint,
@startDate datetime,
@finishDate datetime,
@loggedUserID smallint
)
WITH EXECUTE AS OWNER
AS
SET NOCOUNT ON
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED

-- Окна станции за дни @startDate..@finishDate (по фактическому времени) для загрузки графика размещения из Excel.
-- Условия окна - как в AddRangeIssues: не закрытое, не штучное, не только для модулей. Выбирает окно клиент:
-- он знает, что уже занял этой же загрузкой. Только чтение.
-- refusal - ключ iMessage, с которым IssueIUD откажет в этом окне из-за даты (условия hlp_IssueVerify, AddItem).
DECLARE
	@isAdmin bit,
	@isTrafficManager bit,
	@rightForMinus bit,
	@rightToGoBack bit,
	@tomorrow datetime = dateadd(day, 1, convert(datetime, convert(date, getdate())))

EXEC hlp_GetMainUserCredentials
	@loggedUserID, @rightToGoBack out, @isAdmin out, @isTrafficManager out, @rightForMinus out

SELECT
	tw.*,
	isnull(pl.extraChargeFirstRoller, 0) as extraChargeFirst,
	isnull(pl.extraChargeSecondRoller, 0) as extraChargeSecond,
	isnull(pl.extraChargeLastRoller, 0) as extraChargeLast,
	CASE
		WHEN mm.deadLine is not null AND tw.dayActual <= mm.deadLine AND @isAdmin = 0 AND @isTrafficManager = 0 THEN 'DeadLineViolation'
		WHEN tw.dayOriginal < @tomorrow AND @rightToGoBack <> 1 AND @isTrafficManager = 0 THEN 'IncorrectIssueDate'
	END as refusal
FROM
	TariffWindow tw
	INNER JOIN Tariff t ON t.tariffID = tw.tariffId
	INNER JOIN Pricelist pl ON pl.pricelistID = t.pricelistID
	INNER JOIN MassMedia mm ON mm.massmediaID = tw.massmediaID
WHERE
	tw.massmediaID = @massmediaID
	AND tw.dayActual BETWEEN @startDate AND @finishDate
	AND tw.maxCapacity = 0
	AND tw.isDisabled = 0
	AND t.isForModuleOnly = 0
ORDER BY
	tw.windowDateActual, tw.windowId
GO
GRANT EXECUTE
    ON OBJECT::[dbo].[MediaPlanImportWindows] TO PUBLIC
    AS [dbo];

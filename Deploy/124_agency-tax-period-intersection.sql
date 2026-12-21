-- Проверка пересечения периодов налогов агентства: налог, целиком накрывающий существующий, больше не проходит (20.12.2026).
-- Продолжение Deploy/122 (там то же для прайс-листов). Было: (@startDate between startDate and finishDate Or @finishDate between startDate and finishDate) -
-- проверялись только начало и конец нового периода, поэтому период 01.01-31.12 поверх существующего 10.03-20.03 сохранялся.
-- Стало: startDate <= @finishDate and finishDate >= @startDate. Отказ тот же - TariffPeriodIntersection (текст есть в iMessage).
-- Почему важно: GetPriceByPeriod и rpt_GenericBill присоединяют AgencyTax через LEFT JOIN по дате выпуска (between startDate and finishDate);
-- две строки налога на одну дату размножили бы строки выпусков в счёте и в журнале цен.
-- Меняется одна процедура: AgencyTaxIUD (AddItem, UpdateItem). Данные не меняются. Существующих пересечений в agencyTax на ArtvisDev нет
-- (9 строк, 20.12.2026); если на проде они есть, откажет только изменение такой строки, но не уже сохранённые данные.
-- Текст процедуры - актуальный из ArtvisDB/dbo/Stored Procedures (сверен с ArtvisDev 20.12.2026; копия прода Artvis в этот момент была офлайн). Идемпотентен (CREATE OR ALTER).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 124_agency-tax-period-intersection.sql

SET NOCOUNT ON;
GO
IF OBJECT_ID(N'dbo.AgencyTaxIUD') IS NULL OR OBJECT_ID(N'dbo.agencyTax') IS NULL
BEGIN
	RAISERROR(N'124: нет процедуры AgencyTaxIUD или таблицы agencyTax. Ничего не изменено.', 16, 1);
	SET NOEXEC ON;
END
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO
CREATE OR ALTER PROCEDURE [dbo].[AgencyTaxIUD]
(
@agencyTaxID smallint = NULL,
@agencyID smallint = NULL,
@taxID nchar(10) = NULL,
@startDate datetime = NULL,
@finishDate datetime = NULL,
@divisor float = NULL,
@actionName varchar(32)
)
WITH EXECUTE AS OWNER
AS
SET NOCOUNT ON
IF @actionName IN('AddItem', 'UpdateItem') BEGIN
	IF @startDate > @finishDate BEGIN
		RAISERROR('TariffStartFinishDateError', 16, 1)
		RETURN
		END

	IF EXISTS(
		SELECT * FROM agencyTax	
		WHERE 
			startDate <= @finishDate and finishDate >= @startDate and
			(IsNull(@agencyTaxID, 0) <> agencyTaxID OR @actionName <> 'UpdateItem') and
			agencyID = @agencyID
		) BEGIN
		RAISERROR('TariffPeriodIntersection', 16, 1)
		RETURN
		END
	END

IF @actionName = 'AddItem' BEGIN
	INSERT INTO [agencyTax](agencyID, taxID, startDate, finishDate, divisor)
	VALUES(@agencyID, @taxID, @startDate, @finishDate, @divisor)

	if @@rowcount <> 1
	begin
		raiserror('InternalError', 16, 1)
		return 
	end 

	SET @agencyTaxID = SCOPE_IDENTITY()

	Exec AgencyTaxRetrieve @agencyTaxID = @agencyTaxID
	END
ELSE IF @actionName = 'DeleteItem'
	DELETE FROM [agencyTax] WHERE agencyTaxID = @agencyTaxID
ELSE IF @actionName = 'UpdateItem' Begin
	UPDATE	
		[agencyTax]
	SET
		agencyID = @agencyID, 
		taxID = @taxID, 
		startDate = @startDate, 
		finishDate = @finishDate, 
		divisor = @divisor
	WHERE		
		agencyTaxID = @agencyTaxID

	Exec AgencyTaxRetrieve @agencyTaxID = @agencyTaxID
End
GO

SET NOEXEC OFF;
GO
IF NOT EXISTS (SELECT 1 FROM sys.sql_modules WHERE object_id = OBJECT_ID(N'dbo.AgencyTaxIUD') AND definition LIKE N'%startDate <= @finishDate and finishDate >= @startDate%')
	RAISERROR(N'124: новая проверка пересечения не найдена в AgencyTaxIUD.', 16, 1);
GO
PRINT N'ГОТОВО: проверка пересечения периодов налогов агентства: AgencyTaxIUD';
GO

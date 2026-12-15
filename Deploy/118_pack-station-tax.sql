-- НДС станции у пакетной кампании (15.12.2026): GetPriceByPeriod, тип 4, с заданной станцией (@massmediaID).
-- Цена и цена по тарифам делились между станциями по прайсам модулей, а НДС (@taxPrice) оставался за всю кампанию:
-- в медиаплане под блоком каждой станции стоял НДС всей кампании (акция 187960: станция 203 — цена 131 508,89,
-- НДС 265 051,23). Теперь НДС делится той же долей, что и цена.
-- Видно там, где процедуру зовут сразу и со станцией, и с НДС: медиаплан («График размещения») и эфирная справка
-- с ценой, десктоп и веб. Вызовы без станции или без НДС (счёт rpt_GenericBill — станции делит сам, договор, журнал
-- актов, ActionRecalculate, балансы, stat_*) и остальные типы кампаний не меняются. Параметры прежние.
--
-- После 66 — без него скрипт ничего не меняет. В любое время; новые qd2 и веб не нужны, перезапуск тоже. Идемпотентен.
-- После 118 не перезапускать 29, 33 и 66 (несут старый текст процедуры); если перезапустили — повторить 118.
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 118_pack-station-tax.sql

SET NOCOUNT ON;
GO
IF CHARINDEX(N'select top 1 tw.dayOriginal', ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.GetPriceByPeriod')), N'')) = 0
BEGIN
	RAISERROR(N'118: сначала примените 66_act-journal-price-by-period-speed.sql. Ничего не изменено.', 16, 1);
	SET NOEXEC ON;
END
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

/*
Mdified: Denis Gladkikh (dgladkikh@fogsoft.ru) 17.09.2008 - Add broadcast start logic to sponsor price list
*/
CREATE OR ALTER PROC [dbo].[GetPriceByPeriod]
(
@campaignID int, 
@campaignTypeID int,
@startDate datetime, 
@finishDate datetime, 
@price decimal(18,2) OUT,
@massmediaID INT = NULL,
@tariffPrice decimal(18,2) = NULL out,
@showBlack bit = 1,
@taxPrice decimal(18,2) = null out,
@withTax bit = 0,
@rollerIDString VARCHAR(8000) = null
)
As
SET NOCOUNT ON

if EXISTS(SELECT * 
	FROM [Campaign] c 
		INNER JOIN [Action] a ON c.[actionID] = a.[actionID] 
		inner join PaymentType pt On pt.PaymenttypeId = c.paymenttypeId
			and (@showBlack = 1 or pt.IsHidden = 0)
		WHERE c.[campaignID] = @campaignID AND a.isSpecial = 1)
	BEGIN
	SELECT @price = price, @tariffPrice = tariffPrice 
	FROM [Campaign] WHERE [campaignID] = @campaignID
		
	RETURN
	end
	
IF (@startDate IS NULL AND @finishDate IS NULL)
begin 
	SELECT @price = 0
	return 
end 

SET @startDate = dbo.ToShortDate(@startDate)
SET @finishDate = dbo.ToShortDate(@finishDate) 
Set	@price = 0

If	@campaignTypeID = 1 
	begin
	-- CROSS APPLY + TOP 1 вместо inner join, как в GetIssuesPrice (Deploy/66): прямой join оптимизатор строит
	-- как Hash Match и вычитывает все окна всех СМИ за период (59 тыс. на месяц), чтобы сматчить их с выпусками
	-- одной кампании. ~15 мс вместо ~0,3 мс на вызов, а журнал актов, ActionRecalculate и отчёты зовут это
	-- в курсоре. windowId — PK TariffWindow, совпадение не более одного: семантика та же.
	if @withTax = 0
		Select	@price = sum(i.[tariffPrice] * i.[ratio]), @tariffPrice = SUM(i.[tariffPrice])
		From	
			Issue i
			cross apply
			(
				select top 1 tw.dayOriginal
				from TariffWindow tw
				where tw.windowId = i.actualWindowID and
					tw.dayOriginal between @startDate and @finishDate
			) tw
			inner join Campaign c on i.campaignID = c.campaignID
			inner join PaymentType pt On pt.PaymenttypeId = c.paymenttypeId
				and (@showBlack = 1 or pt.IsHidden = 0)
			left join fn_CreateTableFromString(@rollerIDString) rr on i.rollerID = rr.ID
		Where	
			i.campaignID = @campaignID	and
			(@rollerIDString is null or rr.ID is not null)
	else 
		Select	@price = sum(i.[tariffPrice] * i.[ratio]), 
			@tariffPrice = SUM(i.[tariffPrice]),
			@taxPrice = sum(case when at.divisor is null then 0 else ((i.[tariffPrice] * i.[ratio])/at.divisor) end)
		From	
			Issue i
			cross apply
			(
				select top 1 tw.dayOriginal
				from TariffWindow tw
				where tw.windowId = i.actualWindowID and
					tw.dayOriginal between @startDate and @finishDate
			) tw
			inner join Campaign c on i.campaignID = c.campaignID
			inner join PaymentType pt On pt.PaymenttypeId = c.paymenttypeId
				and (@showBlack = 1 or pt.IsHidden = 0)
			left join dbo.AgencyTax at on c.agencyID = at.agencyID
				and tw.dayOriginal between at.startDate and at.finishDate
			left join fn_CreateTableFromString(@rollerIDString) rr on i.rollerID = rr.ID
		Where	
			i.campaignID = @campaignID	and
			(@rollerIDString is null or rr.ID is not null)

	End
Else If	@campaignTypeID = 2	
	begin
	
	if @withTax = 0
		Select	
			@price = isnull(Sum(i.[tariffPrice] * i.[ratio]), 0), @tariffPrice = isnull(SUM(i.[tariffPrice]), 0)
		From		
			ProgramIssue i 
			INNER JOIN [Campaign] c ON i.[campaignID] = c.[campaignID]
			inner join PaymentType pt On pt.PaymenttypeId = c.paymenttypeId
				and (@showBlack = 1 or pt.IsHidden = 0)
			inner join SponsorTariff st on i.tariffID = st.tariffID
			inner join SponsorProgramPriceList pl on st.priceListID = pl.priceListID
		Where		
			i.campaignID = @campaignID and 
			Convert(datetime, Convert(varchar(8), i.issueDate, 112), 112) between @startDate and @finishDate
	else 
		Select	
			@price = isnull(Sum(i.[tariffPrice] * i.[ratio]), 0), @tariffPrice = isnull(SUM(i.[tariffPrice]), 0),
			@taxPrice = sum(case when at.divisor is null then 0 else ((i.[tariffPrice] * i.[ratio])/at.divisor) end)
		From		
			ProgramIssue i 
			INNER JOIN [Campaign] c ON i.[campaignID] = c.[campaignID]
			inner join PaymentType pt On pt.PaymenttypeId = c.paymenttypeId
				and (@showBlack = 1 or pt.IsHidden = 0)
			inner join SponsorTariff st on i.tariffID = st.tariffID
			inner join SponsorProgramPriceList pl on st.priceListID = pl.priceListID
			left join dbo.AgencyTax at on c.agencyID = at.agencyID
				and Convert(datetime, Convert(varchar(8), i.issueDate, 112), 112) between at.startDate and at.finishDate
		Where		
			i.campaignID = @campaignID and 
			Convert(datetime, Convert(varchar(8), i.issueDate, 112), 112) between @startDate and @finishDate
	End
Else If	@campaignTypeID = 3 begin
	if @withTax = 0
		SELECT @price = 	Sum(i.[tariffPrice] * i.[ratio]), @tariffPrice = SUM(i.[tariffPrice])
		From		
			ModuleIssue i 
			INNER JOIN [Campaign] c ON i.[campaignID] = c.[campaignID]
			inner join PaymentType pt On pt.PaymenttypeId = c.paymenttypeId
				and (@showBlack = 1 or pt.IsHidden = 0)
			left join fn_CreateTableFromString(@rollerIDString) rr on i.rollerID = rr.ID
		Where		
			i.campaignID = @campaignID	and
			i.issueDate between @startDate and @finishDate and
			(@rollerIDString is null or rr.ID is not null)
	else 
		SELECT @price = 	Sum(i.[tariffPrice] * i.[ratio]), @tariffPrice = SUM(i.[tariffPrice]),
			@taxPrice = sum(case when at.divisor is null then 0 else ((i.[tariffPrice] * i.[ratio])/at.divisor) end)
		From		
			ModuleIssue i 
			INNER JOIN [Campaign] c ON i.[campaignID] = c.[campaignID]
			inner join PaymentType pt On pt.PaymenttypeId = c.paymenttypeId
				and (@showBlack = 1 or pt.IsHidden = 0)
			left join dbo.AgencyTax at on c.agencyID = at.agencyID
				and i.issueDate between at.startDate and at.finishDate
			left join fn_CreateTableFromString(@rollerIDString) rr on i.rollerID = rr.ID
		Where		
			i.campaignID = @campaignID	and
			i.issueDate between @startDate and @finishDate and
			(@rollerIDString is null or rr.ID is not null)
end
			
ELSE IF @campaignTypeID = 4
BEGIN

	DECLARE @packModulePrice decimal(18,2) 
	DECLARE @tariffPricePM decimal(18,2)

	if @withTax = 0
		SELECT 
			@packModulePrice = SUM(i.[tariffPrice] * i.[ratio]), @tariffPricePM = SUM(i.[tariffPrice])
		FROM [PackModuleIssue] i 
			INNER JOIN [Campaign] c ON i.[campaignID] = c.[campaignID]
			inner join PaymentType pt On pt.PaymenttypeId = c.paymenttypeId
				and (@showBlack = 1 or pt.IsHidden = 0)
			left join fn_CreateTableFromString(@rollerIDString) rr on i.rollerID = rr.ID
		WHERE 
			i.campaignID = @campaignID	and
			i.issueDate between @startDate and @finishDate and
			(@rollerIDString is null or rr.ID is not null)
	else  
		SELECT 
			@packModulePrice = SUM(i.[tariffPrice] * i.[ratio]), @tariffPricePM = SUM(i.[tariffPrice]),
			@taxPrice = sum(case when coalesce(at.divisor, 0) < 0.0000001 then 0 else ((i.[tariffPrice] * i.[ratio])/at.divisor) end)
		FROM [PackModuleIssue] i 
			INNER JOIN [Campaign] c ON i.[campaignID] = c.[campaignID]
			inner join PaymentType pt On pt.PaymenttypeId = c.paymenttypeId
				and (@showBlack = 1 or pt.IsHidden = 0)
			left join dbo.AgencyTax at on c.agencyID = at.agencyID
				and i.issueDate between at.startDate and at.finishDate
			left join fn_CreateTableFromString(@rollerIDString) rr on i.rollerID = rr.ID
		WHERE 
			i.campaignID = @campaignID	and
			i.issueDate between @startDate and @finishDate and
			(@rollerIDString is null or rr.ID is not null)
		
	IF @massmediaID IS NULL
		BEGIN
			SET	@price = @packModulePrice
			SET @tariffPrice = @tariffPricePM
			RETURN
		END

	CREATE TABLE #tmp(massmediaID SMALLINT, price decimal(18,2))
	INSERT INTO #tmp
	SELECT 
		m.[massmediaID], sum(mpl.[price])
	FROM [PackModuleIssue] i 
		INNER JOIN [PackModuleContent] AS pmc ON i.[priceListID] = pmc.[pricelistID]
		INNER JOIN [ModulePriceList] AS mpl ON pmc.modulePriceListID = mpl.modulePriceListID
		INNER JOIN [Module] AS m ON mpl.[moduleID] = m.[moduleID]
		INNER JOIN [Campaign] c ON i.[campaignID] = c.[campaignID]
		inner join PaymentType pt On pt.PaymenttypeId = c.paymenttypeId
			and (@showBlack = 1 or pt.IsHidden = 0)
		left join fn_CreateTableFromString(@rollerIDString) rr on i.rollerID = rr.ID
	WHERE 
		i.campaignID = @campaignID	and
		i.issueDate between @startDate and @finishDate  and
		(@rollerIDString is null or rr.ID is not null)
	group by m.massmediaID

	declare @sumPrice decimal(18,2)
	SELECT @sumPrice = sum(t1.price) FROM [#tmp] AS t1

	DECLARE @sumPriceMM decimal(18,2)
	SELECT @sumPriceMM = sum(t1.price) FROM [#tmp] AS t1 WHERE t1.[massmediaID] = @massmediaID

	SET @price = @packModulePrice * @sumPriceMM / @sumPrice
	SET @tariffPrice = @tariffPricePM * @sumPriceMM / @sumPrice
	-- НДС — той же долей, что и цена: до Deploy/118 станции доставался НДС всей кампании.
	SET @taxPrice = @taxPrice * @sumPriceMM / @sumPrice
	drop table #tmp
END
GO

IF CHARINDEX(N'SET @taxPrice = @taxPrice * @sumPriceMM / @sumPrice', OBJECT_DEFINITION(OBJECT_ID(N'dbo.GetPriceByPeriod'))) > 0
	PRINT N'ГОТОВО: НДС станции у пакетной кампании — по её доле в цене.';
ELSE
	RAISERROR(N'118: новая версия GetPriceByPeriod не применена — см. ошибки выше.', 16, 1);
GO
-- Снять режим «не выполнять», если его включила защита в начале.
SET NOEXEC OFF;
GO

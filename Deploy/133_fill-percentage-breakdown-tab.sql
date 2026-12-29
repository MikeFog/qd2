-- Статистика «% заполнения» (iEntity 163), десктоп и веб: поля «С разбивкой …» вынесены на отдельную вкладку отбора
-- «Разбивка», как в «Сводном», «По месяцам» и других отчётах (29.12.2026).
--   Переносятся четыре поля: по типу оплаты, по типам кампаний, по дням, по рекламным окнам. Имена, подписи и значения
--   по умолчанию прежние; «Учитывать пустые блоки», время и дни недели остаются на вкладке «Общие».
-- Только iEntity.filter: процедуры и данные не меняются. Подпись «Разбивка» уже переведена на испанский (Desglose).
-- В любое время. Новые qd2 и веб не нужны; метаданные читаются при входе/запуске: qd2 перезайти, веб перезапустить.
-- Идемпотентен.
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 133_fill-percentage-breakdown-tab.sql

SET NOCOUNT ON;
GO

DECLARE @filter nvarchar(max) = (SELECT CAST([filter] AS nvarchar(max)) FROM dbo.iEntity WHERE entityID = 163 AND codeName = N'stats.06.FillPercentage');
DECLARE @crlf nchar(2) = NCHAR(13) + NCHAR(10), @tab nchar(1) = NCHAR(9);
DECLARE @end nvarchar(20) = N'</filter>';
-- Блок полей: от первого «С разбивкой …» до «Учитывать пустые блоки» (вместе с отступом перед ним).
DECLARE @from int = CHARINDEX(N'<field caption="С разбивкой по типу оплаты" name="IsGroupByPaymentType"', @filter);
DECLARE @to int = CHARINDEX(N'<field caption="Учитывать пустые блоки" name="IncludeEmptyBlocks"', @filter);

IF @filter IS NULL
	RAISERROR(N'133: iEntity 163 (stats.06.FillPercentage) не найдена или без фильтра. Ничего не изменено.', 16, 1);
ELSE IF CHARINDEX(N'<page caption="Разбивка">', @filter) > 0
	PRINT N'Вкладка «Разбивка» уже есть — ничего не делаем.';
ELSE IF @from = 0 OR @to <= @from
	RAISERROR(N'133: поля разбивки в фильтре iEntity 163 стоят не так, как ожидалось. Ничего не изменено.', 16, 1);
ELSE
BEGIN
	DECLARE @block nvarchar(max) = SUBSTRING(@filter, @from, @to - @from);
	-- В блоке ровно четыре ожидаемых поля, а закрывающий </filter> в тексте один.
	IF LEN(@block) - LEN(REPLACE(@block, N'<', N'')) <> 4
		OR CHARINDEX(N'name="IsGroupByCampaignType"', @block) = 0
		OR CHARINDEX(N'name="IsGroupByDay"', @block) = 0
		OR CHARINDEX(N'name="IsGroupByTariffWindow"', @block) = 0
		OR LEN(@filter) - LEN(REPLACE(@filter, @end, N'')) <> LEN(@end)
		RAISERROR(N'133: состав полей разбивки в фильтре iEntity 163 не такой, как ожидалось. Ничего не изменено.', 16, 1);
	ELSE
	BEGIN
		-- Отступ, стоявший после блока, заменяется отступом закрывающего </page>.
		DECLARE @fields nvarchar(max) = LEFT(@block, LEN(@block) - CHARINDEX(N'>', REVERSE(@block)) + 1);
		SET @filter = STUFF(@filter, @from, @to - @from, N'');
		SET @filter = REPLACE(@filter, @end,
			@tab + N'<page caption="Разбивка">' + @crlf
			+ @tab + @tab + @fields + @crlf
			+ @tab + N'</page>' + @crlf
			+ @end);
		IF TRY_CAST(@filter AS xml) IS NULL
			RAISERROR(N'133: получился неверный XML фильтра. Ничего не изменено.', 16, 1);
		ELSE
		BEGIN
			UPDATE dbo.iEntity SET [filter] = @filter WHERE entityID = 163 AND codeName = N'stats.06.FillPercentage';
			PRINT N'Поля «С разбивкой …» перенесены на вкладку «Разбивка».';
		END
	END
END
GO

DECLARE @filter nvarchar(max) = (SELECT CAST([filter] AS nvarchar(max)) FROM dbo.iEntity WHERE entityID = 163 AND codeName = N'stats.06.FillPercentage');
DECLARE @page int = CHARINDEX(N'<page caption="Разбивка">', @filter);
IF @page > 0
	AND CHARINDEX(N'name="IsGroupByPaymentType"', @filter) > @page
	AND CHARINDEX(N'name="IsGroupByCampaignType"', @filter) > @page
	AND CHARINDEX(N'name="IsGroupByDay"', @filter) > @page
	AND CHARINDEX(N'name="IsGroupByTariffWindow"', @filter) > @page
	AND CHARINDEX(N'name="IncludeEmptyBlocks"', @filter) BETWEEN 1 AND @page
	PRINT N'ГОТОВО: в отборе «% заполнения» разбивка на отдельной вкладке.';
ELSE
	RAISERROR(N'133: не применено — см. сообщения выше.', 16, 1);
GO

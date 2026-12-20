-- Журнал прайс-листов (iEntity 80): убрана колонка «Начало эфирного дня» (iEntityAttribute, broadcastStartString) (20.12.2026).
-- broadcastStart везде 00:00 и ни на что не влияет (docs/broadcast-start.md), поле в свойствах прайс-листов скрыто Deploy/89.
-- Процедура Pricelists и колонка в таблице не меняются. Идемпотентен.
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 123_pricelist-hide-broadcast-start-column.sql

SET NOCOUNT ON;
GO
DELETE FROM dbo.iEntityAttribute WHERE entityID = 80 AND name = N'broadcastStartString';
PRINT N'123: удалено строк iEntityAttribute: ' + CAST(@@ROWCOUNT AS nvarchar(10));
GO
IF EXISTS (SELECT 1 FROM dbo.iEntityAttribute WHERE name LIKE N'%roadcast%')
	RAISERROR(N'123: в iEntityAttribute осталась колонка broadcast*.', 16, 1);
ELSE
	PRINT N'ГОТОВО: в журнале прайс-листов нет колонки «Начало эфирного дня».';
GO

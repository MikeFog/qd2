-- =============================================================================
-- «Создание и изменение фирм» (Администрация, сущность 1273 FirmAudit, Deploy/104): для контроля — какие фирмы-заказчики
-- созданы и какие изменены за период и кем. Данные — Firm.createDate/createUserID/modDate/modUserID (пишет FirmIUD,
-- Deploy/101): у фирм, созданных до наката 101, пусто; хранится только ПОСЛЕДНЕЕ изменение — фирма, которую в периоде
-- меняли, а потом ещё раз после него, по «изменённым» в этот период не попадёт.
--
-- Фирма попадает, если в периоде её создали (@showCreated) или последний раз изменили (@showModified). Граница периода
-- не задана — не ограничивает; «по» — включительно, до конца дня. Обе галочки сняты — пусто.
-- Порядок — по самому позднему событию фирмы, попавшему в отбор, новые сверху.
-- Права — пунктом меню miFirmAudit (по умолчанию только администраторам); фирмы видны все, без отбора по менеджеру.
-- =============================================================================
CREATE PROCEDURE [dbo].[FirmAuditJournal]
(
	@startOfInterval datetime = NULL,
	@endOfInterval datetime = NULL,
	@showCreated bit = 1,
	@showModified bit = 1
)
WITH EXECUTE AS OWNER
AS
BEGIN
	SET NOCOUNT ON;

	DECLARE @from datetime = @startOfInterval,
		@to datetime = CASE WHEN @endOfInterval IS NULL THEN NULL ELSE DATEADD(day, 1, CAST(CAST(@endOfInterval AS date) AS datetime)) END;

	SELECT
		f.firmID,
		f.name,
		f.inn,
		f.kpp,
		hc.name AS headCompanyName,
		f.createDate,
		cu.userName AS creator,
		f.modDate,
		mu.userName AS modifier
	FROM Firm f
		CROSS APPLY (
			SELECT
				CASE WHEN @showCreated = 1 AND f.createDate >= ISNULL(@from, f.createDate) AND (@to IS NULL OR f.createDate < @to)
					THEN f.createDate END AS created,
				CASE WHEN @showModified = 1 AND f.modDate >= ISNULL(@from, f.modDate) AND (@to IS NULL OR f.modDate < @to)
					THEN f.modDate END AS modified
		) ev
		LEFT JOIN HeadCompany hc ON hc.headCompanyID = f.headCompanyID
		LEFT JOIN [User] cu ON cu.userID = f.createUserID
		LEFT JOIN [User] mu ON mu.userID = f.modUserID
	WHERE ev.created IS NOT NULL OR ev.modified IS NOT NULL
	ORDER BY CASE WHEN ev.modified > ev.created OR ev.created IS NULL THEN ev.modified ELSE ev.created END DESC, f.name
	OPTION (RECOMPILE);
END

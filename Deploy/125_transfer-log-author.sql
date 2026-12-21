-- Журнал переносов (сущность 141): колонка «Кто перенёс» — пользователь, сделавший перенос (TransferLog.userID):
-- трафик-менеджер или тот, кто активировал акцию с переносом занятых выпусков. «Создатель» (менеджер акции) остаётся.
-- TransferLogRetrieve: left join [User] по TransferLog.userID, отбор и права без изменений. Метаданные: строка
-- iEntityAttribute (ordinal 35, после «Дата переноса»). Испанская подпись — в iTranslation.
--
-- Идемпотентен. Клиент не нужен; после наката перезапустить qd2 и веб (метаданные читаются при старте).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 125_transfer-log-author.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE [dbo].[TransferLogRetrieve]
(
@firmID smallint = NULL,
@headCompanyId smallint = Null,
@massmediaID smallint = NULL,
@startOfInterval datetime = NULL,
@endOfInterval  datetime = null,
@userID smallint = NULL,
@massmediaGroupID smallint = NULL,
@loggedUserID smallint
)
AS

SET NOCOUNT ON

declare @isRightToViewForeignActions bit,
	@isRightToViewGroupActions bit

select @isRightToViewForeignActions = dbo.fn_IsRightToViewForeignActions(@loggedUserID),
	@isRightToViewGroupActions = dbo.fn_IsRightToViewGroupActions(@loggedUserID)


declare @ugroups table(id int)
insert into @ugroups (id) 
select * from dbo.[fn_GetUserGroups](@loggedUserID)

IF NOT @startOfInterval IS NULL
	SET @startOfInterval = dbo.ToShortDate(@startOfInterval)

IF NOT @endOfInterval IS NULL
	SET @endOfInterval = dbo.ToShortDate(@endOfInterval) + 1

select distinct
	tl.*,
	a.actionID,
	f.name as firmName,
	hc.name as headCompanyName,
	m.name as massmediaName,
	m.groupName,
	u.userName as actionCreator,
	tu.userName as transferredBy
From
	TransferLog tl
	Inner Join Issue i ON i.issueID = tl.issueID
	Inner Join Campaign c ON c.campaignID = i.campaignID
	Inner Join [Action] a ON c.actionID = a.actionID
	Inner Join Firm f on f.firmID = a.firmID
	Inner Join HeadCompany hc on hc.headCompanyID = f.headCompanyID
	Inner Join vMassmedia m ON m.massmediaID = c.massmediaID
	Inner Join [User] u on u.userID = a.userID
	-- автор переноса (трафик или тот, кто активировал акцию); actionCreator — менеджер акции
	left join [User] tu on tu.userID = tl.userID
	left join GroupMember gm on a.userID = gm.userID
	left join @ugroups ug on gm.groupID = ug.id
where
	(a.userID = @loggedUserID or @isRightToViewForeignActions = 1 or (@isRightToViewGroupActions = 1 and ug.id is not null)) and
	a.firmID = Coalesce(@firmID, a.firmID) AND
	hc.headCompanyID = Coalesce(@headCompanyID, hc.headCompanyID) AND
	a.userID = Coalesce(@userID, a.userID) AND
	m.massmediaGroupID = Coalesce(@massmediaGroupID, m.massmediaGroupID) AND
	c.massmediaID = Coalesce(@massmediaID, c.massmediaID) AND
	tl.transferDate >= Coalesce(@startOfInterval, tl.transferDate) AND
	tl.transferDate < Coalesce(@endOfInterval, tl.transferDate + 1)
ORDER BY
	tl.transferDate desc
GO

IF NOT EXISTS (SELECT * FROM dbo.iEntityAttribute WHERE entityID = 141 AND name = 'transferredBy')
    INSERT INTO dbo.iEntityAttribute (entityID, alias, name, ordinal_position, selector, dataType)
    VALUES (141, N'Кто перенёс', 'transferredBy', 35, 0, NULL);
GO

IF OBJECT_ID('dbo.iTranslation') IS NOT NULL
    MERGE dbo.iTranslation AS dst
    USING (VALUES (N'Кто перенёс', N'Reprogramado por')) AS src ([source], [text])
       ON dst.lang = 'es' AND dst.context = ''
      AND dst.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', src.[source]))
    WHEN NOT MATCHED BY TARGET THEN
        INSERT (lang, context, [source], [text]) VALUES ('es', '', src.[source], src.[text]);
GO

IF CHARINDEX(N'userName as transferredBy', ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.TransferLogRetrieve')), N'')) > 0
   AND EXISTS (SELECT * FROM dbo.iEntityAttribute WHERE entityID = 141 AND name = 'transferredBy')
    PRINT N'ГОТОВО: колонка «Кто перенёс» в журнале переносов (141) на месте.';
ELSE
    RAISERROR(N'125: колонка «Кто перенёс» не записана.', 16, 1);
GO

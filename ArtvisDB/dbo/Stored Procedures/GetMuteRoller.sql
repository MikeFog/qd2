-- =============================================
-- Author:		Denis Gladkikh (dgladkikh@fogsoft.ru)
-- Create date: 28.10.2008
-- Description:	Получить пустой ролик
-- =============================================
CREATE procedure [dbo].[GetMuteRoller]
(
@duration timeDuration,
@rollerID int = null out,
@firmID int,
@advertTypeID int = null,
@withShow bit = 1,
-- Название пустышки (загрузка графика размещения из Excel): своя пустышка на каждое название. Без него - обычная «Ролик - чч:мм:сс»
@rollerName nvarchar(64) = null
)
as 
begin 
	set nocount on;

declare @name nvarchar(64) = isnull(@rollerName, 'Ролик - ' + dbo.fn_Int2Time(@duration))

-- Название сравнивается и без @rollerName: иначе обычной пустышкой стала бы чужая, с названием из графика размещения
Select @rollerID = r.rollerID From Roller r 
Where r.firmID = @firmID And r.duration = @duration And r.isMute = 1 And IsNull(r.advertTypeID, 0) = IsNull(@advertTypeID, 0)
	And r.[name] = @name
--And Exists(Select 1 From Issue i Where i.rollerID = r.rollerID And i.campaignID = @campaignID)

If @rollerID Is Null
Begin
	-- всегда теперь создаём новый ролик-пустышку и присваиваем конкретной фирме
	insert into Roller ([name],	duration,isEnabled,rolActionTypeID,isCommon,isMute, firmID, advertTypeID) 
	values (@name,@duration, 1, 1, 0, 1, @firmID, @advertTypeID) 
		
	set @rollerID = scope_identity()
End	
	if @withShow = 1
	begin 
		SELECT 
			r.*, 
			dbo.fn_Int2Time(r.[duration]) as durationString, 
			null as firmName
		FROM 
			[Roller] r
		where r.rollerID = @rollerID
	end 
end

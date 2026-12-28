-- Загрузка графика размещения из Excel в макет рекламной акции (десктоп и веб, docs/tasks/web-mediaplan-import.md).
-- 1. MediaPlanImportWindows - новая: окна станции за период, из которых загрузка выбирает (только чтение).
-- 2. GetMuteRoller - необязательный @rollerName: пустышка с названием из файла. Без него выдаёт пустышку с названием
--    «Ролик - чч:мм:сс», как и создаёт; переименованная пустышка вместо неё больше не берётся.
-- 3. ActionRollerSetAdvertType - пустышка при назначении предмета рекламы заменяется только на пустышку с тем же названием
--    (иначе ролики графика одной длительности слились бы в один).
-- 4. Пункт меню «Загрузить график размещения» в «Рекламном отделе». Права на пункт (GroupMenu) не раздаются намеренно -
--    их назначают администраторы.
-- 5. Испанские подписи.
--
-- Накатывать ДО клиентов с этой функцией. Идемпотентен. После наката перезапустить веб (кэш параметров процедур, переводы).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 130_mediaplan-import.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE [dbo].[MediaPlanImportWindows]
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
GO

-- =============================================
-- Author:		Denis Gladkikh (dgladkikh@fogsoft.ru)
-- Create date: 28.10.2008
-- Description:	Получить пустой ролик
-- =============================================
CREATE OR ALTER PROCEDURE [dbo].[GetMuteRoller]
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
GO

CREATE OR ALTER PROC [dbo].[ActionRollerSetAdvertType] 
(
@rollerID int,
@advertTypeID int,
@isCommon bit,
@isMute bit,
@actionID int = null, 
@firmID int = null, 
@changeFlag bit = 0,
@duration int,
@newRollerId int output
)
AS

If @firmID Is Null And @actionID Is Null
	Begin
	Raiserror('FirmAndActionAreNull', 16, 1)
	Return
	End

If @firmID Is Null
	Select @firmID = firmID From Action Where actionID = @actionID

-- Если это ролик "для всех фирм", который используется в модульных тарифах, то надо сделать клон этого ролика и уже ему назначить предмет рекламы
-- Усли клон уже есть - вернуть его
-- Это может быть уже "клон", на котором нажали назначить или сменить предмет рекламы

If @isCommon = 1 Or Exists (Select 1 From Roller Where rollerID = @rollerID And parentID Is Not Null)
	Begin
	If @isCommon = 1
		Begin
		Select @newRollerId = rollerID From Roller Where parentID = @rollerID And advertTypeID = @advertTypeID --And firmID = @firmID
		If @newRollerId Is Null
			Begin
			INSERT INTO [Roller]([name],[duration],[path],[isEnabled],[rolActionTypeID],[isCommon],[isMute],[advertTypeID],[parentID])
			Select [name],[duration],[path],[isEnabled],[rolActionTypeID],0,0,@advertTypeID,@rollerID From Roller Where rollerID = @rollerID
	
			Set @newRollerId = @@IDENTITY
			End
		End
	Else
		Begin
		Select 
			@newRollerId = r1.rollerID 
		From 
			Roller r1
			Inner Join Roller r2 On r1.parentID = r2.parentID And r1.firmID = r2.firmID
		Where 
			r2.rollerID = @rollerID And r1.advertTypeID = @advertTypeID 

		If @newRollerId Is Null
			Begin
			INSERT INTO [Roller]([name],[duration],[path],[isEnabled],[rolActionTypeID],[isCommon],[isMute],[advertTypeID],[parentID])
			Select [name],[duration],[path],[isEnabled],[rolActionTypeID],0,0,@advertTypeID,parentID From Roller Where rollerID = @rollerID
	
			Set @newRollerId = @@IDENTITY
			End
		End	
	End
Else If @isMute = 1
	Begin
	-- это случай ролика-пустышки. Тут надо поискать, вдруг у данной фирмы уже есть пустышка с таким временем и предметом рекламы
	-- Название тоже должно совпасть (как в GetMuteRoller): пустышки из загруженного графика размещения - разные ролики
	Select @newRollerId = rollerID From Roller Where firmID = @firmID And isMute = 1 And advertTypeID = @advertTypeID And duration = @duration
		And [name] = (Select [name] From Roller Where rollerID = @rollerID)

	If @newRollerId Is Null
		Begin
		Update Roller Set advertTypeID = @advertTypeID Where rollerID = @rollerID
		Set @newRollerId = @rollerID
		End
	End
Else -- это обычный ролик
	Begin
	Update Roller Set advertTypeID = @advertTypeID, firmID = @firmID Where rollerID = @rollerID
	Set @newRollerId = @rollerID
	End

If @changeFlag = 1 And @newRollerId <> @rollerID
	Begin
		Update 
			[PackModuleIssue] Set [rollerID] = @newRollerId
		From 
			PackModuleIssue pmi Inner Join Campaign c On c.campaignID = pmi.campaignID
		Where 
			c.actionID = @actionID 
			And pmi.rollerID = @rollerID

		Update 
			[ModuleIssue] Set [rollerID] = @newRollerId
		From 
			ModuleIssue mi Inner Join Campaign c On c.campaignID = mi.campaignID
		Where 
			c.actionID = @actionID 
			And mi.rollerID = @rollerID 

		Update 
			[Issue] Set [rollerID] = @newRollerId
		From 
			Issue i Inner Join Campaign c On c.campaignID = i.campaignID
		Where 
			c.actionID = @actionID 
			And i.rollerID = @rollerID 
	End
GO

DECLARE @parent smallint = (SELECT parentID FROM dbo.iMenu WHERE codeName = 'miCreateUnconfirmedAction');
IF @parent IS NULL
    RAISERROR(N'130: нет пункта меню miCreateUnconfirmedAction - проверьте базу.', 16, 1);
ELSE IF NOT EXISTS (SELECT 1 FROM dbo.iMenu WHERE codeName = 'miMediaPlanImport')
    INSERT INTO dbo.iMenu (name, parentID, position, codeName, align, isPublic, isObsolete, name_es)
    VALUES (N'Загрузить график размещения', @parent, 6, 'miMediaPlanImport', 'Left', 0, 0, N'Cargar plan de medios');
GO

MERGE dbo.iTranslation AS dst
USING (VALUES
	(N'Загрузить график размещения', N'Cargar plan de medios'),
	(N'Файл Excel (.xlsx)', N'Archivo de Excel (.xlsx)'),
	(N'В файле прочитано не всё:', N'No se pudo leer todo el archivo:'),
	(N'В файле: {0}', N'En el archivo: {0}'),
	(N'Радиостанция в файле', N'Emisora en el archivo'),
	(N'Ролик в файле', N'Spot en el archivo'),
	(N'Длительность', N'Duración'),
	(N'Создать пустышку с названием из файла', N'Crear un spot vacío con el nombre del archivo'),
	(N'Создать пустышку, предмет рекламы: {0}', N'Crear un spot vacío, rubro publicitario: {0}'),
	(N'Выпусков в файле', N'Emisiones en el archivo'),
	(N'Предварительный расчёт', N'Cálculo preliminar'),
	(N'Загрузится', N'Se cargarán'),
	(N'Показаны первые {0} из {1}.', N'Se muestran los primeros {0} de {1}.'),
	(N'Стоимость по нашим тарифам', N'Precio según nuestras tarifas'),
	(N'Стоимость в файле', N'Precio en el archivo'),
	(N'Точного окна нет, ближайшее по времени:', N'No hay una tanda a esa hora exacta; la más cercana:'),
	(N'Ставить в ближайшее окно', N'Colocar en la tanda más cercana'),
	(N'Пропустить эти выпуски', N'Omitir estas emisiones'),
	(N'Что не загрузится: {0} из {1}', N'No se cargarán: {0} de {1}'),
	(N'Поставлено выпусков: {0}, не поставлено: {1}', N'Emisiones colocadas: {0}, no colocadas: {1}'),
	(N'Выберите радиостанцию для «{0}».', N'Seleccione la emisora para «{0}».'),
	(N'Выберите агентство для «{0}».', N'Seleccione la razón social para «{0}».'),
	(N'Нет рекламного окна на это время.', N'No hay una tanda publicitaria en ese horario.'),
	(N'Точного окна нет, ближайшее — {0}.', N'No hay una tanda a esa hora exacta; la más cercana es la de las {0}.'),
	(N'Трафик-менеджер закрыл этот период.', N'El responsable de tráfico cerró este período.'),
	(N'Дата выхода уже наступила.', N'La fecha de emisión ya llegó.'),
	(N'В рекламном окне нет места.', N'No hay espacio en la tanda publicitaria.'),
	(N'Позиция в рекламном окне занята.', N'La posición en la tanda publicitaria está ocupada.'),
	(N'Файл не открывается как книга Excel. Нужен файл .xlsx.', N'El archivo no se abre como libro de Excel. Se necesita un archivo .xlsx.'),
	(N'Это не похоже на график размещения: в файле нет строки «Радиостанция:» и таблицы «Время».', N'Esto no parece un plan de medios: el archivo no tiene la línea «Emisora:» ni la tabla «Hora».'),
	(N'спонсорские программы радиостанции {0} не загружаются, поставьте их вручную.', N'los programas con auspicio de la emisora {0} no se cargan; colóquelos manualmente.'),
	(N'у радиостанции {0} нет списка роликов или таблицы выпусков.', N'la emisora {0} no tiene la lista de spots o la tabla de emisiones.'),
	(N'у ролика №{0} в списке указано выпусков {1}, а в таблице их {2}.', N'el spot N.º {0} figura en la lista con {1} emisiones, pero en la tabla hay {2}.'),
	(N'у радиостанции {0} нет ни одного выпуска.', N'la emisora {0} no tiene ninguna emisión.'),
	(N'Лист «{0}»: {1}', N'Hoja «{0}»: {1}'),
	(N'не распознана длительность ролика №{0}, ячейка {1}.', N'no se reconoció la duración del spot N.º {0}, celda {1}.'),
	(N'не распознана дата «{0}», ячейка {1}: выпуски этого дня пропущены.', N'no se reconoció la fecha «{0}», celda {1}: se omitieron las emisiones de ese día.'),
	(N'дата {0:dd.MM.yyyy} — не «{1}», ячейка {2}: выпуски этого дня пропущены.', N'la fecha {0:dd.MM.yyyy} no es «{1}», celda {2}: se omitieron las emisiones de ese día.'),
	(N'не распознано время «{0}», ячейка {1}: выпуски строки пропущены.', N'no se reconoció la hora «{0}», celda {1}: se omitieron las emisiones de la fila.'),
	(N'нет времени, ячейка {0}: выпуски строки пропущены.', N'falta la hora, celda {0}: se omitieron las emisiones de la fila.'),
	(N'не распознан ролик «{0}», ячейка {1}.', N'no se reconoció el spot «{0}», celda {1}.')
) AS src ([source], [text])
	ON dst.lang = 'es' AND dst.context = '' AND dst.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', src.[source]))
WHEN NOT MATCHED BY TARGET THEN
	INSERT (lang, context, [source], [text]) VALUES ('es', '', src.[source], src.[text]);
PRINT N'Испанские строки добавлены: ' + cast(@@ROWCOUNT AS nvarchar(10));

IF OBJECT_ID(N'dbo.MediaPlanImportWindows', N'P') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.parameters WHERE object_id = OBJECT_ID(N'dbo.GetMuteRoller') AND name = '@rollerName')
   AND EXISTS (SELECT 1 FROM sys.sql_modules WHERE object_id = OBJECT_ID(N'dbo.ActionRollerSetAdvertType') AND definition LIKE N'%как в GetMuteRoller%')
   AND EXISTS (SELECT 1 FROM dbo.iMenu WHERE codeName = 'miMediaPlanImport')
    PRINT N'ГОТОВО: загрузка графика размещения из Excel.';
ELSE
    RAISERROR(N'130: проверка не прошла.', 16, 1);
GO

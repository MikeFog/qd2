-- Испанская версия веба: CUIT вместо российских реквизитов фирмы (14.12.2026).
-- 1. FirmIUD: новый необязательный @taxIdFormat. 'CUIT' (передаёт веб при испанском интерфейсе) — в поле ИНН 11 цифр,
--    можно с дефисами, КПП и ОГРН не проверяются; без параметра (русский веб, qd2) проверки прежние.
-- 2. bankIUD: пустой БИК (в испанской версии поля нет) заменяется на «-<номер банка>», при изменении остаётся прежний.
-- 3. Сообщение FirmCuitFormat и его перевод. Подписи «CUIT» — в web-i18n-es-seed.sql.
-- После наката перезапустить веб. Идемпотентен. Затем прогнать ArtvisDB/Scripts/web-i18n-es-seed.sql (переключатель и термины).
-- После 115 не перезапускать 10, 75, 78 и 101 (старые FirmIUD / bankIUD).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 115_web-cuit-requisites.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE [dbo].[FirmIUD]
(
@firmID           SMALLINT     OUT,
@headCompanyID    INT         = NULL,        
@name             NVARCHAR(256) = NULL,
@address          NVARCHAR(256)  = NULL,
@phone            VARCHAR(32)   = NULL,
@fax              VARCHAR(32)   = NULL,
@account          VARCHAR(20)   = NULL,
@email            VARCHAR(256) = NULL,
@inn              VARCHAR(20)   = NULL,
@kpp              VARCHAR(16)   = NULL,
@okonh            VARCHAR(20)   = NULL,
@okpo             VARCHAR(20)   = NULL,
@egrn             VARCHAR(16)   = NULL,
@okved            VARCHAR(16)   = NULL,
@bankID           SMALLINT      = NULL,
@prefix           NVARCHAR(16)  = NULL,
@isIdle           TINYINT       = 0,
@director         NVARCHAR(32)   = NULL,
@reportString     NVARCHAR(256) = NULL,
@registration     NVARCHAR(256) = NULL,
@taxIdFormat      VARCHAR(8)    = NULL,       -- 'CUIT' — испанская версия веба (Deploy/115); NULL — российские реквизиты
@actionName       VARCHAR(32),
@loggedUserID     SMALLINT      = NULL         -- подставляет DataAccessor: кто создал / изменил (Deploy/101)
)
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;

    -- Реквизиты хранятся и сравниваются без пробелов (обычных, неразрывных, табуляций, переводов строк):
    -- иначе ' 7701234567' и '7701234567' считались разными и проходили проверку уникальности
    SET @name    = LTRIM(RTRIM(@name));
    SET @inn     = REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@inn,     ' ', ''), CHAR(9), ''), CHAR(10), ''), CHAR(13), ''), CHAR(160), '');
    SET @kpp     = REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@kpp,     ' ', ''), CHAR(9), ''), CHAR(10), ''), CHAR(13), ''), CHAR(160), '');
    SET @egrn    = REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@egrn,    ' ', ''), CHAR(9), ''), CHAR(10), ''), CHAR(13), ''), CHAR(160), '');
    SET @account = REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@account, ' ', ''), CHAR(9), ''), CHAR(10), ''), CHAR(13), ''), CHAR(160), '');

    -- Формат реквизитов (пустое значение допустимо - так оставляют поле, когда ИНН/КПП/ОГРН нет, например у иностранных заказчиков).
    -- Правка старой карточки с мусором в поле (заглушка '-', 'ИНН/КПП' в одном поле) не сохранится, пока поле не исправлено.
    -- Испанская версия: в поле ИНН пишется CUIT — 11 цифр, можно с дефисами; КПП и ОГРН там не показываются
    IF @actionName IN ('AddItem', 'UpdateItem') AND @taxIdFormat = 'CUIT'
    BEGIN
        IF ISNULL(@inn, '') <> '' AND (REPLACE(@inn, '-', '') LIKE '%[^0-9]%' OR LEN(REPLACE(@inn, '-', '')) <> 11)
        BEGIN
            RAISERROR('FirmCuitFormat', 16, 1);
            RETURN;
        END
    END
    ELSE IF @actionName IN ('AddItem', 'UpdateItem')
    BEGIN
        SET @kpp = UPPER(@kpp);

        IF ISNULL(@inn, '') <> '' AND (@inn LIKE '%[^0-9]%' OR LEN(@inn) NOT IN (10, 12))
        BEGIN
            RAISERROR('FirmInnFormat', 16, 1);
            RETURN;
        END

        IF ISNULL(@kpp, '') <> ''
           AND NOT (LEN(@kpp) = 9 AND @kpp COLLATE Latin1_General_BIN LIKE '[0-9][0-9][0-9][0-9][0-9A-Z][0-9A-Z][0-9][0-9][0-9]')
        BEGIN
            RAISERROR('FirmKppFormat', 16, 1);
            RETURN;
        END

        IF ISNULL(@egrn, '') <> '' AND (@egrn LIKE '%[^0-9]%' OR LEN(@egrn) NOT IN (13, 15))
        BEGIN
            RAISERROR('FirmOgrnFormat', 16, 1);
            RETURN;
        END
    END

    -- Проверка уникальности: сравнение по ключу без знаков препинания ('333-555-6666' = '3335556666');
    -- без ИНН фирмы дублями не считаются
    IF @actionName IN ('AddItem', 'UpdateItem')
       AND ISNULL(@inn, '') <> ''
       AND EXISTS(
           SELECT 1
           FROM Firm
           WHERE ISNULL(@firmID, -1) <> firmID
             AND dbo.fn_FirmKey(Firm.inn) = dbo.fn_FirmKey(@inn)
             AND ISNULL(dbo.fn_FirmKey(Firm.kpp), '') = ISNULL(dbo.fn_FirmKey(@kpp), '')
             AND ISNULL(dbo.fn_FirmKey(Firm.account), '') = ISNULL(dbo.fn_FirmKey(@account), '')
       )
    BEGIN
        RAISERROR('FirmInnUnique', 16, 1);
        RETURN;
    END

    IF @actionName = 'AddItem'
    BEGIN
        -- 1) Создаём головную организацию если ее не выбрали
		If @headCompanyID Is Null
			EXEC [dbo].[HeadCompanyIUD]
				@headCompanyID = @headCompanyID OUTPUT,
				@name          = @name,
				@actionName    = 'AddItem';

        -- 2) Вставляем фирму с привязкой к HeadCompany
        IF @firmID IS NOT NULL
        BEGIN
            SET IDENTITY_INSERT [Firm] ON;

            INSERT INTO [Firm]
                (firmID, headCompanyID, name, address, phone, fax, email, account, inn, okonh, okpo, bankID, prefix, 
                 isIdle, kpp, egrn, okved, director, reportString, registration, createDate, createUserID)
            VALUES
                (@firmID, @headCompanyID, @name, @address, @phone, @fax, @email, @account, @inn, @okonh, @okpo, 
                 @bankID, @prefix, @isIdle, @kpp, @egrn, @okved, @director, @reportString, @registration, GETDATE(), @loggedUserID);

            SET IDENTITY_INSERT [Firm] OFF;
        END
        ELSE
        BEGIN
            INSERT INTO [Firm]
                (headCompanyID, name, address, phone, fax, email, account, inn, okonh, okpo, bankID, prefix, 
                 isIdle, kpp, egrn, okved, director, reportString, registration, createDate, createUserID)
            VALUES
                (@headCompanyID, @name, @address, @phone, @fax, @email, @account, @inn, @okonh, @okpo, 
                 @bankID, @prefix, @isIdle, @kpp, @egrn, @okved, @director, @reportString, @registration, GETDATE(), @loggedUserID);

            IF @@ROWCOUNT <> 1
            BEGIN
                RAISERROR('InternalError', 16, 1);
                RETURN;
            END

            SET @firmID = SCOPE_IDENTITY();
        END

        EXEC [dbo].[Firms]
            @firmID        = @firmID,
            @ShowActive    = 1,
            @ShowInactive  = 1
    END
    ELSE IF @actionName = 'DeleteItem'
    BEGIN
        DELETE FROM [Firm] WHERE firmID = @firmID;
		DELETE FROM HeadCompany WHERE NOT EXISTS (SELECT 1 FROM Firm WHERE HeadCompany.headCompanyID = Firm.headCompanyID)
    END
    ELSE IF @actionName = 'UpdateItem'
    BEGIN
        -- «Изменена» / «Изменил» (Deploy/101) ставим, только если сохранение что-то меняет: Ok без правок
        -- последнего изменившего не подменяет. Строки — с учётом регистра («ООО» → «Ооо» — изменение).
        DECLARE @changed BIT = 0;
        IF EXISTS (
            SELECT headCompanyID, name COLLATE Cyrillic_General_BIN, address COLLATE Cyrillic_General_BIN,
                   phone COLLATE Cyrillic_General_BIN, fax COLLATE Cyrillic_General_BIN, email COLLATE Cyrillic_General_BIN,
                   account COLLATE Cyrillic_General_BIN, inn COLLATE Cyrillic_General_BIN, kpp COLLATE Cyrillic_General_BIN,
                   okonh COLLATE Cyrillic_General_BIN, okpo COLLATE Cyrillic_General_BIN, egrn COLLATE Cyrillic_General_BIN,
                   okved COLLATE Cyrillic_General_BIN, bankID, prefix COLLATE Cyrillic_General_BIN, isIdle,
                   director COLLATE Cyrillic_General_BIN, reportString COLLATE Cyrillic_General_BIN,
                   registration COLLATE Cyrillic_General_BIN
            FROM [Firm] WHERE firmID = @firmID
            EXCEPT
            SELECT COALESCE(@headCompanyID, headCompanyID), @name COLLATE Cyrillic_General_BIN, @address COLLATE Cyrillic_General_BIN,
                   @phone COLLATE Cyrillic_General_BIN, @fax COLLATE Cyrillic_General_BIN, @email COLLATE Cyrillic_General_BIN,
                   @account COLLATE Cyrillic_General_BIN, @inn COLLATE Cyrillic_General_BIN, @kpp COLLATE Cyrillic_General_BIN,
                   @okonh COLLATE Cyrillic_General_BIN, @okpo COLLATE Cyrillic_General_BIN, @egrn COLLATE Cyrillic_General_BIN,
                   @okved COLLATE Cyrillic_General_BIN, @bankID, @prefix COLLATE Cyrillic_General_BIN, CAST(@isIdle AS BIT),
                   @director COLLATE Cyrillic_General_BIN, @reportString COLLATE Cyrillic_General_BIN,
                   @registration COLLATE Cyrillic_General_BIN
            FROM [Firm] WHERE firmID = @firmID)
            SET @changed = 1;

        -- Обновляем саму фирму
        UPDATE [Firm]
        SET headCompanyID = COALESCE(@headCompanyID, headCompanyID),
            name          = @name,
            address       = @address,
            phone         = @phone,
            fax           = @fax,
            email         = @email,
            account       = @account,
            inn           = @inn,
            kpp           = @kpp,
            okonh         = @okonh,
            okpo          = @okpo,
            egrn          = @egrn,
            okved         = @okved,
            bankID        = @bankID,
            prefix        = @prefix,
            isIdle        = @isIdle,
            director      = @director,
            reportString  = @reportString,
            registration  = @registration,
            modDate       = CASE WHEN @changed = 1 THEN GETDATE() ELSE modDate END,
            modUserID     = CASE WHEN @changed = 1 THEN @loggedUserID ELSE modUserID END
        WHERE firmID = @firmID;

		DELETE FROM HeadCompany WHERE NOT EXISTS (SELECT 1 FROM Firm WHERE HeadCompany.headCompanyID = Firm.headCompanyID)

        -- Обновляем журнал фирм с фильтрацией по HeadCompany
        EXEC [dbo].[Firms]
            @firmID        = @firmID,
            @ShowActive    = 1,
            @ShowInactive  = 1
    END
END
GO
CREATE OR ALTER PROC [dbo].[bankIUD]
(
@bankId int = NULL OUT,
@name nvarchar(255) = NULL,
@bik varchar(32) = NULL,
@corAccount varchar(32) = NULL,
@actionName varchar(32)
)
AS

SET NOCOUNT ON
IF @actionName = 'AddItem' BEGIN
	-- БИК обязателен и уникален, а в испанской версии веба поля нет: пустой заменяется на «-<номер банка>»
	DECLARE @noBik bit = CASE WHEN ISNULL(@bik, '') = '' THEN 1 ELSE 0 END
	IF @noBik = 1
		SET @bik = LEFT(CONVERT(varchar(36), NEWID()), 32)

	INSERT INTO  bank(name, bik, corAccount) 
	VALUES(@name, @bik, @corAccount)

	if @@rowcount <> 1
	begin
		raiserror('InternalError', 16, 1)
		return 
	end 

	SET @bankId = SCOPE_IDENTITY()

	IF @noBik = 1
		UPDATE bank SET bik = '-' + CAST(@bankId AS varchar(11)) WHERE bankID = @bankId
	END
ELSE IF @actionName = 'DeleteItem' BEGIN
	DELETE FROM bank WHERE bankID = @bankID
	END
ELSE IF @actionName = 'UpdateItem' BEGIN
	UPDATE 	bank
	SET 		name = @name, 
					bik = COALESCE(NULLIF(@bik, ''), bik), 
					corAccount = @corAccount
	WHERE bankID = @bankID

	END
GO
DECLARE @msg NVARCHAR(4000) = N'CUIT указан неверно: нужно 11 цифр, можно с дефисами (30-12345678-9). Если CUIT нет — оставьте поле пустым. Операция прервана.';
DECLARE @es  NVARCHAR(4000) = N'El CUIT es incorrecto: deben ser 11 dígitos, se admiten guiones (30-12345678-9). Si no hay CUIT, deje el campo vacío. Operación cancelada.';
IF EXISTS (SELECT 1 FROM dbo.iMessage WHERE name = 'FirmCuitFormat')
    UPDATE dbo.iMessage SET [message] = @msg WHERE name = 'FirmCuitFormat';
ELSE
    INSERT INTO dbo.iMessage (name, [message]) VALUES ('FirmCuitFormat', @msg);
IF OBJECT_ID('dbo.iTranslation') IS NOT NULL
    MERGE dbo.iTranslation AS dst
    USING (SELECT 'es' AS lang, '' AS context, @msg AS [source], @es AS [text]) AS src
       ON dst.lang = src.lang AND dst.context = src.context
      AND dst.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', src.[source]))
    WHEN MATCHED AND dst.[text] <> src.[text] COLLATE Latin1_General_BIN THEN
        UPDATE SET [text] = src.[text]
    WHEN NOT MATCHED BY TARGET THEN
        INSERT (lang, context, [source], [text]) VALUES (src.lang, src.context, src.[source], src.[text]);
GO
PRINT N'ГОТОВО';
GO

-- Расчётный счёт фирмы — до 32 знаков (14.12.2026). Аргентинский CBU — 22 цифры; поле на 20 молча обрезало лишнее.
-- 1. Firm.account: VARCHAR(20) -> VARCHAR(32), как у счёта агентства (AgencyBank.account).
-- 2. fn_FirmKey: ключ сравнения реквизитов на 32 знака, иначе CBU с разными последними цифрами считались бы одним.
-- 3. FirmIUD: параметр @account на 32 знака.
-- Русский 20-значный счёт и qd2 работают как раньше. Уже обрезанные значения не восстанавливаются.
-- После наката перезапустить веб и qd2 (длина поля и параметров читается при запуске). Идемпотентен. Ставить после 115.
-- После 116 не перезапускать 10, 75, 78, 101, 115 и ArtvisDB/Scripts/nvarchar-user-text-deploy.sql (в них FirmIUD со счётом на 20 знаков).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 116_firm-account-cbu.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

-- сопоставление колонки сохраняем то, что было: ALTER без COLLATE подставил бы сопоставление базы
IF COL_LENGTH('dbo.Firm', 'account') < 32
BEGIN
	DECLARE @collation sysname = (SELECT collation_name FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Firm') AND name = 'account');
	DECLARE @sql nvarchar(400) = N'ALTER TABLE dbo.Firm ALTER COLUMN account VARCHAR(32) COLLATE ' + @collation + N' NULL';
	EXEC (@sql);
END
GO
-- Ключ для сравнения реквизитов фирмы (ИНН, КПП, счёт): без пробелов и знаков препинания, чтобы
-- '333-555-6666', '333 555 6666' и '3335556666' считались одним значением. Хранится в базе то, что ввёл
-- пользователь; ключ нужен только для проверки дублей (FirmIUD, sp_CheckFirmINN).
-- Заглушки из одних знаков ('-', '.', '...') ключом не стираются (без пробелов остаются как есть),
-- иначе все фирмы с заглушкой стали бы дублями друг друга.
CREATE OR ALTER FUNCTION [dbo].[fn_FirmKey] (@value VARCHAR(32))
RETURNS VARCHAR(32)
WITH SCHEMABINDING
AS
BEGIN
    DECLARE @noSpaces VARCHAR(32) =
        REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@value, ' ', ''), CHAR(9), ''), CHAR(10), ''), CHAR(13), ''), CHAR(160), '');

    DECLARE @key VARCHAR(32) =
        REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@noSpaces,
            '-', ''), '.', ''), ',', ''), '/', ''), '\', ''), '_', ''), '(', ''), ')', ''), '+', ''), ':', ''), ';', ''), '*', '');

    RETURN CASE WHEN @key = '' THEN @noSpaces ELSE @key END;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[FirmIUD]
(
@firmID           SMALLINT     OUT,
@headCompanyID    INT         = NULL,        
@name             NVARCHAR(256) = NULL,
@address          NVARCHAR(256)  = NULL,
@phone            VARCHAR(32)   = NULL,
@fax              VARCHAR(32)   = NULL,
@account          VARCHAR(32)   = NULL,     -- 32: аргентинский CBU — 22 цифры (Deploy/116)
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

IF COL_LENGTH('dbo.Firm', 'account') = 32
	AND EXISTS (SELECT 1 FROM sys.parameters WHERE object_id = OBJECT_ID('dbo.FirmIUD') AND name = '@account' AND max_length = 32)
	AND EXISTS (SELECT 1 FROM sys.parameters WHERE object_id = OBJECT_ID('dbo.fn_FirmKey') AND name = '@value' AND max_length = 32)
	PRINT N'ГОТОВО: расчётный счёт фирмы — до 32 знаков.';
ELSE
	RAISERROR(N'116: расчётный счёт фирмы не расширен — см. ошибки выше.', 16, 1);
GO

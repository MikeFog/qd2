-- Удаление фирмы с платежами запрещено (14.12.2026, по разбору прод-лога).
-- 1. FirmIUD, DeleteItem: отказ, если у фирмы есть рекламные акции, ролики или платежи — причина одна, в этом порядке.
--    Раньше платежи без привязки к акциям молча удалялись вместе с фирмой (FK_Payment_Firm — ON DELETE CASCADE),
--    а при привязанных платежах пользователь видел «Невозможно удалить платеж…».
-- 2. Сообщение FirmHasPayments и его испанский перевод.
-- Ставить после 116 (процедура с расчётным счётом на 32 знака); без него скрипт ничего не меняет.
-- После наката перезапустить qd2 и веб (тексты сообщений читаются при запуске). Идемпотентен.
-- После 117 не перезапускать 10, 75, 78, 101, 115, 116 и ArtvisDB/Scripts/nvarchar-user-text-deploy.sql (в них FirmIUD
-- без этой проверки); если перезапустили — повторить 117.
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 117_firm-delete-with-payments.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO

IF COL_LENGTH('dbo.Firm', 'account') < 32
BEGIN
	RAISERROR(N'117: сначала примените 116_firm-account-cbu.sql. Ничего не изменено.', 16, 1);
	SET NOEXEC ON;
END
GO

IF NOT EXISTS (SELECT 1 FROM dbo.iMessage WHERE name = 'FirmHasPayments')
	INSERT INTO dbo.iMessage (name, message) VALUES ('FirmHasPayments', N'Фирма не может быть удалена, так как у нее есть платежи. Операция прервана.');
GO

IF OBJECT_ID('dbo.iTranslation') IS NOT NULL
	MERGE dbo.iTranslation AS dst
	USING (VALUES
		(N'Фирма не может быть удалена, так как у нее есть платежи. Операция прервана.', N'No es posible eliminar el anunciante porque tiene pagos. Operación cancelada.')
		) AS src ([source], [text])
	   ON dst.lang = 'es' AND dst.context = ''
	  AND dst.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', src.[source]))
	WHEN MATCHED AND dst.[text] <> src.[text] COLLATE Latin1_General_BIN THEN
		UPDATE SET [text] = src.[text]
	WHEN NOT MATCHED BY TARGET THEN
		INSERT (lang, context, [source], [text]) VALUES ('es', '', src.[source], src.[text]);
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
        -- Причину отказа называем одну: акции, затем ролики, затем платежи. Без проверки платежи, не привязанные
        -- к акциям, удалились бы вместе с фирмой (FK_Payment_Firm — ON DELETE CASCADE), а при привязанных
        -- пользователь видел бы текст про удаление платежа
        IF EXISTS (SELECT 1 FROM [Action] WHERE firmID = @firmID)
        BEGIN
            RAISERROR('FK_Action_Firm', 16, 1);
            RETURN;
        END

        IF EXISTS (SELECT 1 FROM [Roller] WHERE firmID = @firmID)
        BEGIN
            RAISERROR('FK_Roller_Firm', 16, 1);
            RETURN;
        END

        IF EXISTS (SELECT 1 FROM [Payment] WHERE firmID = @firmID)
        BEGIN
            RAISERROR('FirmHasPayments', 16, 1);
            RETURN;
        END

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

IF EXISTS (SELECT 1 FROM dbo.iMessage WHERE name = 'FirmHasPayments')
	AND OBJECT_DEFINITION(OBJECT_ID('dbo.FirmIUD')) LIKE '%FirmHasPayments%'
	PRINT N'ГОТОВО: фирму с платежами удалить нельзя.';
ELSE
	RAISERROR(N'117: проверка не установлена — см. ошибки выше.', 16, 1);
GO
SET NOEXEC OFF;
GO

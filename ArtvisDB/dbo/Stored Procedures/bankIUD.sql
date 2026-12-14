CREATE PROC [dbo].[bankIUD]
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
GRANT EXECUTE
    ON OBJECT::[dbo].[bankIUD] TO PUBLIC
    AS [dbo];


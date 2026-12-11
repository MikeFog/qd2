-- Лицензии удалены из системы (решение Миши 11.12.2026: «всё, что связано с лицензиями, — ненужный код»; в вебе
-- доступ ограничен сертификатами). Лицензия в базе была без ограничений (срок, число станций и пользователей — NULL),
-- поэтому проверки ничего не ограничивали. Удаляются: процедуры LicenseGet и LicenseLoad, зашифрованная лицензия
-- в iInternalVariable ('License', 'LicenseLenght'), сообщения формы загрузки лицензии Protector (iMessage 179–181)
-- и испанские переводы трёх текстов о лицензии.
--
-- ПОРЯДОК: только ПОСЛЕ замены qd2 и Protector на сборку без лицензий И перезапуска всех открытых сеансов. Старый qd2
-- при входе читает LicenseGet и без лицензии не запускается («Ошибка чтения лицензии»); уже открытый старый qd2 не
-- создаст станцию, старый Protector — пользователя.
-- Веб от скрипта не зависит. Одна транзакция, сразу COMMIT; идемпотентен: повторный запуск ничего не меняет.
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 106_remove-license.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;   -- iTranslation.sourceHash - вычисляемая колонка
GO
SET XACT_ABORT ON;
BEGIN TRANSACTION;

DROP PROCEDURE IF EXISTS dbo.LicenseGet;
DROP PROCEDURE IF EXISTS dbo.LicenseLoad;

DELETE FROM dbo.iInternalVariable WHERE [name] IN ('License', 'LicenseLenght');
PRINT N'iInternalVariable: удалено строк ' + CAST(@@ROWCOUNT AS nvarchar(10));

DELETE FROM dbo.iMessageParameter
 WHERE messageID IN (SELECT messageID FROM dbo.iMessage
                      WHERE [name] IN ('LicenceFileError', 'LicenceFileExpired', 'LicenceFileNotFind'));
DELETE FROM dbo.iMessage WHERE [name] IN ('LicenceFileError', 'LicenceFileExpired', 'LicenceFileNotFind');
PRINT N'iMessage: удалено строк ' + CAST(@@ROWCOUNT AS nvarchar(10));

IF OBJECT_ID('dbo.iTranslation') IS NOT NULL
BEGIN
    DELETE t FROM dbo.iTranslation t
      JOIN (VALUES (N'Лицензия просрочена.'), (N'Файл лицензии испорчен.'), (N'Файл лицензии не найден.')) AS v ([source])
        ON t.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', v.[source]));
    PRINT N'iTranslation: удалено строк ' + CAST(@@ROWCOUNT AS nvarchar(10));
END

COMMIT;
GO

IF OBJECT_ID('dbo.LicenseGet') IS NULL AND OBJECT_ID('dbo.LicenseLoad') IS NULL
   AND NOT EXISTS (SELECT 1 FROM dbo.iInternalVariable WHERE [name] IN ('License', 'LicenseLenght'))
   AND NOT EXISTS (SELECT 1 FROM dbo.iMessage WHERE [name] IN ('LicenceFileError', 'LicenceFileExpired', 'LicenceFileNotFind'))
    PRINT N'ГОТОВО: лицензии удалены.';
ELSE
    RAISERROR(N'106: часть объектов лицензии осталась.', 16, 1);
GO

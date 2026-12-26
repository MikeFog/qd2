-- Веб, карточка ролика: загрузка файла с компьютера, когда файл с таким именем уже лежит в папке роликов.
-- Новая процедура RollerByFilePath — у какого ролика записан файл (только чтение), и 2 испанские подписи.
-- Существующие процедуры, метаданные и данные не меняются.
--
-- Накатывать ДО веб-сборки с этой правкой: без процедуры веб при занятом имени покажет ошибку вместо вопроса о замене
-- (файл не затрёт). Идемпотентен. Клиент не нужен; после наката перезапустить веб (переводы читаются при старте).
--   sqlcmd -S <сервер> -d <база> -E -f 65001 -I -b -i 129_roller-file-upload-conflict.sql

SET NOCOUNT ON;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE [dbo].[RollerByFilePath]
(
@path nvarchar(1024)
)
AS
SET NOCOUNT ON

-- У какого ролика записан файл (веб, загрузка файла в карточке ролика). Вся таблица, без отбора: копии роликов
-- «для всех фирм» (parentID), которых не отдаёт Rollers, неактивные и пустышки — тоже владельцы файла.
SELECT TOP (1)
	r.rollerID,
	r.name,
	f.name as firmName
FROM
	[Roller] r
	LEFT JOIN Firm f ON f.firmID = r.firmID
WHERE
	r.[path] = @path
ORDER BY
	CASE WHEN r.parentID IS NULL THEN 0 ELSE 1 END,
	r.rollerID DESC
GO
GRANT EXECUTE
    ON OBJECT::[dbo].[RollerByFilePath] TO PUBLIC
    AS [dbo];
GO

MERGE dbo.iTranslation AS dst
USING (VALUES
        (N'Файл {0} уже есть в папке роликов (изменён {1}, {2} КБ), но не записан ни у одного ролика. Заменить его вашим?', N'El archivo {0} ya existe en la carpeta de spots (modificado {1}, {2} KB), pero no está asignado a ningún spot. ¿Reemplazarlo por el suyo?'),
        (N'Файл {0} уже есть в папке роликов и записан у ролика {1}, а содержимое у вашего файла другое. Переименуйте свой файл.', N'El archivo {0} ya existe en la carpeta de spots y está asignado al spot {1}, pero su archivo tiene otro contenido. Cambie el nombre de su archivo.')
) AS src ([source], [text])
   ON dst.lang = 'es' AND dst.context = ''
  AND dst.sourceHash = CONVERT(binary(32), HASHBYTES('SHA2_256', src.[source]))
WHEN NOT MATCHED BY TARGET THEN
    INSERT (lang, context, [source], [text]) VALUES ('es', '', src.[source], src.[text]);
GO

IF OBJECT_ID(N'dbo.RollerByFilePath', N'P') IS NOT NULL
    PRINT N'ГОТОВО: RollerByFilePath и подписи загрузки файла ролика.';
ELSE
    RAISERROR(N'129: RollerByFilePath не создана.', 16, 1);
GO
